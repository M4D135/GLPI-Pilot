using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

// The assistant in front of a real GLPI, installed for the occasion and filled with invented data. No engine: what is checked here is what it finds,
// what it shows and what it keeps silent, for a technician and for a requester. Arguments: address, folder of the captures, and « ampleur » in front
// of a GLPI that holds as many tickets as a large one: how long its lists take is then measured, and nothing else. « filtre-ferme » and « filtre-leve »
// are for a GLPI 11 or later whose administrator hides the tickets of the printer by a default filter: this account may not lift it, then may.
if (args.Length < 2) { Console.Error.WriteLine("Usage : <adresse> <dossier> [ampleur | filtre-ferme | filtre-leve]"); return 2; }
var (url, folder) = (args[0].TrimEnd('/'), Directory.CreateDirectory(args[1]).FullName);
var executable = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM");
var readable = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
var (passed, failed) = (0, 0);
void Check(string label, bool ok, string seen = "")
{
    if (ok) { passed++; Console.WriteLine("PASS " + label); return; }
    failed++;
    Console.WriteLine("FAIL " + label + (seen.Length == 0 ? "" : "\n     " + seen.ReplaceLineEndings(" ")[..Math.Min(seen.Length, 1600)]));
}

await using var helpdesk = await InventedHelpdesk.WriteAsync(url);
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = string.IsNullOrWhiteSpace(executable) ? null : executable, Headless = true, Args = ["--no-sandbox", "--disable-dev-shm-usage"] });

Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
// One journey that breaks says so, and the other one is still told.
foreach (var (who, journey) in args.Contains("ampleur") ? new (string, Func<Task>)[] { ("ampleur", VolumeAsync) }
    : args.Contains("filtre-ferme") ? [("filtre fermé", () => FilteredAsync(false))] : args.Contains("filtre-leve") ? [("filtre levé", () => FilteredAsync(true))]
    : [("technicien", TechnicianAsync), ("demandeur", RequesterAsync)])
    try { await journey(); }
    catch (Exception error) { Check(who + " : le parcours va jusqu’au bout", false, error.ToString()); }
Console.WriteLine($"{passed} contrôles réussis, {failed} en échec.");
return failed == 0 ? 0 : 1;

async Task TechnicianAsync()
{
    await using var session = await SignInAsync("tech", "tech");
    await using var pilot = new Pilot(session, url);
    await pilot.CallAsync("profile.select", new { audience = "tech" });
    var article = url + "/front/knowbaseitem.form.php?id=";
    // Somebody was looking for something else in the knowledge base, in another tab of the same session.
    await SearchedAsync(session, "clavier");

    await ReadableAsync(pilot, session);
    // The person had their own list: its filter, its order and its size.
    await session.Pages[0].GotoAsync(url + "/front/ticket.php?reset=reset&criteria[0][field]=12&criteria[0][searchtype]=equals&criteria[0][value]=all&sort=3&order=ASC&start=0&glpilist_limit=10");
    var own = await PersonListAsync(session);
    Check("technicien : la liste de la personne est rangée comme voulu", own == "3 ASC · 10 · all", own);
    var badge = await AskAsync(pilot, "ticket", "Le badge du gardien est refusé au portillon");
    Check("technicien : le remède est trouvé dans un ticket résolu de GLPI", badge.Message.Contains("Réencodage du badge", StringComparison.Ordinal) && badge.Everything.Contains("ticket.form.php?id=" + helpdesk.Badge, StringComparison.Ordinal), badge.Everything);
    Check("technicien : un suivi privé n’est jamais montré", !badge.Everything.Contains(InventedHelpdesk.Private, StringComparison.Ordinal));

    var battery = await AskAsync(pilot, "article", "Comment remplacer la pile d’un badge ?");
    Check("technicien : la procédure interne est lue dans la base de connaissances", battery.Message.Contains("tournevis T5", StringComparison.Ordinal) && battery.Everything.Contains(article + helpdesk.Battery, StringComparison.Ordinal), battery.Everything);
    Check("technicien : les étapes de la procédure restent dans l’ordre", battery.Everything.IndexOf("tournevis T5", StringComparison.Ordinal) is >= 0 and var first && battery.Everything.IndexOf("le + vers vous", first, StringComparison.Ordinal) > first, battery.Message);
    Check("technicien : un brouillon et un article réservé à d’autres restent invisibles", !battery.Everything.Contains(InventedHelpdesk.Draft, StringComparison.Ordinal) && !battery.Everything.Contains(InventedHelpdesk.Reserved, StringComparison.Ordinal), battery.Everything);
    await pilot.KnowledgeLeft;
    var remembered = await SearchedAsync(session, null) ?? "rien";
    Check("technicien : la recherche déjà tapée dans GLPI est remise en place", remembered == "clavier", remembered);
    Check("technicien : seuls les articles utiles sont ouverts", await helpdesk.ViewsAsync(helpdesk.Battery) > 0 && await helpdesk.ViewsAsync(helpdesk.Room) == 0, $"{await helpdesk.ViewsAsync(helpdesk.Battery)} / {await helpdesk.ViewsAsync(helpdesk.Room)}");

    var printer = await AskAsync(pilot, "refus", "L’étiqueteuse du quai n’imprime plus");
    Check("technicien : la solution qui a tenu est proposée, pas celle que le demandeur a refusée", printer.Message.Contains("rouleau encreur", StringComparison.Ordinal) && !printer.Message.Contains("Redémarrage", StringComparison.Ordinal), printer.Everything);

    var untitled = await AskAsync(pilot, "description", "Le terminal de paiement de la caisse est hors ligne");
    Check("technicien : un ticket est retrouvé par sa description, quand son titre ne dit rien", untitled.Message.Contains("carte SIM", StringComparison.Ordinal)
        && untitled.Everything.Contains("ticket.form.php?id=" + helpdesk.Untitled, StringComparison.Ordinal), untitled.Everything);

    var named = await AskAsync(pilot, "ticket-nomme", $"Comment résoudre le ticket {helpdesk.Pending} ?");
    Check("technicien : un ticket nommé est lu, et son problème est retrouvé parmi les cas résolus", named.Message.Contains("rouleau encreur", StringComparison.Ordinal) && !named.Message.Contains("Redémarrage", StringComparison.Ordinal)
        && named.Everything.Contains("\"about\"", StringComparison.Ordinal) && !named.Everything.Contains(InventedHelpdesk.Private, StringComparison.Ordinal), named.Everything);

    var shown = await AskAsync(pilot, "vu-comme-demandeur", "Badge oublié, comment entrer au portillon ?", "requester");
    Check("vu comme un demandeur : l’aide publiée répond", shown.Message.Contains("badge visiteur", StringComparison.Ordinal), shown.Everything);
    var hidden = await AskAsync(pilot, "vu-comme-demandeur-interne", "Comment remplacer la pile d’un badge ?", "requester");
    Check("vu comme un demandeur : ni ticket, ni procédure interne", !(shown.Everything + hidden.Everything).Contains("Réencodage", StringComparison.Ordinal) && !(shown.Everything + hidden.Everything).Contains("tournevis", StringComparison.Ordinal)
        && !(shown.Everything + hidden.Everything).Contains("ticket.form.php", StringComparison.Ordinal), shown.Everything + hidden.Everything);
    await pilot.KnowledgeLeft;
    Check("technicien : aucune page de travail ne reste ouverte", session.Pages.Count == 1, string.Join(" ", session.Pages.Select(page => page.Url)));
    await session.Pages[0].GotoAsync(url + "/front/ticket.php");
    var after = await PersonListAsync(session);
    Check("technicien : GLPI rend à la personne son filtre, son ordre et sa taille de liste", after == own, own + " puis " + after);
}

// An administrator of GLPI 11 or later adds this filter to every list: it hides the tickets that speak of the printer.
async Task FilteredAsync(bool may)
{
    await using var session = await SignInAsync("tech", "tech");
    await using var pilot = new Pilot(session, url);
    await pilot.CallAsync("profile.select", new { audience = "tech" });
    async Task<bool> NarrowedAsync() { await session.Pages[0].GotoAsync(url + "/front/ticket.php"); return await session.Pages[0].EvaluateAsync<bool>("()=>!!document.querySelector('input.default-filter:checked')"); }
    Check("filtre : GLPI le met à la liste de la personne", await NarrowedAsync());
    var printer = await AskAsync(pilot, may ? "filtre-leve" : "filtre-ferme", "L’étiqueteuse du quai n’imprime plus");
    var told = printer.Everything.Contains("par un filtre par défaut", StringComparison.Ordinal);
    Check(may ? "filtre : levé pour la recherche, la solution est trouvée" : "filtre : ce compte ne peut pas le lever, et la réponse le dit",
        may ? printer.Message.Contains("rouleau encreur", StringComparison.Ordinal) && !told : told && !printer.Message.Contains("rouleau encreur", StringComparison.Ordinal), printer.Everything);
    Check("filtre : la personne le retrouve dans sa liste", await NarrowedAsync());
}

// The order, the size and the first criterion of the list that GLPI shows, as each version writes them.
async Task<string> PersonListAsync(IBrowserContext session) => await session.Pages[0].EvaluateAsync<string>("""
    ()=>{
      const heads=[...document.querySelectorAll('form[data-search-itemtype="Ticket"] th[data-sort-order]')].filter(e=>/^(ASC|DESC)$/.test(e.dataset.sortOrder)).sort((a,b)=>a.dataset.sortNum-b.dataset.sortNum);
      const pager=[...document.querySelectorAll('table.tab_cadre_pager form[action]')].map(e=>new URL(e.getAttribute('action'),document.baseURI)).find(u=>u.searchParams.get('sort'));
      const order=heads.length?heads.map(e=>e.dataset.searchoptId+' '+e.dataset.sortOrder).join(','):pager?pager.searchParams.get('sort')+' '+pager.searchParams.get('order'):'?';
      const size=document.querySelector('form[data-search-itemtype="Ticket"]')?.dataset.limit??document.querySelector('select[name=glpilist_limit]')?.value??'?';
      return [order,size,document.querySelector('[name="criteria[0][value]"]')?.value??'?'].join(' · ');
    }
    """);

async Task VolumeAsync()
{
    await using var session = await SignInAsync("tech", "tech");
    await using var pilot = new Pilot(session, url);
    await pilot.CallAsync("profile.select", new { audience = "tech" });
    RelaisLiveQuery solved = new(StatusGroup: "closed", PreferRecent: true);
    // A person who collected tickets keeps lists of a thousand lines in their session: a search must not bring back as many.
    await session.Pages[0].GotoAsync(url + "/front/ticket.php?glpilist_limit=1000", new() { Timeout = 120000 });
    foreach (var (label, query) in new (string, RelaisLiveQuery)[]
    {
        ("titre, un mot courant", solved with { Text = "imprimante" }), ("titre, un mot rare", solved with { Text = "étiqueteuse" }),
        ("partout, un mot courant", solved with { Text = "imprimante", Anywhere = true }), ("partout, un mot rare", solved with { Text = "étiqueteuse", Anywhere = true }),
        ("partout, deux mots courants", solved with { Text = "imprimante", Anywhere = true, Also = "étage" }), ("partout, deux mots rares", solved with { Text = "étiqueteuse", Anywhere = true, Also = "quai" })
    })
    {
        var clock = Stopwatch.StartNew();
        var list = await pilot.ListedAsync(query);
        Console.WriteLine($"MESURE {label} : {clock.Elapsed.TotalSeconds:0.0} s · {RelaisVectors.Cut(list, 90)}");
        Check("ampleur : " + label, !list.StartsWith("illisible", StringComparison.Ordinal), list);
    }
    var printer = await AskAsync(pilot, "ampleur", "L’étiqueteuse du quai n’imprime plus");
    Check("ampleur : la bonne solution est trouvée parmi tous ces tickets", printer.Message.Contains("rouleau encreur", StringComparison.Ordinal), printer.Everything);
    await session.Pages[0].GotoAsync(url + "/front/ticket.php", new() { Timeout = 120000 });
    var own = await PersonListAsync(session);
    Check("ampleur : la taille de liste de la personne lui est rendue", own.Contains(" · 1000 · ", StringComparison.Ordinal), own);
}

async Task RequesterAsync()
{
    await using var session = await SignInAsync("post-only", "postonly");
    await using var pilot = new Pilot(session, url);
    await pilot.CallAsync("profile.select", new { audience = "user" });
    try { await pilot.CallAsync("relais.agent.connect", new { }); }
    catch (Exception error) { Check("demandeur : sa session GLPI est reconnue", false, error.GetType().Name + " · " + error.Message + " · " + string.Join(" ", session.Pages.Select(page => page.Url))); return; }
    Check("demandeur : sa session GLPI est reconnue", true);
    var forgotten = await AskAsync(pilot, "demandeur", "Badge oublié, comment entrer au portillon ?");
    Check("demandeur : l’aide publiée répond", forgotten.Message.Contains("badge visiteur", StringComparison.Ordinal), forgotten.Everything);
    var badge = await AskAsync(pilot, "demandeur-ticket", "Le badge du gardien est refusé au portillon");
    Check("demandeur : rien des tickets d’autrui, ni des procédures internes", !(forgotten.Everything + badge.Everything).Contains("Réencodage", StringComparison.Ordinal) && !(forgotten.Everything + badge.Everything).Contains("ticket.form.php", StringComparison.Ordinal)
        && !(forgotten.Everything + badge.Everything).Contains("tournevis", StringComparison.Ordinal) && !(forgotten.Everything + badge.Everything).Contains(InventedHelpdesk.Private, StringComparison.Ordinal), forgotten.Everything + badge.Everything);
}

// What the readers see of the pages of this version, told apart from what the assistant makes of it.
async Task ReadableAsync(Pilot pilot, IBrowserContext session)
{
    foreach (var (name, address) in new[]
    {
        ("page-liste", "/front/ticket.php"), ("page-fiche", "/front/ticket.form.php?id=" + helpdesk.Printer),
        ("page-recherche", "/front/ticket.php?reset=reset&is_deleted=0&as_map=0&browse=0&start=0&sort=19&order=DESC&criteria[0][field]=1&criteria[0][searchtype]=contains&criteria[0][value]=badge&criteria[1][field]=12&criteria[1][searchtype]=equals&criteria[1][value]=old&criteria[1][link]=AND")
    })
    {
        var page = await session.NewPageAsync();
        try
        {
            await page.GotoAsync(url + address);
            try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 15000 }); } catch (TimeoutException) { }
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".html"), await page.ContentAsync());
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
        }
        finally { await page.CloseAsync(); }
    }
    Check("lecture : la liste des tickets de cette version", await pilot.ListedAsync(new(Text: "badge", StatusGroup: "closed", PreferRecent: true)) is var list && list.StartsWith("1 ", StringComparison.Ordinal), list);
    Check("lecture : une fiche de cette version", await pilot.OpenedAsync(helpdesk.Printer) is var sheet && sheet.Contains("rouleau encreur", StringComparison.Ordinal), sheet);
}

async Task<(string Message, string Everything)> AskAsync(Pilot pilot, string name, string question, string mode = "")
{
    pilot.Events.Clear();
    var clock = Stopwatch.StartNew();
    JsonElement answer;
    try { answer = await pilot.CallAsync("assistant.ask", new { question, mode, requestId = name, memory = false, history = false, useModel = false }); }
    catch (Exception error) { answer = JsonSerializer.SerializeToElement(new { message = "", refused = error.GetType().Name + " · " + error.Message }); }
    // What the person could see, the steps shown while it works included.
    var everything = JsonSerializer.Serialize(new { answer, events = pilot.Events.ToArray() }, readable);
    await File.WriteAllTextAsync(Path.Combine(folder, name + ".json"), everything);
    var message = answer.TryGetProperty("message", out var written) ? written.GetString() ?? "" : "";
    Console.WriteLine($"     {name} · {clock.Elapsed.TotalSeconds:0.0} s · {message.ReplaceLineEndings(" ⏎ ")}");
    return (message, everything);
}

async Task<IBrowserContext> SignInAsync(string login, string password)
{
    var context = await browser.NewContextAsync(new() { Locale = "fr-FR", ViewportSize = new() { Width = 1440, Height = 1000 } });
    var page = await context.NewPageAsync();
    await page.GotoAsync(url + "/index.php");
    await page.FillAsync("#login_name", login);
    await page.FillAsync("#login_password", password);
    await page.ClickAsync("[name=submit]");
    try { await page.WaitForSelectorAsync("a[href*='logout.php']", new() { State = WaitForSelectorState.Attached, Timeout = 60000 }); }
    finally { await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "session-" + login + ".png") }); await File.WriteAllTextAsync(Path.Combine(folder, "session-" + login + ".html"), await page.ContentAsync()); }
    await page.GotoAsync(url + "/front/ticket.php");
    return context;
}

// What GLPI remembers of the last search of this session in the knowledge base, after a new one when there is one.
async Task<string?> SearchedAsync(IBrowserContext session, string? search) => await session.Pages[0].EvaluateAsync<string?>("""
    async search=>{
      const url=new URL('/ajax/common.tabs.php',location.origin);
      const asked={_target:'/front/knowbaseitem.php',_itemtype:'Knowbase',_glpi_tab:'Knowbase$1',...(search===null?{}:{contains:search})};
      for(const [key,value] of Object.entries(asked))url.searchParams.set(key,value);
      const page=new DOMParser().parseFromString(await (await fetch(url)).text(),'text/html');
      return page.querySelector('input[name=contains]')?.getAttribute('value')??null;
    }
    """, search);

/// <summary>The application, on the session of one person.</summary>
internal sealed class Pilot : IAsyncDisposable
{
    internal ConcurrentQueue<object> Events { get; } = new();
    internal Task KnowledgeLeft => _service.KnowledgeLeft;
    private readonly PilotApplication _app;
    private readonly BrowserService _service;
    private readonly AppSettings _settings;
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-AssistantGlpi-" + Guid.NewGuid().ToString("N"))).FullName;
    internal Pilot(IBrowserContext session, string url)
    {
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", _root);
        var portal = url + "/front/ticket.php";
        _service = new();
        _service.AttachForTesting(session, portal);
        _settings = new() { PortalUrl = portal, ListTimeoutSeconds = 30, DetailTimeoutSeconds = 30 };
        _app = new(new Silent(), (name, data) => Events.Enqueue(new { name, data = JsonSerializer.SerializeToElement(data, PilotApplication.Json) }), _settings.Copy(), _service);
    }
    internal async Task<string> ListedAsync(RelaisLiveQuery query)
    {
        try { return await _service.SearchRelaisCandidatesAsync(_settings.Copy(), query, CancellationToken.None) is var page ? page.Total + " · " + string.Join(", ", page.Rows.Select(row => row.Id + " " + row.Title + " (" + row.Status + ")")) : ""; }
        catch (Exception error) { return "illisible : " + error; }
    }
    internal async Task<string> OpenedAsync(int ticket)
    {
        try { return await _service.ReadRelaisLiveTicketAsync(_settings.Copy(), ticket.ToString(System.Globalization.CultureInfo.InvariantCulture), "", CancellationToken.None) is var detail ? string.Join(" / ", detail.Document?.Sections.SelectMany(section => section.Data.Rows).Select(row => string.Join(" | ", row)) ?? []) : ""; }
        catch (Exception error) { return "illisible : " + error; }
    }
    internal async Task<JsonElement> CallAsync(string operation, object input) =>
        JsonSerializer.SerializeToElement(await _app.ExecuteAsync(operation, JsonSerializer.SerializeToElement(input, PilotApplication.Json)), PilotApplication.Json);
    public async ValueTask DisposeAsync() { await _app.DisposeAsync(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    private sealed class Silent : IPilotHost
    {
        public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
        public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task SetClipboardAsync(string text) => Task.CompletedTask;
        public Task OpenExternalAsync(string url) => throw new InvalidOperationException("Rien ne s’ouvre hors de l’application pendant l’essai.");
        public Task CloseAsync() => Task.CompletedTask;
        public Task<byte[]> CapturePngAsync() => throw new NotSupportedException();
        public Task PrintPdfAsync(string path) => throw new NotSupportedException();
        public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
    }
}
