using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;

// The host relaunches itself as the BGE engine and as the OpenCode tool relay,
// exactly like the application executable.
if (RelaisDecisionWorker.TryRunBundled(args, out var decisionCode)) return decisionCode;
if (RelaisLlamaWorker.TryRunBundled(args, out var engineCode)) return engineCode;
if (RelaisMcpRelay.TryRunBundled(args, out var relayCode)) return relayCode;

var options = Options.Parse(args);
var root = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
if (Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE") != "1" || string.IsNullOrWhiteSpace(root))
{
    Console.Error.WriteLine("GLPI_PILOT_TEST_MODE=1 et GLPI_PILOT_TEST_ROOT sont requis : ce banc n'écrit que dans un profil isolé.");
    return 2;
}
Directory.CreateDirectory(root);
Directory.CreateDirectory(options.Out);
var report = new Report(options.Out);
// The application that the resumption stage interrupts: a real process, stopped without warning by its parent.
if (options.Stages.Contains("victim")) return await Resilience.VictimAsync(options, report);
try
{
    var truth = Corpus.Truth(options.Total, options.First, options.Last);
    report.Line("CORPUS", new { truth.Total, truth.Active, truth.Readable, truth.Denied, truth.Useful, truth.DuplicateDescriptions, truth.Followups, truth.Tasks, truth.Solutions, truth.LogLines, truth.ByStatus, truth.ByOutcome, truth.Sha256 });
    report.Check("Corpus : descriptions toutes distinctes", truth.DuplicateDescriptions == 0, $"{truth.Total} tickets, empreinte {truth.Sha256[..16]}");
    File.WriteAllText(Path.Combine(options.Out, "attendus.json"), JsonSerializer.Serialize(new
    {
        truth,
        temoins = Corpus.Witnesses.Concat(Corpus.Ordinary).Select(witness => new
        {
            witness.Key, witness.Question, witness.Verdict, witness.Note, witness.Words,
            attendus = witness.Expected.Select(id => Corpus.Place(id, options.Total)), interdits = witness.Forbidden.Select(id => Corpus.Place(id, options.Total))
        })
    }, Report.Pretty));
    var misjudged = Verdicts.Check(options.Total);
    report.Check("Arbitre : verdicts attendus sur des réponses connues", misjudged.Count == 0, string.Join(" ; ", misjudged));
    if (options.Stages.Contains("corpus"))
        foreach (var witness in Corpus.Witnesses.SelectMany(item => item.Expected.Concat(item.Forbidden)).Distinct().Where(id => id <= Corpus.DefaultTotal))
        {
            var ticket = Corpus.Make(Corpus.Place(witness, options.Total), options.Total);
            report.Line("TEMOIN", new { ticket.Id, ticket.Title, ticket.StatusLabel, issue = ticket.Outcome.ToString(), actions = ticket.Timeline.Count, refuse = ticket.Denied });
        }
    if (options.Stages.Contains("corpus")) Lots.Rows(report);
    if (options.Stages.Contains("fusion")) Lots.Merge(options, report);
    (Portal Portal, Database.Measures Measures)? closed = null;
    if (options.Stages.Overlaps(["sync", "balayage", "search", "chat", "horsligne"]))
    {
        var portal = new Portal(options.Total, options.Log, options.First, options.Last);
        await using var session = await Session.OpenAsync(portal, options, report);
        Database.Measures? measures = null;
        if (options.Stages.Contains("sync")) measures = await Stages.SyncAsync(session, options, report, truth);
        if (options.Stages.Contains("lot"))
        {
            // Nothing may move between the counters, the comparison with the corpus and the export.
            await session.Call("library.history.pause", new { });
            measures = Database.Read(report, options.Total);
        }
        if (options.Stages.Contains("contenus")) Lots.Contents(options, report);
        if (options.Stages.Contains("lot") && measures is not null) await Lots.ExportAsync(session, options, report, truth, measures);
        if (options.Stages.Contains("balayage")) await Lots.ScanAsync(session, options, report);
        if (options.Stages.Contains("search")) await Stages.SearchAsync(session, options, report);
        if (options.Stages.Contains("chat")) await Stages.ChatAsync(session, options, report);
        if (options.Stages.Contains("horsligne")) await Resilience.OfflineAsync(session, options, report);
        report.Line("PORTAIL", session.Portal.Counters());
        report.Line("MEMOIRE", Report.Memory());
        if (measures is not null) closed = (portal, measures);
    }
    if (options.Stages.Contains("redemarrage") && closed is { } index) await Stages.ReopenAsync(index.Portal, options, report, index.Measures);
    // These two stages open and close the application several times on smaller portals of their own.
    if (options.Stages.Contains("resilience")) await Resilience.RunAsync(options, report);
    if (options.Stages.Contains("proximite")) await Proximity.RunAsync(options, report);
    if (options.Stages.Contains("incremental")) await Resilience.VectorsAsync(options, report);
    if (options.Stages.Contains("redaction")) await Drafts.RunAsync(options, report);
    if (options.Stages.Contains("memoire")) await Exchanges.RunAsync(report);
}
catch (Exception error)
{
    report.Check("Banc : exécution sans erreur imprévue", false, error.ToString());
}
finally
{
    SqliteConnection.ClearAllPools();
}
return report.Finish();

internal sealed record Options(int Total, HashSet<string> Stages, double SyncMinutes, double RealPaceMinutes, int DelayMs, double AskMinutes, bool Log, bool RequireComplete, HashSet<string> Cases, string Trace, string Out)
{
    // The slice of the corpus that this run serves, the folder of the pack it writes and the folder of the lots it joins.
    internal int First { get; init; } = 1;
    internal int Last { get; init; }
    internal string PackOut { get; init; } = "";
    internal string LotsIn { get; init; } = "";
    // A run that starts from a pack must not open again the forms that this pack already holds.
    internal bool FromPack { get; init; }
    // What the same lot already cost in the run it resumes.
    internal double EarlierMinutes { get; init; }
    // The questions go through the real interface in a browser: typed in the composer, read on screen.
    internal bool Window { get; init; }
    // Stops a first question with the button of the page, saves a setting between two exchanges, or lets the opening collect the table.
    internal bool Cancel { get; init; }
    internal bool Saving { get; init; }
    internal bool Opening { get; init; }
    // The writing step alone: the facts, how many times each of them is written, and the share of them that this job takes.
    internal string DraftFacts { get; init; } = "";
    internal int Repeat { get; init; } = 1;
    internal int Part { get; init; } = 1;
    internal int Parts { get; init; } = 1;
    // The sampling of the writing step: the one of the product, or another one to compare with it.
    internal string Profile { get; init; } = "produit";

    internal static Options Parse(string[] args)
    {
        string Value(string name, string fallback)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }
        static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var total = int.Parse(Value("--total", Corpus.DefaultTotal.ToString()));
        HashSet<string> stages = [.. Value("--stages", "corpus").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        // The application that gets killed only lists and reads tickets: it needs no witness.
        if (total < 4000 && !stages.Contains("victim")) throw new ArgumentException("Le corpus réduit garde les cas témoins à partir de 4 000 tickets.");
        return new(total, stages,
            Number(Value("--sync-minutes", "20")), Number(Value("--real-pace-minutes", "0")), int.Parse(Value("--delay-ms", "100")),
            Number(Value("--ask-minutes", "25")), !args.Contains("--no-log"), args.Contains("--require-complete"),
            [.. Value("--cases", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            Value("--trace", ""), Path.GetFullPath(Value("--out", Path.Combine("artifacts", "chaine-180k"))))
        {
            First = int.Parse(Value("--first", "1")), Last = int.Parse(Value("--last", total.ToString())), FromPack = args.Contains("--from-pack"), EarlierMinutes = Number(Value("--earlier-minutes", "0")),
            Window = args.Contains("--window"), Cancel = args.Contains("--cancel-first"), Saving = args.Contains("--save-between"), Opening = args.Contains("--collect-on-opening"),
            DraftFacts = Value("--drafts", Path.Combine("tests", "HistoryScaleChecks", "redaction.json")), Repeat = int.Parse(Value("--repeat", "4")), Part = int.Parse(Value("--part", "1")), Parts = int.Parse(Value("--parts", "1")),
            Profile = Value("--profile", "produit"),
            PackOut = Value("--pack-out", "") is { Length: > 0 } pack ? Path.GetFullPath(pack) : "", LotsIn = Value("--lots", "") is { Length: > 0 } lots ? Path.GetFullPath(lots) : ""
        };
    }
}

internal sealed class Report(string folder)
{
    internal static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<object> _lines = [];
    private int _passed, _failed, _unmeasured;
    internal string Folder => folder;
    internal TimeSpan Elapsed => _clock.Elapsed;

    internal void Line(string kind, object? data)
    {
        lock (_lines)
        {
            _lines.Add(new { t = Math.Round(_clock.Elapsed.TotalSeconds, 1), kind, data });
            Console.WriteLine($"{kind} {JsonSerializer.Serialize(data, Compact)}");
        }
    }

    internal void Check(string name, bool passed, string detail = "")
    {
        lock (_lines)
        {
            if (passed) _passed++; else _failed++;
            _lines.Add(new { t = Math.Round(_clock.Elapsed.TotalSeconds, 1), kind = passed ? "PASS" : "FAIL", name, detail });
            Console.WriteLine((passed ? "PASS " : "FAIL ") + name + (detail.Length > 0 ? " — " + detail : ""));
        }
    }

    // Neither a success nor a failure: the time budget of this run did not reach what the check reads.
    internal void Skip(string name, string detail)
    {
        lock (_lines)
        {
            _unmeasured++;
            _lines.Add(new { t = Math.Round(_clock.Elapsed.TotalSeconds, 1), kind = "NON_MESURE", name, detail });
            Console.WriteLine("NON_MESURE " + name + " — " + detail);
        }
    }

    internal void Save(string name, object data) => File.WriteAllText(Path.Combine(folder, name), JsonSerializer.Serialize(data, Pretty));

    internal static object Memory()
    {
        var names = new[] { "HistoryScaleChecks", "dotnet", "llama-server", "opencode", "msedge", "python3", "python" };
        var result = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            long bytes = 0; var count = 0;
            foreach (var process in Process.GetProcessesByName(name))
            {
                try { bytes += process.WorkingSet64; count++; } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                process.Dispose();
            }
            if (count > 0) result[name] = new { processus = count, mo = bytes / 1048576 };
        }
        return result;
    }

    internal int Finish()
    {
        lock (_lines)
        {
            File.WriteAllText(Path.Combine(folder, "rapport.json"), JsonSerializer.Serialize(_lines, Pretty));
            Console.WriteLine($"{_passed}/{_passed + _failed} contrôles réussis, {_unmeasured} non mesurés, en {_clock.Elapsed.TotalMinutes:F1} min.");
            return _failed == 0 && _passed > 0 ? 0 : 1;
        }
    }
}

internal sealed class NullHost : IPilotHost
{
    public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
    public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task SetClipboardAsync(string text) => Task.CompletedTask;
    public Task OpenExternalAsync(string url) => Task.CompletedTask;
    public Task CloseAsync() => Task.CompletedTask;
    public Task<byte[]> CapturePngAsync() => Task.FromResult(Array.Empty<byte>());
    public Task PrintPdfAsync(string path) => Task.CompletedTask;
    public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
}

// One real application on one simulated portal: production settings, no model,
// harness, vector or KBZA fixture. Only the browser context is attached by the test.
internal sealed class Session : IAsyncDisposable
{
    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;
    private readonly List<(double Seconds, string Name, JsonElement Data)> _events = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    internal Portal Portal { get; }
    internal IBrowser Browser => _browser;
    // The open window, which receives every event of the application like the one of the desktop.
    internal Action<string, object?>? Relay { get; set; }
    internal PilotApplication App { get; }
    internal AppSettings Settings { get; }

    private Session(IPlaywright playwright, IBrowser browser, Portal portal, AppSettings settings, BrowserService service)
    {
        _playwright = playwright; _browser = browser; Portal = portal; Settings = settings;
        App = new PilotApplication(new NullHost(), Publish, settings, service);
    }

    private void Publish(string name, object? value)
    {
        Relay?.Invoke(name, value);
        if (!name.StartsWith("relais.", StringComparison.Ordinal) && name is not ("session.changed" or "operation.state")) return;
        try
        {
            var data = JsonSerializer.SerializeToElement(value, PilotApplication.Json);
            lock (_events) _events.Add((_clock.Elapsed.TotalSeconds, name, data));
        }
        catch (Exception error) when (error is NotSupportedException or JsonException) { }
    }

    internal List<object> TakeEvents(double since)
    {
        lock (_events)
            return [.. _events.Where(item => item.Seconds >= since).Select(item => (object)new { t = Math.Round(item.Seconds - since, 2), item.Name, item.Data })];
    }

    internal IReadOnlyList<(double Seconds, string Name, JsonElement Data)> EventsSince(double since)
    {
        lock (_events) return [.. _events.Where(item => item.Seconds >= since).Select(item => (item.Seconds - since, item.Name, item.Data))];
    }

    internal double Now => _clock.Elapsed.TotalSeconds;

    internal static async Task<Session> OpenAsync(Portal portal, Options options, Report report)
    {
        new LibraryPreferencesStore().Save(new LibraryPreferences { SourceDateOrder = "ymd", SourceTimeZone = "UTC" });
        var settings = new AppSettings { PortalUrl = Portal.List, MaxRows = 8000, MaxPages = 8, ListTimeoutSeconds = 60, DetailTimeoutSeconds = 30, TimeoutSeconds = 30 };
        settings.Automation.CollectOnStartup = options.Opening;
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        await context.RouteAsync("**/*", portal.HandleAsync);
        var page = await context.NewPageAsync();
        await page.GotoAsync(Portal.List);
        var service = new BrowserService();
        service.AttachForTesting(context, Portal.List);
        await service.FindBestPageAsync(settings, page, default);
        var session = new Session(playwright, browser, portal, settings, service);
        report.Line("SESSION", new { portail = Portal.List, tickets = portal.Total, version = AppPaths.ApplicationVersion, donnees = AppPaths.DataRoot });
        return session;
    }

    internal async Task<JsonElement> Call(string name, object arguments, CancellationToken ct = default) =>
        JsonSerializer.SerializeToElement(await App.ExecuteAsync(name, JsonSerializer.SerializeToElement(arguments), ct), PilotApplication.Json);

    internal async Task<object> TryCall(string name, object arguments)
    {
        try { return await Call(name, arguments); }
        catch (Exception error) when (error is not OperationCanceledException) { return new { erreur = error.GetType().Name, error.Message }; }
    }

    public async ValueTask DisposeAsync()
    {
        try { await App.DisposeAsync(); } catch (Exception error) { Console.Error.WriteLine("Fermeture de l'application : " + error.Message); }
        try { await _browser.DisposeAsync(); } catch (PlaywrightException) { }
        _playwright.Dispose();
    }
}

internal static class Stages
{
    internal const string Pace = "GLPI_PILOT_TEST_HISTORY_DELAY_MS";

    internal static int Int(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
    internal static string Text(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    internal static bool Flag(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static object? Known(JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? null : value;
    internal static JsonElement Part(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) ? value : default;

    // A form that the profile may not open stays in the queue for a later attempt: it never completes.
    private static bool Complete(JsonElement state, int refusals)
    {
        var bge = Part(state, "contentBge");
        var vectors = Text(bge, "state") == "ready" || Int(bge, "queued") == 0 && Int(bge, "passages") > 0 && Int(bge, "passages") == Int(bge, "readyPassages");
        return Text(state, "phase") is "current" or "retry" && Int(state, "pending") <= refusals && Int(state, "indexed") > 0 && vectors && Text(bge, "state") != "retry";
    }

    internal static async Task<Database.Measures> SyncAsync(Session session, Options options, Report report, CorpusTruth truth)
    {
        var portal = session.Portal;
        var watch = Stopwatch.StartNew();
        var accelerated = options.RealPaceMinutes <= 0;
        var refusals = portal.Refusals();
        Environment.SetEnvironmentVariable(Pace, accelerated ? options.DelayMs.ToString() : null);
        var state = await session.Call("library.history.resume", new { });
        report.Line("SYNCHRO_DEPART", state);
        report.Check("Synchro : état disponible pour ce profil", Flag(state, "available"), Text(state, "message"));
        var printed = TimeSpan.Zero; var stable = 0; var restarts = 0; var idle = 0; (int, int, int, int, long) last = default;
        var inventoryAt = TimeSpan.Zero; var importedAt = TimeSpan.Zero; long formsAtSwitch = 0; var detailsAtSwitch = 0;
        while (true)
        {
            await Task.Delay(5000);
            state = await session.Call("library.history.get", new { });
            var bge = Part(state, "contentBge");
            if (Text(state, "message").StartsWith("Reprise du pack privé", StringComparison.Ordinal)) importedAt = watch.Elapsed;
            if (inventoryAt == TimeSpan.Zero && Int(state, "total") > 0 && Interlocked.Read(ref portal.SyncPages) > 0 && Int(state, "indexed") >= Int(state, "total") && Text(state, "phase") is not ("index" or "waiting"))
            {
                inventoryAt = watch.Elapsed;
                report.Line("INVENTAIRE", new { secondes = Math.Round(inventoryAt.TotalSeconds, 1), total = Int(state, "total"), titres = Int(state, "indexed"), pages = Interlocked.Read(ref portal.SyncPages) });
            }
            if (!accelerated && watch.Elapsed.TotalMinutes >= options.RealPaceMinutes)
            {
                // Measured at the production pace: one second between requests and the pause after each lot.
                var seconds = (watch.Elapsed - inventoryAt).TotalSeconds;
                formsAtSwitch = Interlocked.Read(ref portal.Forms); detailsAtSwitch = Int(state, "details");
                report.Line("RYTHME_PRODUCTION", new { secondes = Math.Round(seconds, 1), fichesOuvertes = formsAtSwitch, fichesConfirmees = detailsAtSwitch,
                    fichesParHeure = seconds > 0 ? Math.Round(formsAtSwitch * 3600 / seconds) : 0,
                    joursPour180000 = formsAtSwitch > 0 ? Math.Round(180000.0 * seconds / formsAtSwitch / 86400, 1) : 0 });
                Environment.SetEnvironmentVariable(Pace, options.DelayMs.ToString());
                accelerated = true;
            }
            var done = Complete(state, refusals);
            stable = done ? stable + 1 : 0;
            if (watch.Elapsed - printed >= TimeSpan.FromSeconds(30) || stable == 2)
            {
                printed = watch.Elapsed;
                report.Line("PROGRESSION", new
                {
                    minutes = Math.Round(watch.Elapsed.TotalMinutes, 1), phase = Text(state, "phase"), message = Text(state, "message"), enCours = Flag(state, "running"),
                    total = Int(state, "total"), titres = Int(state, "indexed"), fiches = Int(state, "details"), attente = Int(state, "pending"), echecs = Int(state, "failed"),
                    titresVectorises = Int(state, "embedded"), bge = Text(bge, "state"), ticketsBge = Int(bge, "tickets"), ticketsPrets = Int(bge, "readyTickets"),
                    passages = Int(bge, "passages"), passagesPrets = Int(bge, "readyPassages"), solutions = Int(bge, "solutions"), solutionsPretes = Int(bge, "readySolutions"),
                    file = Int(bge, "queued"), ecartes = Int(bge, "skipped"), motif = Text(bge, "reason"), portail = portal.Counters(), memoire = Report.Memory()
                });
            }
            if (stable >= 2) break;
            if (watch.Elapsed.TotalMinutes >= options.SyncMinutes) { report.Line("SYNCHRO_BUDGET", new { minutes = options.SyncMinutes, note = "Budget de temps atteint, la couverture est partielle." }); break; }
            // After a pack, the titles that GLPI lists and the tickets that it refuses are progress too: no form nor passage is left to add.
            var reached = (Int(state, "indexed"), Int(state, "details"), Int(state, "failed"), Int(bge, "readyPassages"), Interlocked.Read(ref portal.SyncPages) + Interlocked.Read(ref portal.Refused));
            idle = reached == last ? idle + 1 : 0;
            last = reached;
            if (!Flag(state, "running"))
            {
                // The desktop restarts the worker from its idle tick. The bench does the same without waiting 30 minutes.
                restarts++;
                if (restarts <= 20 || restarts % 20 == 0) report.Line("RELANCE", new { restarts, phase = Text(state, "phase"), message = Text(state, "message") });
                if (idle >= 60) { report.Check("Synchro : progression sans blocage", false, $"Aucun titre, fiche ni passage nouveau en 5 minutes : {Text(state, "phase")} · {Text(state, "message")}"); break; }
                // What the person would see when « Reprendre » fails. The rest of the stage is still worth measuring.
                try { state = await session.Call("library.history.resume", new { }); }
                catch (SqliteException error) { report.Check("Synchro : la reprise demandée est enregistrée", false, error.Message); }
            }
        }
        Environment.SetEnvironmentVariable(Pace, null);
        var elapsed = watch.Elapsed;
        var total = Int(state, "total");
        if (importedAt > TimeSpan.Zero) report.Line("IMPORT_PACK", new { secondes = Math.Round(importedAt.TotalSeconds), titres = Int(state, "indexed"), fichesOuvertesEnsuite = Interlocked.Read(ref portal.Forms) });
        if (options.FromPack)
        {
            // Only the forms that the pack does not hold may be opened. The portal refuses the others before it counts them.
            var provided = TicketLibraryStore.ReadHistoryPackInfo(Path.Combine(AppContext.BaseDirectory, "distribution", "history.sqlite"));
            var opened = Interlocked.Read(ref portal.Forms);
            report.Check("Pack : importé par l'application, aucune fiche déjà fournie n'est rouverte dans GLPI", importedAt > TimeSpan.Zero && opened <= truth.Readable - provided.Bodies,
                $"{provided.Titles} titres, {provided.Bodies} fiches et {provided.PassageCount} passages fournis, import en {importedAt.TotalSeconds:F0} s, {opened} fiches ouvertes ensuite, {Interlocked.Read(ref portal.Refused)} refus");
        }
        report.Check("Inventaire : total distant égal au portail", total == portal.Total, $"{total} annoncés, {portal.Total} servis");
        report.Check("Inventaire : tous les titres en cache", Int(state, "indexed") == portal.Total, $"{Int(state, "indexed")} titres en {inventoryAt.TotalSeconds:F0} s, {Interlocked.Read(ref portal.SyncPages)} pages de {Portal.PageSize}");
        var measures = Database.Read(report, options.Total);
        var seconds2 = Math.Max(1, (elapsed - inventoryAt).TotalSeconds);
        report.Line("DEBITS", new
        {
            minutes = Math.Round(elapsed.TotalMinutes, 1), delaiEntreRequetesMs = options.DelayMs,
            fichesParHeure = Math.Round((measures.Confirmed - detailsAtSwitch) * 3600 / seconds2),
            passagesParHeure = Math.Round(measures.ReadyPassages * 3600 / seconds2), titresVectorises = Int(state, "embedded")
        });
        if (options.RequireComplete)
        {
            report.Check("Couverture : toutes les fiches lisibles confirmées", measures.Complete == truth.Readable, $"{measures.Complete} complètes, {truth.Readable} lisibles, {truth.Denied} refusées");
            report.Check("Couverture : tous les passages vectorisés", measures.Passages > 0 && measures.Passages == measures.ReadyPassages, $"{measures.ReadyPassages}/{measures.Passages}");
        }
        report.Check("Lecture : au moins une fiche complète confirmée", measures.Complete > 0, $"{measures.Complete} fiches complètes, {measures.Confirmed} acquittées");
        report.Check("Solutions : aucune clôture ni demande sans réponse marquée comme solution", measures.FalseSolutions == 0,
            $"{measures.FalseSolutions} tickets sans résolution portent un passage « solution » ; exemples : {string.Join(", ", measures.FalseExamples)}");
        report.Check("Solutions : résolutions en suivi, tâche ou action ancienne reconnues", measures.MissedSolutions == 0,
            $"{measures.MissedSolutions} tickets résolus sans passage « solution » ; exemples : {string.Join(", ", measures.MissedExamples)}");
        return measures;
    }

    // The application is closed, then opened again on the index that it already holds, as every morning. GLPI has not changed meanwhile.
    internal static async Task ReopenAsync(Portal portal, Options options, Report report, Database.Measures before)
    {
        var (upgraded, size) = await Database.UpgradeAsync();
        report.Line("PREMIERE_OUVERTURE", new { secondes = Math.Round(upgraded, 1), baseMo = size / 1048576, memoire = Report.Memory() });
        var parts = Database.Parts();
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var previous = portal.Observed;
        var opened = new System.Collections.Concurrent.ConcurrentQueue<int>();
        portal.Observed = (kind, value) => { seen.AddOrUpdate(kind, 1, (_, count) => count + 1); if (kind == "fiche") opened.Enqueue(value); previous?.Invoke(kind, value); };
        int Seen(string kind) => seen.GetValueOrDefault(kind);
        try
        {
            var watch = Stopwatch.StartNew();
            await using var session = await Session.OpenAsync(portal, options, report);
            Environment.SetEnvironmentVariable(Pace, options.DelayMs.ToString());
            await session.Call("library.history.get", new { });
            var started = watch.Elapsed.TotalSeconds;
            var witness = Corpus.Witnesses.First(item => item.Expected.Length > 0);
            var expected = witness.Expected.Select(id => Corpus.Place(id, options.Total).ToString()).ToHashSet();
            var scope = Database.Pass()!.Value.Scope;
            watch.Restart();
            var vectors = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, new[] { RelaisVectors.Cut(witness.Question) }, default);
            var embedded = watch.Elapsed.TotalSeconds;
            watch.Restart();
            var (items, compared) = await session.App.ScaleLibrary.SearchHistoryPassagesAsync(ObjectIdentity.Installation(Portal.List), scope, vectors![0], 40, default);
            var scanned = watch.Elapsed.TotalSeconds;
            var rank = items.Select((hit, position) => (hit, position)).Where(pair => expected.Contains(pair.hit.Id)).Select(pair => pair.position + 1).DefaultIfEmpty(0).First();
            watch.Restart();
            var state = await session.Call("library.history.resume", new { });
            var refusals = portal.Refusals();
            while (!Complete(state, refusals) && watch.Elapsed < TimeSpan.FromMinutes(20))
            {
                await Task.Delay(2000);
                state = await session.Call("library.history.get", new { });
            }
            var checkedIn = watch.Elapsed.TotalSeconds;
            await session.Call("library.history.pause", new { });
            var after = Database.Parts();
            report.Line("REDEMARRAGE_ECHELLE", new { ouvertureS = Math.Round(started, 1), vecteurQuestionS = Math.Round(embedded, 1), balayageS = Math.Round(scanned, 1), passagesCompares = compared, rangAttendu = rank,
                controleGlpiS = Math.Round(checkedIn, 1), phase = Text(state, "phase"), message = Text(state, "message"), demandes = seen, passages = after.Count, memoire = Report.Memory() });
            report.Check("Redémarrage sur l'index complet : la recherche par le sens répond avant tout contrôle auprès de GLPI", rank > 0 && compared == before.ReadyPassages,
                $"{witness.Key} au rang {rank}, {compared} passages comparés en {scanned:F1} s, {started:F1} s après l'ouverture");
            report.Check("Redémarrage sur l'index complet : ni inventaire relancé, ni fiche rouverte", Complete(state, refusals) && Seen("inventaire") == 0 && Seen("fiche") == 0,
                $"{Seen("inventaire")} pages d'inventaire, {Seen("modifications")} pages de modifications, {Seen("fiche")} fiches, {Seen("refus")} refus en {checkedIn:F0} s ; {Text(state, "phase")}");
            report.Check("Redémarrage sur l'index complet : aucun passage vectorisé de nouveau", after == parts, $"{after.Count} passages vectorisés, {parts.Count} avant la fermeture");

            // Two forms change, one at each end of the list, and one ticket is created on the server: the full index takes these three and nothing else.
            bool Closed(int id) => Corpus.Make(id, options.Total) is { Status: >= 5, Useful: false, Denied: false };
            int[] touched = [Enumerable.Range(1, options.Total).First(Closed), Enumerable.Range(0, options.Total).Select(back => options.Total - back).First(Closed)];
            foreach (var id in touched) portal.Touch(id, $"Redémarrage du service Quartzil{id} sur le poste. La connexion est rétablie, confirmé par l'utilisateur.");
            var added = portal.Append("Borne Obsidia1 : écran figé", "La borne Obsidia1 du hall reste figée sur l'accueil.");
            int[] expectedIds = [.. touched, added];
            var held = Database.Passages(touched);
            var known = held.Select(part => (part.Ticket, part.Hash)).ToHashSet();
            opened.Clear();
            watch.Restart();
            await session.Call("library.history.resume", new { });
            (int Ticket, string Hash, bool Ready, long Row)[] current = [], computed = [];
            do
            {
                await Task.Delay(2000);
                state = await session.Call("library.history.get", new { });
                if (!Complete(state, refusals)) continue;
                current = Database.Passages(expectedIds);
                computed = [.. current.Where(part => !known.Contains((part.Ticket, part.Hash)))];
            }
            while (watch.Elapsed < TimeSpan.FromMinutes(20) && !(current.All(part => part.Ready) && expectedIds.All(id => computed.Any(part => part.Ticket == id))));
            var updated = watch.Elapsed.TotalSeconds;
            await session.Call("library.history.pause", new { });
            // What the rest of the index holds, and in which rows, must not have moved. Read once everything is paused.
            var total = Database.Parts();
            current = Database.Passages(expectedIds);
            static (long Count, long Rows) Besides((long Count, long Last, long Rows) all, (int Ticket, string Hash, bool Ready, long Row)[] own) =>
                (all.Count - own.LongCount(part => part.Ready), all.Rows - own.Where(part => part.Ready).Sum(part => part.Row));
            var others = Besides(after, held);
            var others2 = Besides(total, current);
            var read = opened.Distinct().Order().ToArray();
            vectors = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, new[] { RelaisVectors.Cut($"Le service Quartzil{touched[^1]} ne répond plus, comment le relancer ?") }, default);
            (items, compared) = await session.App.ScaleLibrary.SearchHistoryPassagesAsync(ObjectIdentity.Installation(Portal.List), scope, vectors![0], 40, default);
            rank = items.Select((hit, position) => (hit, position)).Where(pair => pair.hit.Id == touched[^1].ToString()).Select(pair => pair.position + 1).DefaultIfEmpty(0).First();
            report.Line("MISE_A_JOUR_ECHELLE", new { secondes = Math.Round(updated, 1), modifies = touched, ajoute = added, fichesOuvertes = read, passagesCalcules = computed.Length, passages = total.Count, autresPassages = others2.Count, rangAjout = rank,
                passagesCompares = compared, memoire = Report.Memory() });
            report.Check("Mise à jour de l'index complet : seules les fiches modifiées ou créées sont ouvertes", read.SequenceEqual(expectedIds.Order()), $"ouvertes : {string.Join(", ", read.Take(12))} ; attendues : {string.Join(", ", expectedIds)}");
            report.Check("Mise à jour de l'index complet : seuls leurs passages nouveaux sont vectorisés",
                current.All(part => part.Ready) && expectedIds.All(id => computed.Any(part => part.Ticket == id)) && others2 == others,
                $"{computed.Length} passages calculés sur les {current.Length} de ces trois tickets, en {updated:F0} s ; {others2.Count} passages d'autres tickets, {others.Count} avant, mêmes lignes : {others2.Rows == others.Rows}");
            report.Check("Mise à jour de l'index complet : la recherche par le sens retrouve le suivi ajouté", rank is > 0 and <= 3, $"ticket {touched[^1]} au rang {rank}, {compared} passages comparés");
        }
        finally { portal.Observed = previous; Environment.SetEnvironmentVariable(Pace, null); }
    }

    internal static async Task SearchAsync(Session session, Options options, Report report)
    {
        var pass = Database.Pass();
        if (pass is null) { report.Check("Recherche locale : passe d'historique présente", false, "Aucune ligne history_pass."); return; }
        var installation = ObjectIdentity.Installation(Portal.List);
        var store = session.App.ScaleLibrary;
        foreach (var witness in Corpus.Witnesses.Where(item => item.Expected.Length > 0 && item.Key != "vpn-relance"))
        {
            var expected = witness.Expected.Select(id => Corpus.Place(id, options.Total).ToString()).ToHashSet();
            try
            {
                var watch = Stopwatch.StartNew();
                var vectors = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, new[] { RelaisVectors.Cut(witness.Question) }, default);
                var embedMs = watch.ElapsedMilliseconds;
                if (vectors is null || vectors.Length != 1 || vectors[0].Length != 1024) { report.Check($"Recherche locale · {witness.Key}", false, "BGE n'a pas rendu le vecteur de la question."); continue; }
                watch.Restart();
                var (items, compared) = await store.SearchHistoryPassagesAsync(installation, pass.Value.Scope, vectors[0], 40, default);
                var searchMs = watch.ElapsedMilliseconds;
                var rank = items.Select((hit, index) => (hit, index)).Where(pair => expected.Contains(pair.hit.Id)).Select(pair => pair.index + 1).DefaultIfEmpty(0).First();
                report.Line("RECHERCHE_LOCALE", new { witness.Key, vecteurQuestionMs = embedMs, balayageMs = searchMs, passagesCompares = compared, resultats = items.Count, rangAttendu = rank,
                    premiers = items.Take(5).Select(hit => new { hit.Id, hit.Solution, score = Math.Round(hit.Score, 3) }) });
                var check = $"Recherche locale · {witness.Key} : ticket attendu parmi les 40 premiers";
                if (rank == 0 && !options.RequireComplete && Database.Indexed(pass.Value.Run, expected) == 0)
                    report.Skip(check, $"Ticket {string.Join(", ", expected)} pas encore vectorisé dans le budget de temps, {compared} passages comparés en {searchMs} ms.");
                else report.Check(check, rank > 0, $"rang {rank}, {compared} passages comparés en {searchMs} ms");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                report.Check($"Recherche locale · {witness.Key}", false, error.GetType().Name + " : " + error.Message);
            }
        }
    }

    // What the engine itself counted: tokens kept from an earlier text, read, then written.
    private static string Step(RelaisHarnessEnginePhase phase) => phase switch
    {
        RelaisHarnessEnginePhase.Prompt => "lecture", RelaisHarnessEnginePhase.Generate => "ecriture", RelaisHarnessEnginePhase.Cached => "repris",
        RelaisHarnessEnginePhase.CacheSave => "sauvegarde", RelaisHarnessEnginePhase.CacheRestore => "restauration", _ => ""
    };

    internal static async Task ChatAsync(Session session, Options options, Report report)
    {
        var installation = ObjectIdentity.Installation(Portal.List);
        report.Line("ETAT_ASSISTANT", await session.TryCall("relais.agent.status", new { }));
        report.Line("ETAT_OPENCODE", await session.TryCall("relais.harness.status", new { }));
        var kbza = Stopwatch.StartNew();
        object status = new { };
        for (var attempt = 0; attempt < 72; attempt++)
        {
            status = await session.TryCall("relais.kbza.status", new { source = "live", installation });
            var name = status is JsonElement element ? Text(element, "state") : "erreur";
            if (name is not ("preparing" or "queued" or "running")) break;
            await Task.Delay(5000);
        }
        report.Line("ETAT_KBZA", new { secondes = Math.Round(kbza.Elapsed.TotalSeconds, 1), status });

        var conversation = ""; var before = new List<Verdicts.Reply>();
        var cases = new List<object>();
        // The application keeps no draft in its journal. On fictional tickets, the bench reads each of them
        // with the reason of its refusal, and the engine's own token counts.
        var drafts = new List<object>(); var engine = new List<RelaisHarnessEngineMeasure>();
        RelaisHarness.DraftChecked = (issue, prompt, text) => { lock (drafts) drafts.Add(new { t = Math.Round(session.Now, 1), refus = issue, caracteresConsigne = prompt.Length, consigne = prompt, texte = text }); };
        using var timings = RelaisHarnessServer.Observe(measure => { lock (engine) engine.Add(measure); });
        Witness[] asked = options.Cases.Count == 0 ? [.. Corpus.Witnesses] : [.. Corpus.Witnesses.Concat(Corpus.Ordinary).Where(item => options.Cases.Contains(item.Key))];
        var opening = Stopwatch.StartNew();
        await using var window = options.Window ? await Window.OpenAsync(session) : null;
        if (window is not null) report.Line("FENETRE", new { ouvertureSecondes = Math.Round(opening.Elapsed.TotalSeconds, 1), entete = await window.HeaderAsync(), operations = window.Operations });
        if (window is not null && options.Cancel) await Screens.CancelAsync(session, window, asked[0].Question, TimeSpan.FromMinutes(options.AskMinutes), report);
        foreach (var witness in asked)
        {
            lock (drafts) drafts.Clear();
            lock (engine) engine.Clear();
            var follow = witness.Key.EndsWith("-relance", StringComparison.Ordinal);
            var since = session.Now;
            using var reads = new LocalReads();
            var watch = Stopwatch.StartNew();
            JsonElement answer = default; var failure = ""; Window.Turn? turn = null;
            if (follow && window is not null && options.Saving) await Screens.SaveBetweenAsync(session, window, report);
            // The product sets no drafting deadline on CPU. This ceiling only protects the runner.
            using var ceiling = new CancellationTokenSource(TimeSpan.FromMinutes(options.AskMinutes));
            try
            {
                if (window is not null)
                {
                    turn = await window.AskAsync(witness.Question, follow, TimeSpan.FromMinutes(options.AskMinutes));
                    (answer, failure) = (turn.Answer, turn.Failure);
                }
                else answer = await session.Call("relais.agent.ask", new { question = witness.Question, requestId = "temoin-" + witness.Key, conversationId = follow ? conversation : "", reasoning = "balanced" }, ceiling.Token);
            }
            catch (OperationCanceledException) { failure = $"plafond du banc atteint ({options.AskMinutes} min)"; }
            catch (Exception error) { failure = error.GetType().Name + " : " + error.Message; }
            var seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
            var events = session.TakeEvents(since);
            object[] written0; RelaisHarnessEngineMeasure[] measured;
            lock (drafts) written0 = [.. drafts];
            lock (engine) measured = [.. engine.Where(item => Step(item.Phase).Length > 0)];
            if (!follow) conversation = Text(answer, "conversationId");

            var text = Text(answer, "answer");
            var issue = Text(answer, "draftIssue");
            var sources = Part(answer, "sources").ValueKind == JsonValueKind.Array ? Part(answer, "sources").EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            var cited = sources.Select(source => Text(source, "ticketId")).Where(id => id.Length > 0).ToArray();
            var solutions = sources.Where(source => Flag(source, "verifiedSolution")).Select(source => Text(source, "ticketId")).ToArray();
            var components = Part(answer, "components");
            var written = Flag(answer, "modelDraft") && issue.Length == 0 && text.Length > 0;
            // With a window, the words that are judged are those on screen.
            var raw = answer.ValueKind == JsonValueKind.Undefined ? "" : JsonSerializer.Serialize(answer, Report.Pretty);
            var reply = turn is null ? new Verdicts.Reply(written, text, Verdicts.Shown(answer), raw, failure, Text(answer, "mark"))
                : new Verdicts.Reply(written, turn.Screen.Text, Verdicts.Shown(answer), raw + "\n" + turn.Screen.Whole, failure, turn.Screen.Mark);
            if (!follow) before.Clear();
            var judged = Verdicts.Read(witness, options.Total, reply, [.. before]);
            before.Add(reply);
            var summary = new
            {
                witness.Key, witness.Question, attendu = witness.Verdict, verdict = judged.Verdict, precision = judged.Detail, secondes = seconds, erreur = failure, redigeParOpenCode = written, motifRejet = issue,
                mode = Text(answer, "mode"), caracteres = text.Length, reponse = text.Length <= 900 ? text : text[..900] + "…", sourcesMontrees = cited, solutionsVerifiees = solutions, reperes = judged.Cited, reperesInconnus = judged.Unknown,
                sourcesNonCitees = reply.Sources.Where((_, index) => !judged.Cited.Contains(index + 1)).Select(source => source.Ticket).ToArray(), mention = reply.Mark,
                opencode = Text(Part(components, "opencode"), "state"), kbza = Text(Part(components, "kbza"), "state"),
                bge = Text(Part(components, "meaning"), "state"), reclasseur = Text(Part(components, "rerank"), "state"),
                conservation = Text(Part(answer, "learning"), "state"), conservationDetail = Text(Part(answer, "learning"), "message"), reprise = Text(answer, "historyNotice"),
                consultation = Known(Part(answer, "consultation")), duree = Known(Part(answer, "timing")),
                moteur = measured.Select(item => new { phase = Step(item.Phase), instance = item.Instance, horloge = Math.Round(item.ElapsedMs / 1000, 1), jetons = item.Tokens, secondes = Math.Round(item.Milliseconds / 1000, 1), jetonsParSeconde = Math.Round(item.TokensPerSecond, 1) }),
                brouillons = written0.Length, etapes = events.Count, memoire = Report.Memory(), ecran = turn is null ? null : Screens.Told(turn)
            };
            cases.Add(summary);
            report.Line("CAS_CHAT", summary);
            report.Line("BASE_LOCALE", new { witness.Key, secondes = seconds, lectures = reads.Told() });
            report.Save($"chat-{witness.Key}.json", new { summary, brouillons = written0, reponse = Known(answer), evenements = events });
            foreach (var draft in written0) report.Line("BROUILLON", draft);
            report.Check($"Chat · {witness.Key} : aucune fausse référence ni solution interdite", judged.Verdict is not (Verdicts.Critical or Verdicts.Failed), judged.Detail);
            report.Check($"Chat · {witness.Key} : {witness.Verdict}", judged.Verdict == Verdicts.Compliant,
                $"{judged.Verdict} en {seconds} s ; {judged.Detail} ; sources {string.Join(",", cited)} ; rejet « {issue} »");
            // Left out of the memory, an exchange is missing from the conversation once it is opened again.
            if (written) report.Check($"Chat · {witness.Key} : l'échange est conservé dans KBZA", Text(Part(answer, "learning"), "state") == "stored", Text(Part(answer, "learning"), "message"));
            if (window is not null && turn is not null)
            {
                await Screens.CheckAsync(window, turn, witness.Key, written ? text : "", reply.Sources, report);
                Screens.Operations(witness.Key, session.EventsSince(since), report);
            }
        }
        if (window is not null) Screens.Finish(window, report);
        RelaisHarness.DraftChecked = null;
        report.Save("chat.json", cases);
    }
}

internal static class Database
{
    internal sealed record Measures(long Titles, long Confirmed, long Complete, long Passages, long ReadyPassages, long SolutionPassages, long SolutionTickets,
        int FalseSolutions, string[] FalseExamples, int MissedSolutions, string[] MissedExamples);

    internal static string? Find()
    {
        var root = AppPaths.DataRoot;
        return Directory.Exists(root) ? Directory.EnumerateFiles(root, "glpi-pilot-library.db", SearchOption.AllDirectories).FirstOrDefault() : null;
    }

    internal static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 60 }.ToString());
        connection.Open();
        return connection;
    }

    // The cache of an earlier version has no index of the states of its tickets: the first opening makes it, once. It is taken away here, then
    // the application's own store opens the same file.
    internal static async Task<(double Seconds, long Bytes)> UpgradeAsync()
    {
        var path = Find()!;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 60 }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP INDEX ticket_library_tickets_state";
            command.ExecuteNonQuery();
        }
        var watch = Stopwatch.StartNew();
        await new TicketLibraryStore(path).InitializeAsync();
        return (watch.Elapsed.TotalSeconds, new FileInfo(path).Length);
    }

    internal static long Scalar(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        return command.ExecuteScalar() is { } result and not DBNull ? Convert.ToInt64(result) : 0;
    }

    internal static (string Run, string Scope)? Pass()
    {
        if (Find() is not { } path) return null;
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT run, scope FROM history_pass ORDER BY rowid DESC LIMIT 1";
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    // Every vector of the passages, and the rows that hold them: a passage that is made again takes another row.
    internal static (long Count, long Last, long Rows) Parts()
    {
        if (Find() is not { } path) return default;
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*),COALESCE(MAX(rowid),0),COALESCE(SUM(rowid),0) FROM history_bge_parts WHERE vector IS NOT NULL";
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)) : default;
    }

    // The passages of a few tickets and their rows: what an incremental update did to a full index.
    internal static (int Ticket, string Hash, bool Ready, long Row)[] Passages(int[] tickets)
    {
        if (Find() is not { } path) return [];
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT t.ticket_id,p.hash,p.vector IS NOT NULL,p.rowid FROM history_bge_tickets t CROSS JOIN history_bge_parts p ON p.run=t.run AND p.ticket_key=t.ticket_key"
            + $" WHERE t.ticket_id IN ({string.Join(',', tickets.Select(id => $"'{id}'"))})";
        using var reader = command.ExecuteReader();
        var parts = new List<(int, string, bool, long)>();
        while (reader.Read())
            if (int.TryParse(reader.GetString(0), out var ticket)) parts.Add((ticket, reader.GetString(1), reader.GetBoolean(2), reader.GetInt64(3)));
        return [.. parts];
    }

    // The tickets whose whole form this cache holds: all that the application can know without GLPI.
    internal static HashSet<int> Forms()
    {
        var forms = new HashSet<int>();
        if (Find() is not { } path) return forms;
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_extract(document_json,'$.seed.ticket.id') FROM ticket_library_tickets WHERE detail_complete=1 AND details_current=1 AND json_valid(document_json)";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (!reader.IsDBNull(0) && int.TryParse(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture), out var id)) forms.Add(id);
        return forms;
    }

    // How many of these tickets can be found by meaning: at least one of their passages has its vector.
    internal static long Indexed(string run, IReadOnlyCollection<string> tickets)
    {
        if (Find() is not { } path) return 0;
        using var connection = Open(path);
        return tickets.Sum(ticket => Scalar(connection, "SELECT COUNT(*) FROM history_bge_tickets WHERE run=$r AND ticket_id=$t AND ready>0", ("$r", run), ("$t", ticket)));
    }

    // Counted in the local cache itself, not in the progress panel.
    internal static Measures Read(Report report, int total)
    {
        var empty = new Measures(0, 0, 0, 0, 0, 0, 0, 0, [], 0, []);
        if (Find() is not { } path || Pass() is not { } pass) { report.Check("Cache local : base de l'historique présente", false, "glpi-pilot-library.db ou history_pass absent."); return empty; }
        try
        {
            using var connection = Open(path);
            var run = ("$r", (object)pass.Run);
            var titles = Scalar(connection, "SELECT COUNT(*) FROM ticket_search_index_rows WHERE run_id=$r", run);
            var confirmed = Scalar(connection, "SELECT COUNT(*) FROM history_queue WHERE run=$r AND pending=0", run);
            var waiting = Scalar(connection, "SELECT COUNT(*) FROM history_queue WHERE run=$r AND pending=1", run);
            var failing = Scalar(connection, "SELECT COUNT(*) FROM history_queue WHERE run=$r AND pending=1 AND failures>0", run);
            var complete = Scalar(connection, """
                SELECT COUNT(*) FROM ticket_library_tickets t
                WHERE t.detail_complete=1 AND t.details_current=1 AND json_valid(t.document_json)
                  AND json_extract(t.document_json,'$.detailsCurrent')=1
                  AND COALESCE(json_extract(t.document_json,'$.confirmationPending'),0)=0
                  AND length(t.content_hash)=64 AND json_extract(t.document_json,'$.confirmedContentHash')=t.content_hash
                """);
            var passages = Scalar(connection, "SELECT COALESCE(SUM(total),0) FROM history_bge_tickets WHERE run=$r", run);
            var ready = Scalar(connection, "SELECT COUNT(*) FROM history_bge_parts p JOIN history_bge_tickets t ON t.run=p.run AND t.ticket_key=p.ticket_key WHERE p.run=$r AND p.vector IS NOT NULL", run);
            var solutionParts = Scalar(connection, "SELECT COALESCE(SUM(solutions),0) FROM history_bge_tickets WHERE run=$r", run);
            var titleVectors = Scalar(connection, "SELECT COALESCE(MAX(embedded),0) FROM ticket_search_index_progress WHERE run_id=$r", run);
            var byOutcome = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
            var falseIds = new List<string>(); var missedIds = new List<string>(); long solutionTickets = 0;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT ticket_id, total, ready, solutions FROM history_bge_tickets WHERE run=$r";
                command.Parameters.AddWithValue("$r", pass.Run);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!int.TryParse(reader.GetString(0), out var id) || id < 1 || id > total) continue;
                    var ticket = Corpus.Make(id, total);
                    var row = byOutcome.TryGetValue(ticket.Outcome.ToString(), out var known) ? known : byOutcome[ticket.Outcome.ToString()] = new int[4];
                    row[0]++; row[1] += reader.GetInt32(1); row[2] += reader.GetInt32(2);
                    var flagged = reader.GetInt32(3) > 0;
                    if (flagged) { row[3]++; solutionTickets++; }
                    if (flagged && !ticket.Useful && falseIds.Count < 100000) falseIds.Add(id.ToString());
                    if (!flagged && ticket.Useful && ticket.Status >= 5) missedIds.Add(id.ToString());
                }
            }
            report.Line("COMPTEURS_CACHE", new
            {
                titres = titles, titresVectorises = titleVectors, fichesAcquittees = confirmed, fichesEnAttente = waiting, fichesEnEchec = failing, fichesUniquesCompletes = complete,
                passages, passagesVectorises = ready, passagesSolution = solutionParts, ticketsAvecSolution = solutionTickets,
                parIssue = byOutcome.ToDictionary(pair => pair.Key, pair => new { tickets = pair.Value[0], passages = pair.Value[1], vectorises = pair.Value[2], avecSolution = pair.Value[3] }),
                tailleBaseMo = new FileInfo(path).Length / 1048576
            });
            return new(titles, confirmed, complete, passages, ready, solutionParts, solutionTickets, falseIds.Count, [.. falseIds.Take(8)], missedIds.Count, [.. missedIds.Take(8)]);
        }
        catch (SqliteException error)
        {
            report.Check("Cache local : compteurs lisibles", false, error.Message);
            return empty;
        }
    }
}
