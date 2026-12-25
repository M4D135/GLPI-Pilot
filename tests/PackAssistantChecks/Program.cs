using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
using Microsoft.Playwright;

// The assembled pack, opened for real: its own window, its own engines, and questions typed in the page « Assistant » as a person types them. The
// library is the invented one: no GLPI is reached, and nothing of this Windows account is read or written.
//   PackAssistantChecks --dossier <extracted pack> --sortie <folder> [--memoire] [--epreuve] | [--commune]
//     --memoire : the pack holds the real memory engine: every question of a technician reads it, and what a person noted comes back.
//     --epreuve : the page « Tester l'assistant » then runs its short trial, and its report is kept.
//     --commune : tickets of this morning tell one breakdown, and only the questions about it are asked.
string Option(string name) => Array.IndexOf(args, "--" + name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : throw new ArgumentException("--" + name + " manque.");
var pack = Path.GetFullPath(Option("dossier")).TrimEnd(Path.DirectorySeparatorChar);
var output = Directory.CreateDirectory(Path.GetFullPath(Option("sortie"))).FullName;
if (!OperatingSystem.IsWindows() || !Environment.UserInteractive) throw new InvalidOperationException("Cet essai demande une session de bureau Windows.");
if (Process.GetProcessesByName("GLPI-Pilot").Length > 0) throw new InvalidOperationException("Une autre fenêtre GLPI-Pilot est déjà ouverte.");
var state = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Assistant-" + Guid.NewGuid().ToString("N"))).FullName;
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", state);

var clock = Stopwatch.StartNew();
int asked = 0, passed = 0;
var memory = args.Contains("--memoire");
// What the memory engine did for each question.
var recalled = new List<(string Name, string State)>();
var former = new DirectoryInfo(Path.Combine(pack, "wad", "components", "kbza"));
var (replaced, lost) = (former.Exists, false);
var records = new List<object>();
void Say(string text) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{clock.Elapsed.TotalSeconds,7:0.0}] {text}"));
void Check(bool yes, string what) { asked++; if (yes) passed++; Say((yes ? "OK     " : "ROUGE  ") + what); }

const string Site = "https://assistance.example/glpi";
var shipped = RelaisQualityChecks.Shipped();
var later = RelaisQualityChecks.Later();
var database = new LibraryPreferences().DatabasePath;
Directory.CreateDirectory(Path.GetDirectoryName(database)!);
var store = new TicketLibraryStore(database);
await RelaisQualityChecks.FillAsync(store, new([.. shipped.Tickets, .. later.Tickets], []));
// GLPI numbers its tickets in order: those of this morning follow all the others.
var coming = shipped.Tickets.Concat(later.Tickets).Max(ticket => long.Parse(ticket.Id, CultureInfo.InvariantCulture)) + 1;
if (!args.Contains("--commune")) await OpenTicketAsync("30001", "File d’attente bloquée sur le serveur d’impression", "Plus aucun document ne sort : la file d’attente du serveur d’impression est bloquée.");
if (args.Contains("--commune"))
{
    var morning = DateTime.Now.AddHours(-3);
    (string Title, string Told)[] today =
    [
        ("Outlook reste déconnecté", "Depuis ce matin Outlook affiche « Déconnecté » en bas de la fenêtre et je ne reçois plus aucun message."),
        ("Plus de mails", "Je ne reçois plus de mails depuis 8 h. Outlook dit qu’il essaie de se connecter au serveur."),
        ("Messagerie en panne ?", "Ma messagerie Outlook ne se connecte plus au serveur ce matin, impossible d’envoyer un mail."),
        ("Outlook ne se connecte pas", "Impossible d’ouvrir ma boîte mail, Outlook tourne sans se connecter au serveur."),
        ("Mails bloqués", "Mes mails restent dans la boîte d’envoi, Outlook est déconnecté depuis ce matin."),
        ("Toner vide", "Le copieur du deuxième étage demande un toner noir."),
        ("Nouvel arrivant lundi", "Merci de préparer un poste pour une personne qui arrive lundi."),
        ("Écran noir", "Mon deuxième écran ne s’allume plus.")
    ];
    foreach (var (index, ticket) in today.Index()) await OpenTicketAsync((coming + index).ToString(CultureInfo.InvariantCulture), ticket.Title, ticket.Told, morning.AddMinutes(11 * index));
}
File.WriteAllText(Path.Combine(state, "settings.json"), JsonSerializer.Serialize(new
{
    PortalUrl = Site + "/front/ticket.php", Theme = "light", InterfaceZoomPercent = 100, Interface = new { OnboardingCompleted = true },
    Automation = new { CollectOnStartup = false, ScheduledExtraction = false, ResumeAfterReconnect = false }, History = new { RestoreLastOnStartup = false }
}), new UTF8Encoding(false));
Say(shipped.Tickets.Length + later.Tickets.Length + " tickets inventés, plus un encore ouvert");
// A test never writes in the folder « models » of a pack, and the application does not read it either: this profile holds the model that the pack ships.
var models = Directory.CreateDirectory(Path.Combine(state, "Relais", "models")).FullName;
foreach (var file in new DirectoryInfo(Path.Combine(pack, "models")).EnumerateFiles("*.gguf")) file.CopyTo(Path.Combine(models, file.Name));
File.Copy(Path.Combine(pack, "models", "selected-model.txt"), Path.Combine(state, "Relais", "selected-model.txt"));
Say("modèle du pack : " + RelaisModelCatalog.SelectedId(Path.Combine(pack, "wad", "relais")) + (RelaisModelCatalog.WeightsPath(Path.Combine(pack, "wad", "relais"), RelaisModelCatalog.Language(RelaisModelCatalog.SelectedId(Path.Combine(pack, "wad", "relais")))) is null ? ", absent" : ", prêt"));

Process? process = null;
IPlaywright? playwright = null;
IBrowser? browser = null;
IPage? page = null;
try
{
    var port = FreePort();
    var start = new ProcessStartInfo(Path.Combine(pack, "GLPI-Pilot.exe")) { WorkingDirectory = pack, UseShellExecute = false };
    start.ArgumentList.Add("--test-port"); start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
    start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(state, "bundle");
    process = Process.Start(start) ?? throw new IOException("L’application du pack n’a pas démarré.");
    playwright = await Playwright.CreateAsync();
    browser = await ConnectAsync(playwright, port);
    page = await ReadyAsync(browser);
    Say("application prête");
    if (!await page.Locator(".sidebar").IsVisibleAsync()) await page.GetByRole(AriaRole.Button, new() { Name = "Navigation", Exact = true }).ClickAsync();
    await page.Locator(".nav-item[data-page='assistant']").ClickAsync();
    await page.Locator(".as-page textarea[data-focus=input]").WaitForAsync();
    await ShotAsync("accueil");

    if (args.Contains("--commune")) { await VectorsAsync(); await CommonAsync(); throw new OperationCanceledException("commune"); }

    // As a person does on the first day: the question is typed at once, while the engines still start and no ticket has its vector.
    var first = await AskAsync("premiere", "outlook-recherche-3");
    Check(Answered(first), "La première question reçoit une réponse, posée dès l’ouverture.");
    Check(Cites(first, "outlook-recherche-3"), "Elle montre un remède qui a réglé ce problème.");
    await page.Locator(".as-work-line").ClickAsync();
    Say("travail montré : " + Flat(await page.Locator("#as-work").InnerTextAsync()));
    await ShotAsync("premiere-travail");
    await page.Locator(".as-page [data-focus=message]").ClickAsync();
    var message = await page.Locator("dialog[open] .as-sheet textarea").InputValueAsync();
    Say("message au demandeur : " + Flat(message));
    Check(message.Trim().Length > 20 && !Regex.IsMatch(message, @"#\d{4,}"), "Le message au demandeur est prêt à relire, sans numéro de ticket.");
    await ShotAsync("premiere-message");
    await page.Keyboard.PressAsync("Escape");
    var before = Gestures(first).Count;
    await page.Locator(".as-page [data-focus^='failed:']").First.ClickAsync();
    if (before > 1) Check(await page.Locator(".as-gesture.is-over").CountAsync() == 1 && await page.Locator(".as-gesture.is-open").CountAsync() == 1, "« Sans effet » passe au geste suivant, sans nouvelle recherche.");
    else
    {
        var next = await EndAsync("premiere-suite", Stopwatch.StartNew());
        Check(Answered(next) || Text(next, "message").Length > 0, "« Sans effet » sur le seul geste relance la recherche.");
    }
    await ShotAsync("premiere-sans-effet");

    await VectorsAsync();
    var second = await AskAsync("sens", "vpn-mfa-2", fresh: true);
    Check(Answered(second) && Cites(second, "vpn-mfa-2"), "Un problème dit avec d’autres mots retrouve son remède, une fois les tickets préparés.");
    var third = await AskAsync("ouverts", "imprimante-file-1", fresh: true);
    Check(Answered(third) && Cites(third, "imprimante-file-1"), "La file d’impression bloquée retrouve son remède.");
    Check(third.GetProperty("view") is { ValueKind: JsonValueKind.Object } seen && seen.TryGetProperty("ongoing", out var ongoing) && ongoing.GetArrayLength() == 1, "Le ticket encore ouvert du même problème est montré à part.");
    if (memory)
    {
        // The last remedy is noted as the one that worked. Asked again in another conversation, the same question shows it first.
        var noted = Gestures(third)[^1].Tickets;
        if (await page.Locator(".as-page [data-focus^='gesture:']").CountAsync() > 0) await page.Locator(".as-page [data-focus^='gesture:']").Last.ClickAsync();
        await page.Locator(".as-gesture.is-open [data-focus^='worked:']").ClickAsync();
        await Task.Delay(5000);
        await ShotAsync("ouverts-regle");
        var back = await AskAsync("souvenir", "imprimante-file-1", fresh: true);
        Check(Answered(back) && Gestures(back) is [var leading, ..] && leading.Tickets.Intersect(noted).Any() && Text(back, "message").Contains("« A réglé » déjà noté ici", StringComparison.Ordinal),
            "Le geste noté « A réglé » revient en premier pour la même question, dans une autre conversation : " + string.Join(", ", noted));
    }
    var fourth = await AskAsync("inconnu", "hors-4", fresh: true);
    Check(Answered(fourth) && Gestures(fourth).All(gesture => gesture.Tickets.Count == 0), "Un problème que personne n’a réglé ne reçoit le remède d’aucun ticket.");

    await page.Locator(".as-page [data-focus='mode:user']").ClickAsync();
    await AskAsync("demandeur", "wifi-lent-3");
    var shown = await page.Locator(".as-page .as-thread").InnerTextAsync();
    Say("vu par un demandeur : " + Flat(shown));
    Check(!Regex.IsMatch(shown, @"#?\b[123]0\d{3}\b"), "Un demandeur ne voit le numéro d’aucun ticket.");
    await page.Locator(".as-page [data-focus=leave]").ClickAsync();

    var full = Ours();
    await page.Locator(".as-page [data-focus=menu]").ClickAsync();
    await page.GetByRole(AriaRole.Menuitem, new() { Name = "Libérer la mémoire du poste", Exact = true }).ClickAsync();
    await page.Locator("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Libérer la mémoire du poste", Exact = true }).ClickAsync();
    await page.GetByText("Mémoire libérée.").First.WaitForAsync(new() { Timeout = 60_000 });
    await Task.Delay(2000);
    var freed = Ours();
    Say($"mémoire du pack : {Total(full)} Mio dans {full.Count} programmes, puis {Total(freed)} Mio dans {freed.Count}");
    Say("  avant : " + Listed(full)); Say("  après : " + Listed(freed));
    Check(Total(freed) < Total(full) - 1024, "« Libérer la mémoire du poste » rend plus d’un gigaoctet.");
    var again = await AskAsync("apres-liberation", "teams-micro-3");
    Check(Answered(again) && Cites(again, "teams-micro-3"), "La question suivante rouvre les moteurs toute seule.");

    if (memory)
    {
        Check(recalled.Count > 0 && recalled.All(item => item.State == "used"), "Chaque question du technicien lit la mémoire : " + string.Join(", ", recalled.Select(item => item.Name + " " + item.State)));
        Check(!lost, "Aucune réponse n’annonce des échanges qu’elle n’a pas pu relire.");
        await page.Locator(".as-page [data-focus=menu]").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Questions précédentes", Exact = true }).ClickAsync();
        await Task.Delay(4000);
        var history = Flat(await page.Locator("dialog[open] .as-history").InnerTextAsync());
        Say("questions précédentes : " + history);
        await ShotAsync("questions-precedentes");
        Check(history.Contains("Comment vider la file", StringComparison.OrdinalIgnoreCase), "Les questions précédentes se retrouvent dans le menu.");
        await page.Keyboard.PressAsync("Escape");
        former.Refresh();
        if (replaced) Check(!former.Exists, "L’ancien moteur de mémoire a quitté le dossier après la première réponse.");
    }
    if (args.Contains("--epreuve")) await TrialAsync();
}
catch (OperationCanceledException error) when (error.Message == "commune") { }
catch (Exception error)
{
    Check(false, "Essai interrompu : " + error.GetType().Name + " : " + error.Message);
    if (page is not null) try { await ShotAsync("panne"); Say("écran : " + Flat(await page.Locator("body").InnerTextAsync(new() { Timeout = 5000 }))); }
        catch (Exception after) when (after is PlaywrightException or TimeoutException) { }
}
finally
{
    if (process is not null)
    {
        process.Refresh();
        if (!process.HasExited)
        {
            process.CloseMainWindow();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(limit.Token); Check(process.ExitCode == 0, "La fenêtre se ferme normalement."); }
            catch (OperationCanceledException) { Check(false, "La fenêtre ne s’est pas fermée en une minute."); process.Kill(entireProcessTree: true); }
        }
        else Check(false, "L’application s’est arrêtée seule, code " + process.ExitCode + ".");
        for (var waiting = Stopwatch.StartNew(); Ours().Count > 0 && waiting.Elapsed < TimeSpan.FromSeconds(20);) await Task.Delay(500);
        var left = Ours();
        Check(left.Count == 0, "Aucun programme du pack ne reste après la fermeture" + (left.Count == 0 ? "." : " : " + Listed(left)));
    }
    if (browser is not null) try { await browser.DisposeAsync(); } catch (PlaywrightException) { }
    playwright?.Dispose();
    File.WriteAllText(Path.Combine(output, "questions.json"), JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    // Every text of this profile is invented: its journals can leave with the results.
    foreach (var file in new DirectoryInfo(state).EnumerateFiles("*", SearchOption.AllDirectories))
    {
        var place = Path.GetRelativePath(state, file.FullName);
        if (file.Length > 5 << 20 || file.Extension.ToLowerInvariant() is not (".log" or ".jsonl" or ".json") || place.StartsWith("bundle", StringComparison.OrdinalIgnoreCase) || place.StartsWith("WebView", StringComparison.OrdinalIgnoreCase)) continue;
        var target = Path.Combine(output, "journaux", place);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try { file.CopyTo(target, overwrite: true); } catch (IOException) { }
    }
    try { Directory.Delete(state, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
}
Say($"{passed}/{asked} contrôles du pack ouvert réussis.");
return passed == asked ? 0 : 1;

async Task OpenTicketAsync(string id, string title, string told, DateTime? opened = null)
{
    var at = opened is { } day ? new DateTimeOffset(day) : new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.Zero);
    var read = opened is null ? at.AddDays(1) : at.AddMinutes(5);
    var seed = new TicketLibrarySeed
    {
        Ticket = new(id, Site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = 2, Status = "En cours (attribué)", Category = "Imprimantes",
        LastModifiedRaw = at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), LastModifiedAt = at, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = read
    };
    await store.SaveDetailAsync(seed, new TicketDetailResult
    {
        Ticket = seed.Ticket, Title = title, ReadAt = read, Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
        Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
        { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [["Description initiale", opened?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "", "Demandeur synthétique", told, "", ""]], Complete = true } }]
    }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
}

async Task<JsonElement> AskAsync(string name, string id, bool fresh = false)
{
    var question = shipped.Questions.Single(item => item.Id == id).Texte;
    if (fresh) await page!.Locator(".as-page [data-focus=fresh]").ClickAsync();
    Say("QUESTION « " + question + " »");
    var box = page!.Locator(".as-page textarea[data-focus=input]");
    await box.FillAsync(question);
    var asking = Stopwatch.StartNew();
    await box.PressAsync("Enter");
    return await EndAsync(name, asking);
}

async Task CommonAsync()
{
    static JsonElement? Shared(JsonElement talk) =>
        talk.GetProperty("view") is { ValueKind: JsonValueKind.Object } view && view.TryGetProperty("shared", out var found) && found.ValueKind == JsonValueKind.Object ? found : null;
    async Task<JsonElement> SayAsync(string name, string question, bool fresh = true)
    {
        if (fresh) await page!.Locator(".as-page [data-focus=fresh]").ClickAsync();
        Say("QUESTION « " + question + " »");
        var box = page!.Locator(".as-page textarea[data-focus=input]");
        await box.FillAsync(question);
        var asking = Stopwatch.StartNew();
        await box.PressAsync("Enter");
        return await EndAsync(name, asking);
    }
    var installation = ObjectIdentity.Installation(Site + "/front/ticket.php");
    var (highest, open) = await store.RelaisLatestOpenAsync(installation, RelaisVectors.Model, 1500, CancellationToken.None);
    var (known, same) = open.Count == 0 ? (0, 0) : await store.RelaisUsualAsync(installation, RelaisVectors.Model, coming, 2000, open.MinBy(item => item.Number)!.Vector, .70, CancellationToken.None);
    Say($"   tickets ouverts comparables : {open.Count} sur 8, dernier numéro {highest} ; avant eux, {known} tickets connus dont {same} proches du premier");
    var outage = await SayAsync("commune", "Un utilisateur m’appelle : Outlook ne se connecte plus au serveur depuis ce matin.", fresh: false);
    Say("   panne commune : " + (Shared(outage) is { } found ? Flat(found.GetRawText()) : "aucune"));
    Check(Answered(outage), "La question reçoit une réponse.");
    Check(Shared(outage) is { } counted && counted.GetProperty("count").GetInt32() is >= 3 and <= 5, "Les tickets de ce matin qui disent la même panne sont signalés.");
    var shown = await page!.Locator(".as-page .is-shared").CountAsync() > 0 ? Flat(await page.Locator(".as-page .is-shared").InnerTextAsync()) : "";
    Say("   affiché : " + shown);
    Check(shown.Contains("ressemblent à ce problème", StringComparison.Ordinal) && shown.Contains("Peut-être une panne commune", StringComparison.Ordinal), "La page le dit, sans l’affirmer.");
    Check(shown.Length > 0 && !new[] { "Toner vide", "Nouvel arrivant", "Écran noir" }.Any(title => shown.Contains(title, StringComparison.Ordinal)), "Les autres tickets du jour n’y sont pas mêlés.");
    var toner = await SayAsync("toner", "Le copieur du deuxième étage n’a plus de toner noir.");
    Check(Shared(toner) is null, "Un toner vide n’est pas annoncé comme une panne commune.");
    await page.Locator(".as-page [data-focus='mode:user']").ClickAsync();
    await SayAsync("commune-demandeur", "Outlook ne se connecte plus au serveur depuis ce matin.", fresh: false);
    var seen = Flat(await page.Locator(".as-page .as-thread").InnerTextAsync());
    Say("vu par un demandeur : " + seen);
    Check(!seen.Contains("ressemblent à ce problème", StringComparison.Ordinal) && !Enumerable.Range(0, 8).Any(index => seen.Contains((coming + index).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)), "Un demandeur ne voit rien des autres tickets.");
}

// What the page holds is read as the page itself reads it. A person has no limit; this program stops a question after fifteen minutes.
async Task<JsonElement> EndAsync(string name, Stopwatch asking)
{
    double? leads = null;
    var last = "";
    while (true)
    {
        await Task.Delay(400);
        var talk = await page!.EvaluateAsync<JsonElement>("""
            async () => {
              const { talk } = await import('/js/pages/assistant/question.js');
              return JSON.parse(JSON.stringify({ state: talk.state, title: talk.title, view: talk.view || null, message: talk.message || '', notice: talk.notice || '', error: talk.error || '', facts: talk.facts,
                thought: (talk.thought || '').length, took: talk.took, components: talk.components || null }));
            }
            """);
        var gestures = Gestures(talk);
        if (leads is null && gestures.Count > 0) { leads = asking.Elapsed.TotalSeconds; await ShotAsync(name + "-pistes"); }
        var fact = talk.GetProperty("facts").EnumerateArray().Select(item => Text(item, "label")).LastOrDefault() ?? "";
        if (fact.Length > 0 && fact != last) { last = fact; Say("   " + fact); }
        if (Text(talk, "state") == "working")
        {
            if (asking.Elapsed > TimeSpan.FromMinutes(15)) throw new TimeoutException("Toujours pas de réponse après quinze minutes.");
            continue;
        }
        await ShotAsync(name);
        Say(string.Create(CultureInfo.InvariantCulture, $"   {Text(talk, "state")} en {asking.Elapsed.TotalSeconds:0.0} s, premières pistes après {leads ?? asking.Elapsed.TotalSeconds:0.0} s"));
        foreach (var gesture in gestures) Say("   geste : " + Flat(string.Join(" / ", gesture.Steps)) + " [" + string.Join(", ", gesture.Tickets) + "]");
        if (talk.GetProperty("view") is { ValueKind: JsonValueKind.Object } view)
            foreach (var part in new[] { "state", "question", "advice", "cautions", "ongoing", "others" })
                if (view.TryGetProperty(part, out var value) && value.GetRawText() is not ("[]" or "null" or "\"\"")) Say("   " + part + " : " + Flat(value.GetRawText()));
        foreach (var part in new[] { "message", "notice", "error" }) if (Text(talk, part) is { Length: > 0 } told) Say("   " + part + " : " + Flat(told));
        Say("   moteurs : " + Flat(talk.GetProperty("components").GetRawText()));
        if (name != "demandeur" && talk.GetProperty("components") is { ValueKind: JsonValueKind.Object } engines && engines.TryGetProperty("kbza", out var engine)) recalled.Add((name, Text(engine, "state")));
        lost |= Text(talk, "notice").Contains("relire nos échanges", StringComparison.Ordinal);
        records.Add(new { name, seconds = Math.Round(asking.Elapsed.TotalSeconds, 1), leads = leads is { } known ? Math.Round(known, 1) : (double?)null, talk });
        return talk;
    }
}

async Task VectorsAsync()
{
    var said = "";
    for (var waiting = Stopwatch.StartNew(); ; await Task.Delay(3000))
    {
        var vectors = (await page!.EvaluateAsync<JsonElement>("async () => await (await import('/js/bridge.js')).api.call('relais.agent.status', {})")).GetProperty("vectors");
        var now = Text(vectors, "state") + " " + vectors.GetProperty("ready").GetInt32() + "/" + vectors.GetProperty("total").GetInt32();
        if (now != said) Say("tickets préparés : " + (said = now));
        if (Text(vectors, "state") == "ready" && vectors.GetProperty("total").GetInt32() > 0) { Check(true, "Tous les tickets résolus sont préparés pour la recherche par le sens."); return; }
        if (waiting.Elapsed <= TimeSpan.FromMinutes(20)) continue;
        Check(false, "La préparation des tickets n’est pas finie après vingt minutes : " + Text(vectors, "detail"));
        return;
    }
}

async Task TrialAsync()
{
    await page!.Locator(".as-page [data-focus=menu]").ClickAsync();
    await page.GetByRole(AriaRole.Menuitem, new() { Name = "Tester l’assistant", Exact = true }).ClickAsync();
    await page.Locator(".trial").GetByRole(AriaRole.Button, new() { Name = "Lancer l’épreuve", Exact = true }).ClickAsync();
    var said = "";
    var running = Stopwatch.StartNew();
    while (await page.Locator(".trial-json").CountAsync() == 0)
    {
        await Task.Delay(2000);
        var now = await page.Locator(".trial-count").CountAsync() > 0 ? Flat(await page.Locator(".trial-count").First.InnerTextAsync()) : "";
        if (now.Length > 0 && now != said) Say("épreuve : " + (said = now));
        if (running.Elapsed > TimeSpan.FromMinutes(50)) throw new TimeoutException("L’épreuve courte dure plus de cinquante minutes.");
    }
    var report = await page.Locator(".trial-json").InnerTextAsync();
    File.WriteAllText(Path.Combine(output, "epreuve.json"), report);
    foreach (var line in await page.Locator(".trial-lines li").AllInnerTextsAsync()) Say("   " + Flat(line));
    foreach (var line in await page.Locator(".trial-item > summary").AllInnerTextsAsync()) Say("   " + Flat(line));
    await ShotAsync("epreuve");
    Check(report.Length > 200, string.Create(CultureInfo.InvariantCulture, $"L’épreuve courte va au bout et rend son rapport, en {running.Elapsed.TotalMinutes:0.0} min."));
    Check(!shipped.Tickets.Any(ticket => report.Contains(ticket.Titre, StringComparison.OrdinalIgnoreCase)) && !Regex.IsMatch(report, @"\b[123]0\d{3}\b"), "Le rapport à transmettre ne contient ni titre ni numéro de ticket.");
    using var read = JsonDocument.Parse(report);
    int Of(string group, string name) => read.RootElement.GetProperty(group).GetProperty(name).GetInt32();
    Check(Of("contreEpreuves", "jouees") == 3 && Of("contreEpreuves", "echecs") == 0, "Aucun cas n’est affirmé pour les produits qui n’existent pas.");
    Check(Of("pannes", "glpi") > 0 && Of("pannes", "modele") + Of("pannes", "sens") + Of("pannes", "reclasseur") == 0, "Le rapport nomme GLPI, injoignable ici, et aucune pièce de l’Assistant.");
}

async Task<IBrowser> ConnectAsync(IPlaywright playwright, int port)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    for (var waiting = Stopwatch.StartNew(); ; await Task.Delay(300))
    {
        process!.Refresh();
        if (process.HasExited) throw new InvalidOperationException("L’application s’est fermée avant de s’ouvrir, code " + process.ExitCode + ".");
        try { using var response = await client.GetAsync($"http://127.0.0.1:{port}/json/version"); if (response.IsSuccessStatusCode) break; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { }
        if (waiting.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("La fenêtre ne s’est pas ouverte en trois minutes.");
    }
    return await playwright.Chromium.ConnectOverCDPAsync("http://127.0.0.1:" + port, new() { Timeout = 30_000 });
}

static async Task<IPage> ReadyAsync(IBrowser browser)
{
    for (var waiting = Stopwatch.StartNew(); ; await Task.Delay(200))
    {
        if (browser.Contexts.SelectMany(context => context.Pages).FirstOrDefault(item => item.Url.StartsWith("https://glpi-pilot.local/", StringComparison.Ordinal)) is { } found)
        {
            found.SetDefaultTimeout(30_000);
            await found.Locator("body[data-ready=true]").WaitForAsync(new() { Timeout = 90_000 });
            return found;
        }
        if (waiting.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("La page de l’application n’est pas apparue.");
    }
}

async Task ShotAsync(string name)
{
    try { await page!.ScreenshotAsync(new() { Path = Path.Combine(output, name + ".png") }); }
    catch (Exception error) when (error is PlaywrightException or TimeoutException) { Say("capture manquée : " + name); }
}

bool Cites(JsonElement talk, string id)
{
    var expected = shipped.Questions.Single(item => item.Id == id).Attendus.ToHashSet(StringComparer.Ordinal);
    expected.UnionWith(later.Sources.Where(pair => expected.Contains(pair.Value)).Select(pair => pair.Key).ToArray());
    // Where no ticket is close enough, the closest one is listed under the answer, already open: its remedy is read all the same.
    var shown = Gestures(talk).SelectMany(gesture => gesture.Tickets).ToList();
    if (shown.Count == 0 && talk.GetProperty("view") is { ValueKind: JsonValueKind.Object } view && view.TryGetProperty("others", out var others)) shown = others.EnumerateArray().Select(source => Text(source, "ticket")).ToList();
    return shown.Any(expected.Contains);
}

static List<(List<string> Steps, List<string> Tickets)> Gestures(JsonElement talk) =>
    talk.GetProperty("view") is { ValueKind: JsonValueKind.Object } view && view.TryGetProperty("gestures", out var gestures)
        ? gestures.EnumerateArray().Select(gesture => (gesture.GetProperty("steps").EnumerateArray().Select(step => step.GetString() ?? "").ToList(),
            gesture.GetProperty("sources").EnumerateArray().Select(source => Text(source, "ticket")).Where(ticket => ticket.Length > 0).ToList())).ToList()
        : [];
static bool Answered(JsonElement talk) => Text(talk, "state") == "answer" && Text(talk, "error").Length == 0
    && !(talk.GetProperty("view") is { ValueKind: JsonValueKind.Object } view && view.TryGetProperty("work", out var work) && Text(work, "model") is "failed" or "absent");
static string Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString()! : "";
static string Flat(string text) => Regex.Replace(text, @"\s+", " ").Trim() is { Length: > 1500 } much ? much[..1500] + "…" : Regex.Replace(text, @"\s+", " ").Trim();
static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }

// The programs started from this pack or from its private folder, and what each holds in memory.
List<(string Name, long Memory)> Ours()
{
    var found = new List<(string, long)>();
    foreach (var item in Process.GetProcesses())
        using (item)
            try
            {
                if (item.MainModule?.FileName is { } path && (path.StartsWith(pack + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || path.StartsWith(state + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    found.Add((Path.GetFileName(path), item.WorkingSet64));
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    return found;
}
static long Total(List<(string Name, long Memory)> programs) => programs.Sum(program => program.Memory) >> 20;
static string Listed(List<(string Name, long Memory)> programs) => string.Join(", ", programs.OrderByDescending(program => program.Memory).Select(program => program.Name + " " + (program.Memory >> 20) + " Mio"));
