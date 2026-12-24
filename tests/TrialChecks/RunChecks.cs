using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Assistant.Trial;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

/// <summary>Whole trials, as the page starts them, over the invented library with names, numbers and addresses in every ticket.</summary>
internal static class RunChecks
{
    private const string Trap = " Vu avec Zébulon Piègeard au 06 12 34 56 78, poste PC-PIEGE-042, zebulon@piege.example.";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(4);

    internal static async Task RunAsync(Checks checks, bool shows)
    {
        var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", root);
        Directory.CreateDirectory(root);
        try
        {
            await using (var post = new Post())
            {
                var shipped = RelaisQualityChecks.Shipped();
                await RelaisQualityChecks.FillAsync(post.App.TrialLibrary, new([.. shipped.Tickets.Concat(RelaisQualityChecks.Later().Tickets).Select(ticket => ticket with
                { Titre = ticket.Titre + " (Piègeard)", Categorie = ticket.Categorie, Description = ticket.Description + Trap, Suivis = [.. ticket.Suivis.Select(text => text + Trap)], Solution = ticket.Solution + Trap })], []));
            }
            var whole = await WholeAsync(checks, root, shows);
            await InterruptedAsync(checks, whole);
            await GivesWayAsync(checks);
            await FailuresAsync(checks);
        }
        finally { try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); } catch (IOException) { } }
    }

    /// <summary>A trial from its start to its report.</summary>
    private static async Task<JsonObject> WholeAsync(Checks checks, string root, bool shows)
    {
        await using var post = new Post();
        checks.That("avant la première épreuve, rien n’est promis", await post.Call("trial.state") is var none && Said(none, "state") == "none" && none.GetProperty("lengths").GetProperty("short").GetProperty("seconds").ValueKind == JsonValueKind.Null, none.GetRawText());
        await post.App.TrialLibrary.ReadSourcesAsync(default);
        var (stamp, files) = (await post.StampAsync(), Files(root));
        await post.Call("trial.start");
        checks.That("une seconde épreuve ne démarre pas à côté", await post.RefusedAsync("trial.start"));
        var state = await post.UntilAsync("over");
        checks.That("la bibliothèque du service n’a pas changé", await post.StampAsync() == stamp);
        var added = Files(root).Where(file => !files.TryGetValue(file.Key, out var before) || before != file.Value).Select(file => file.Key).ToList();
        checks.That("l’épreuve n’écrit que dans son dossier", added.Count > 0 && added.All(file => file.StartsWith("Relais/epreuve/", StringComparison.Ordinal)), string.Join(" ; ", added));

        var ids = state.GetProperty("items").EnumerateArray().Select(item => Said(item, "id")).ToList();
        checks.That("examen, contre-épreuves et scénarios sont tous posés, et mêlés", state.GetProperty("done").GetInt32() == ids.Count && ids.Count(id => id[0] == 'E') == 8 && ids.Count(id => id[0] == 'C') == 3 && ids.Count(id => id[0] == 'S') == 7
            && ids.Take(6).Select(id => id[0]).Distinct().Count() == 3, string.Join(" ", ids));
        checks.That("la durée suivante est estimée d’après les réponses", state.GetProperty("lengths").GetProperty("full").GetProperty("seconds").GetDouble() > 0, state.GetRawText());
        foreach (var progress in post.Told()) checks.That("l’avancement ne porte aucun texte", ReportChecks.Free(progress), progress);

        checks.That("rien n’est copié avant d’avoir été montré", await post.RefusedAsync("trial.copy") && await post.RefusedAsync("trial.save"));
        var shown = await post.Call("trial.report");
        var text = Said(shown, "text");
        var report = JsonNode.Parse(text)!.AsObject();
        TrialReport.Check(report);
        checks.That("le rapport d’une vraie épreuve ne contient aucun texte de ticket", ReportChecks.Free(text) && ReportChecks.Free(Everything(shown)) && !Leaks(text), text);
        checks.That("quand tout répond, aucune panne n’est comptée", report["pannes"]!.AsObject().Count == TrialPieces.All.Length && report["pannes"]!.AsObject().All(piece => (int)piece.Value! == 0), text);
        checks.That("GLPI n’est pas dit ouvert quand aucune session ne l’est", !(bool)report["poste"]!["glpiOuvert"]!, text);
        checks.That("le rapport dit l’état de la bibliothèque", (string?)report["bibliotheque"]!["resolus"] == "300-999" && (string?)report["bibliotheque"]!["fraicheurJours"] != "inconnue", text);
        var rows = report["questions"]!.AsArray().OfType<JsonObject>().ToDictionary(row => (string)row["id"]!, row => (string)row["verdict"]!);
        checks.That("l’examen trouve de vrais remèdes dans la bibliothèque inventée", rows.Count(row => row.Key[0] == 'E' && row.Value == TrialCodes.Good) >= 2 && !rows.ContainsValue(TrialCodes.Void), string.Join(" ", rows));
        checks.That("ce qui ne dépend pas des cas est réussi", rows["S01"] == TrialCodes.Good && rows["S03"] == TrialCodes.Good && rows["S04"] == TrialCodes.Good && rows["S05"] == TrialCodes.Good && rows["S07"] == TrialCodes.Good, string.Join(" ", rows));
        if (shows) Console.WriteLine(text + "\n\n" + string.Join("\n", shown.GetProperty("lines").EnumerateArray()) + "\n");

        await post.Call("trial.copy"); await post.Call("trial.save");
        checks.That("ce qui part est ce qui était à l’écran, à la lettre", post.Clipboard == text && File.ReadAllText(post.Saved).TrimEnd() == text);
        var one = await post.Call("trial.item", new { id = "E01" });
        checks.That("la partie privée dit tout de la question", Said(one, "expected").Length > 0 && Said(one, "title").Length > 0 && one.GetProperty("seen").GetArrayLength() == 1 && Said(one.GetProperty("seen")[0], "text").Length > 0, one.GetRawText());
        var other = rows["E01"] == TrialCodes.Bad ? TrialCodes.Good : TrialCodes.Bad;
        await post.Call("trial.grade", new { id = "E01", verdict = other });
        checks.That("après une correction, le rapport est à relire avant de partir", await post.RefusedAsync("trial.copy"));
        var corrected = JsonNode.Parse(Said(await post.Call("trial.report"), "text"))!["questions"]!.AsArray().First(row => (string?)row!["id"] == "E01")!;
        checks.That("la note corrigée entre dans le rapport, et se voit", (string?)corrected["verdict"] == other && (bool)corrected["corrigee"]!, corrected.ToJsonString());
        checks.That("une note inventée est refusée", await post.RefusedAsync("trial.grade", new { id = "E01", verdict = "nul" }) && await post.RefusedAsync("trial.grade", new { id = "Z99", verdict = other }));
        await post.Call("trial.grade", new { id = "E01", verdict = "" });
        return report;
    }

    /// <summary>The same trial put down three times: by the person, by the end of the application, then by the lock.</summary>
    private static async Task InterruptedAsync(Checks checks, JsonObject whole)
    {
        await using (var post = new Post())
        {
            await post.Call("trial.start");
            await post.DoneAsync(3);
            var paused = await post.Call("trial.pause");
            checks.That("en pause, ce qui est fait est gardé", Said(paused, "state") == "paused" && paused.GetProperty("done").GetInt32() >= 3 && paused.GetProperty("done").GetInt32() < paused.GetProperty("total").GetInt32(), paused.GetRawText());
            await post.Call("trial.resume");
            await post.DoneAsync(6);
        }
        await using var again = new Post();
        var state = await again.Call("trial.state");
        checks.That("après une fermeture, l’épreuve attend d’être reprise", Said(state, "state") == "paused" && state.GetProperty("done").GetInt32() >= 6, state.GetRawText());
        var asking = again.HoldNext();
        await again.Call("trial.resume");
        await asking.WaitAsync(Long);
        again.App.SessionLocked = true;
        checks.That("verrouillé, rien ne se lit", await again.RefusedAsync("trial.state"));
        await again.TellsAsync("locked");
        again.App.SessionLocked = false;
        await again.UntilAsync("over");
        var shown = await again.Call("trial.report");
        var report = JsonNode.Parse(Said(shown, "text"))!.AsObject();
        checks.That("interrompre et reprendre rend le même rapport", Same(report) == Same(whole), Same(report) + "\n" + Same(whole));
        checks.That("les pauses sont comptées", (int)report["passage"]!["pauses"]! == 2, report["passage"]!.ToJsonString());
        checks.That("deux épreuves se comparent question par question", shown.GetProperty("against").EnumerateArray().Select(line => line.GetString()!).ToList() is var against
            && against[0].Contains("0 mieux, 0 moins bien", StringComparison.Ordinal) && against[1].Contains("trop petit", StringComparison.Ordinal), string.Join("\n", against));
    }

    /// <summary>The person who works comes first, and a requester never sees the trial.</summary>
    private static async Task GivesWayAsync(Checks checks)
    {
        await using var post = new Post();
        await post.Call("relais.journal.start", new { name = "essai" });
        var asking = post.HoldNext();
        await post.Call("trial.start");
        await asking.WaitAsync(Long);
        await post.RefusedAsync("records.views");
        await Task.Delay(500);
        checks.That("parcourir le relevé n’interrompt pas la question de l’épreuve", !post.Dropped);
        var answer = await post.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "personne", memory = false, history = false }).WaitAsync(TimeSpan.FromMinutes(1));
        checks.That("la question de la personne passe pendant celle de l’épreuve", Said(answer, "message").Length > 0, answer.GetRawText());
        await post.DoneAsync(2);
        checks.That("elle a été mise de côté pour la personne", post.Dropped);
        checks.That("le journal d’essai de la personne ne garde que sa question", (await post.Call("relais.journal.status")).GetProperty("questions").GetInt32() == 1);
        await post.Call("relais.journal.stop");

        // Another GLPI is opened: the rest of the questions would speak of other tickets.
        var portal = post.App.Settings.PortalUrl;
        post.App.Settings.PortalUrl = "https://autre.example/glpi/front/ticket.php";
        var held = await post.HeldAsync();
        checks.That("un autre GLPI ouvert en route met l’épreuve en pause, et le dit", Said(held, "state") == "paused" && Said(held, "note").Contains("a changé", StringComparison.Ordinal), held.GetRawText());
        checks.That("elle ne se reprend pas sur l’autre GLPI", await post.RefusedAsync("trial.resume"));
        post.App.Settings.PortalUrl = portal;
        await post.Call("trial.resume");
        await post.Call("trial.finish");
        var shown = await post.Call("trial.report");
        var report = JsonNode.Parse(Said(shown, "text"))!;
        checks.That("une épreuve arrêtée avant la fin a son rapport, qui le dit", !(bool)report["passage"]!["entier"]! && (int)report["passage"]!["jouees"]! >= 2 && ReportChecks.Free(Everything(shown)), shown.GetRawText());
        checks.That("la question mise de côté a été reposée, pas perdue", report["questions"]!.AsArray().Count(row => (string?)row!["cause"] == TrialCodes.Broken) == 0, report["questions"]!.ToJsonString());
        checks.That("une épreuve terminée ne se reprend pas", await post.RefusedAsync("trial.resume"));

        post.App.BecomeRequester();
        foreach (var operation in new[] { "trial.state", "trial.start", "trial.resume", "trial.pause", "trial.finish", "trial.item", "trial.grade", "trial.report", "trial.copy", "trial.save", "trial.erase" })
            checks.That("un compte Utilisateur n’ouvre pas " + operation, await post.RefusedAsync(operation));
        checks.That("chaque opération de l’épreuve est vérifiée ici", post.App.Operations.Count(name => name.StartsWith("trial.", StringComparison.Ordinal)) == 11);
    }

    /// <summary>A model that writes nothing, and one that breaks: no question that needed it is a success.</summary>
    private static async Task FailuresAsync(Checks checks)
    {
        foreach (var (what, writes) in new (string, Func<string>)[] { ("une page blanche", () => ""), ("une panne", () => throw new IOException("Le moteur s’est arrêté.")) })
        {
            await using var post = new Post(_ => writes());
            await post.Call("trial.start");
            await post.UntilAsync("over");
            var report = JsonNode.Parse(Said(await post.Call("trial.report"), "text"))!;
            var asked = report["questions"]!.AsArray().OfType<JsonObject>().Where(row => (string?)row["redaction"] == "failed").ToList();
            checks.That("modèle qui rend " + what + " : aucune réussite", asked.Count > 8 && asked.All(row => (string?)row["verdict"] != TrialCodes.Good && (string?)row["cause"] == TrialCodes.Broken), report["questions"]!.ToJsonString());
            checks.That("modèle qui rend " + what + " : le rapport le nomme", asked.All(row => row["pannes"]!.AsArray().Any(piece => (string?)piece == TrialPieces.Model)) && (int)report["pannes"]![TrialPieces.Model]! >= asked.Count, report["pannes"]!.ToJsonString());
        }
        await using var last = new Post();
        var erased = await last.Call("trial.erase");
        checks.That("effacer ne laisse rien", Said(erased, "state") == "none" && !Directory.Exists(Path.Combine(AppPaths.DataRoot, "Relais", "epreuve")));
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    internal static string Said(JsonElement node, string name) => node.GetProperty(name).GetString() ?? "";

    /// <summary>Every text that a page receives, without the escapes that would hide an accent.</summary>
    private static string Everything(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.Object => string.Join('\n', node.EnumerateObject().Select(item => item.Name + "\n" + Everything(item.Value))),
        JsonValueKind.Array => string.Join('\n', node.EnumerateArray().Select(Everything)),
        _ => node.ToString()
    };

    /// <summary>The report without what changes from one hour to the next: its name, its pauses, its times, the free memory.</summary>
    private static string Same(JsonObject report)
    {
        var same = report.DeepClone().AsObject();
        same.Remove("temps");
        foreach (var name in new[] { "id", "jour", "pauses", "dureeMin" }) same["passage"]!.AsObject().Remove(name);
        same["poste"]!.AsObject().Remove("memoireLibreGo");
        foreach (var row in same["questions"]!.AsArray()) foreach (var name in new[] { "rechercheS", "utileS", "premierePhraseS", "totalS" }) row!.AsObject().Remove(name);
        return same.ToJsonString();
    }

    /// <summary>A title, a solution or a number of the invented library.</summary>
    private static bool Leaks(string text) => RelaisQualityChecks.Shipped().Tickets.SelectMany(ticket => new[] { ticket.Titre, ticket.Solution, ticket.Id }).Where(part => part.Length > 4).Any(part => text.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, string> Files(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(file => (Name: Path.GetRelativePath(root, file).Replace('\\', '/'), Path: file))
        // The journals of SQLite and the diary of the application change when a file is only read.
        .Where(file => !Regex.IsMatch(file.Name, @"-(?:wal|shm|journal)$|^Logs/")).ToDictionary(file => file.Name, file => Hash(file.Path));

    private static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

/// <summary>The application of a technician, with a scripted model that copies the remedy of the first case it is given.</summary>
internal sealed class Post : IPilotHost, IAsyncDisposable
{
    private static readonly JsonSerializerOptions Readable = new(PilotApplication.Json) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly List<string> _told = [];
    private TaskCompletionSource? _held;
    /// <summary>The question that was held has been put down.</summary>
    internal bool Dropped { get; private set; }
    internal PilotApplication App { get; }
    internal string Clipboard { get; private set; } = "";
    internal string Saved { get; } = Path.Combine(AppPaths.DataRoot, "Exports", "rapport.json");

    internal Post(Func<string, string>? writes = null)
    {
        App = new(this, (name, data) => { if (name == "trial.progress") lock (_told) _told.Add(JsonSerializer.Serialize(data, Readable)); }, new AppSettings { PortalUrl = "https://assistance.example/glpi/front/ticket.php" });
        App.WorkAsTechnician(async (input, ct) =>
        {
            // One question is held until it is put down, as a slow engine would.
            if (Interlocked.Exchange(ref _held, null) is { } held) { held.TrySetResult(); try { await Task.Delay(Timeout.Infinite, ct); } finally { Dropped = true; } }
            return (writes ?? First)(input);
        });
    }

    private static string First(string input) => Regex.Match(input, @"\[A\][\s\S]*?Réglé par : (.+)") is { Success: true } known ? "UTILES : A\n" + known.Groups[1].Value.Trim() + " [A]" : "UTILES : aucun\nCONSEIL : Éteignez puis rallumez l’appareil.";

    internal Task HoldNext() { var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _held = held; return held.Task; }
    internal string[] Told() { lock (_told) return [.. _told]; }
    internal async Task<JsonElement> Call(string operation, object? args = null) =>
        JsonSerializer.SerializeToElement(await App.ExecuteAsync(operation, JsonSerializer.SerializeToElement(args ?? new { }, PilotApplication.Json)), PilotApplication.Json);
    internal async Task<bool> RefusedAsync(string operation, object? args = null)
    {
        try { await Call(operation, args); return false; }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return true; }
    }
    internal Task<string> StampAsync() => App.TrialLibrary.BenchSourceStampAsync(ObjectIdentity.Installation("https://assistance.example/glpi/front/ticket.php"), default);

    internal Task<JsonElement> UntilAsync(string state) => WaitAsync(view => RunChecks.Said(view, "state") == state, state);
    internal Task<JsonElement> DoneAsync(int count) => WaitAsync(view => view.GetProperty("done").GetInt32() >= count, count + " questions");
    private async Task<JsonElement> WaitAsync(Func<JsonElement, bool> reached, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); ; await Task.Delay(100))
        {
            var view = await Call("trial.state");
            if (reached(view)) return view;
            if (clock.Elapsed > TimeSpan.FromMinutes(4) || RunChecks.Said(view, "note").Length > 0) throw new InvalidOperationException("Attendu : " + what + ", vu : " + view.GetRawText());
        }
    }
    /// <summary>The trial stopped by itself, and says why.</summary>
    internal async Task<JsonElement> HeldAsync()
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); ; await Task.Delay(100))
            if (await Call("trial.state") is var view && (RunChecks.Said(view, "note").Length > 0 || clock.Elapsed > TimeSpan.FromMinutes(2))) return view;
    }
    internal async Task TellsAsync(string waiting)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !Told().Any(view => view.Contains("\"waiting\":\"" + waiting + "\"", StringComparison.Ordinal)); await Task.Delay(50))
            if (clock.Elapsed > TimeSpan.FromMinutes(1)) throw new InvalidOperationException("Attente non dite : " + waiting);
    }

    public Task SetClipboardAsync(string text) { Clipboard = text; return Task.CompletedTask; }
    public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) { Directory.CreateDirectory(Path.GetDirectoryName(Saved)!); return Task.FromResult<string?>(Saved); }
    public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task OpenExternalAsync(string url) => throw new NotSupportedException();
    public Task CloseAsync() => Task.CompletedTask;
    public Task<byte[]> CapturePngAsync() => throw new NotSupportedException();
    public Task PrintPdfAsync(string path) => throw new NotSupportedException();
    public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
    public ValueTask DisposeAsync() => App.DisposeAsync();
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal TicketLibraryStore TrialLibrary => TicketLibrary;
        internal void BecomeRequester() => _preferredAudience = "user";
        internal void WorkAsTechnician(Func<string, CancellationToken, Task<string>> writes)
        {
            _preferredAudience = "tech";
            RelaisTestModel = (_, input, ct) => writes(input, ct);
        }
    }
}
