// Test oracle only. Read the original functions directly, without opening GLPI or a local profile.
using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Stable, fictitious inputs for the native conversation reader. The original
// C# implementations determine the expected coordinates, text and dates.
if (args is ["--conversations", var target])
{
    var part = new TicketDetailSection { Name = "Traitement", Kind = "timeline" };
    part.Data.Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"];
    part.Data.Rows = [
        ["Suivi", "22/03/2027 08:04", "Équipe", "Écran bleu au démarrage", "", "Publique"],
        ["Suivi", "2027-03-23 23:59:59", "Équipe", "Écran bleu au retour de veille", "", "Publique"],
        ["Suivi", "24/03/2027", "Camille", "Réseau vérifié", "", "Publique"],
        ["Tâche", "23/03/2027", "Alex", "Vérifier le câble", "", "Publique"],
        ["Suivi", "inconnue", "Camille", "Deuxième câble", "", "Publique"],
        ["Solution", "2027-03-26", "Alex", "Pilote mis à jour", "", "Publique"]
    ];
    var detail = new TicketDetailResult { Sections = [part] };
    string[] terms = ["ecran bleu", "réseau", "CABLE", "équipe", "Traitement", "introuvable"];
    TicketTimelineFilter[] ranges = [
        new(), new("Suivi"), new("Suivi", "equipe"),
        new("Suivi", "", new(2027, 3, 22), new(2027, 3, 23)),
        new("", "", null, new(2027, 3, 23)), new("", "", new(2027, 3, 24)),
        new("Tâche", "", new(2027, 3, 23), new(2027, 3, 23)),
        new("Suivi", "", new(2027, 3, 30))
    ];
    var conversationCases = new {
        part.Data.Headers, part.Data.Rows, part.Name, part.Kind,
        searches = terms.Select(term => new { term, hits = TicketReadingService.Search(detail, term) }),
        filters = ranges.Select(filter => new { filter.Type, filter.Author,
            from = filter.From?.ToString("yyyy-MM-dd"), to = filter.To?.ToString("yyyy-MM-dd"),
            selected = TicketReadingService.Filter(part.Data.Rows, filter) })
    };
    using var outputFile = File.Open(target, FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(outputFile, conversationCases, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    return;
}

if (args is ["--weights", var destination])
{
    using var catalogue = File.Open(destination, FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(catalogue, RelaisModelCatalog.WeightCatalogue(), new JsonSerializerOptions { WriteIndented = true });
    return;
}
if (args is not [var file]) throw new ArgumentException("Indiquez un nouveau fichier de référence.");
var sheets = RelaisSheets.All;
var questions = RelaisQualityChecks.Shipped().Questions.Select(q => q.Texte).Concat(sheets.Select(s => s.Title));
var first = new DateOnly(2000, 1, 1);
var count = new DateOnly(2101, 1, 1).DayNumber - first.DayNumber;
var tickets = TicketAskedTable.Lines.Split('\n').Select(line => line.Trim())
    .Where(line => line.Length != 0 && !line.StartsWith('#'))
    .Select(line => line.Split(" | ", 3))
    .Select(parts => new { held = parts[1] == "-" ? "" : parts[1], text = parts[2].Replace('⏎', '\n').Replace('⸱', '\u202f') });
string[] ids = ["42", "#000125", "Ticket n° 4 800", "78\u202f321", "000", "no. 087", "12 34", "06 39 98 00 42", "123456789012345678", "1234567890123456789"];
const long gib = 1L << 30;
// Exercise the actual catalogue on both sides of each RAM and free-memory threshold.
var machines = new HashSet<(long Total, long Available, string? Loaded)>
{
    (0, 0, null), (4*gib, 3*gib, null), (8*gib, 6*gib, null), (16*gib, 6*gib, null),
    (16*gib, 12*gib, null), (32*gib, 20*gib, null), (32*gib, 4*gib, null),
    (15*gib - 1, 10*gib, null), (15*gib, 10*gib, null),
    (30*gib - 1, 20*gib, null), (30*gib, 20*gib, null),
    (16*gib, 15*gib, RelaisModelCatalog.MediumId), (16*gib, 3*gib, RelaisModelCatalog.BalancedId)
};
foreach (var id in GenerationReference.AllIds)
{
    long need = RelaisModelCatalog.MemoryNeed(id);
    machines.Add((32*gib, 2*gib, id));
    foreach (var difference in new long[] { -1, 0, 1 })
    {
        machines.Add((32*gib, need + gib + difference, null));
        foreach (var percent in new[] { 40, 70 })
        {
            long total = (need * 100 + percent - 1) / percent + difference;
            machines.Add((total, total, null));
        }
    }
}
var emptyRoot = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetRandomFileName());
// Exercise the requester path with the shipped sheets only. No account, model or live articles.
var store = new TicketLibraryStore(Path.Combine(emptyRoot, "unused.db"));
var tools = new AssistantTools { Sheets = sheets };
var searches = new List<object>();
foreach (var text in questions)
{
    var question = new LibraryQuestion("test", text, Access.Requester);
    async Task<string[]> Offered(LibraryQuestion request)
    {
        var result = await LibraryInquiry.SearchAsync(store, request, tools, CancellationToken.None);
        return result.Guides.Select(guide => guide.Key).ToArray();
    }
    var initial = await Offered(question);
    var next = initial.Length == 0 ? null : await Offered(question with { Offered = initial });
    searches.Add(new
    {
        text, words = TicketLibraryResolutionService.RelaisContentWords(text),
        ranking = RelaisSheets.ByWords(sheets, text).Select(s => s.Key),
        initial, next
    });
}
if (Directory.Exists(emptyRoot)) throw new InvalidOperationException("La recherche publique a ouvert un stockage local.");
// Only the approved command is captured. No action runs and Windows is never invoked.
string[] tasks = ["diagnostic", "sound", "display", "printers", "network", "bluetooth", "storage", "updates", "shell", "Sound", ""];
var taskArgs = tasks.Select(task => JsonSerializer.SerializeToElement(new { task }))
    .Append(JsonSerializer.SerializeToElement(new { task = "display", url = "https://example.invalid" }));
const string before = "14/02/2031 08:15", after = "14/02/2031 09:30";
string[] action = ["Tâche", before, "", "Le pilote de l’imprimante a été réinstallé.", "", ""];
string[] restored = ["Suivi", after, "", "L’impression fonctionne de nouveau.", "", "Publique"];
string[][][] cases = [
    [], [action], [restored], [action, restored], [restored, action],
    [action, restored, ["Suivi", "14/02/2031 10:00", "", "Le problème est toujours présent.", "", ""]],
    [action, ["Suivi", after, "", restored[3], "", "Privée"]],
    [["Tâche", before, "", action[3], "", "Ambiguë"], restored],
    [["Suivi", before, "", "Client réinstallé, connexion OK.", "", ""]],
    [action, ["Suivi", after, "", "Le VPN fonctionne de nouveau.", "", "Publique"]]
];
using var output = File.Open(file, FileMode.CreateNew, FileAccess.Write);
JsonSerializer.Serialize(output, new
{
    desktop = taskArgs.Select(request =>
    {
        LocalDesktopCommand? accepted = null;
        var result = LocalDesktopCommand.Run(request, default, () => new LocalDesktopAccess("tech", 42, 0), _ => true,
            command => { accepted = command; return new LocalDesktopResult(true, ""); });
        return new { request, allowed = result.Executed, label = accepted?.Label, destination = accepted?.Destination };
    }),
    history = cases.Select(rows =>
    {
        var document = new TicketLibraryDocument
        {
            Seed = new() { StatusCode = 6, Ticket = new("713", "https://example.invalid/front/ticket.form.php?id=713") },
            DetailComplete = true,
            Detail = new()
            {
                Ticket = new("713", "https://example.invalid/front/ticket.form.php?id=713"),
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new() {
                    Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [.. rows], Complete = true
                } }]
            }
        };
        var evidence = TicketLibraryHistory.Intervention(document);
        return new { document = JsonSerializer.SerializeToElement(document, JsonSerializerOptions.Web),
            action = evidence?.Body, confirmed = evidence?.HistoryResolution ?? false, confirmation = evidence?.Confirmation?.Text };
    }),
    choices = machines.Select(machine =>
    {
        var memory = (machine.Total, machine.Available);
        if (machine.Loaded is { } id) memory = RelaisModelCatalog.Without(memory, id);
        var rows = RelaisModelCatalog.List(emptyRoot, memory);
        var models = rows.Select(m => new { id = m.Id, fit = m.Fit, trial = m.Trial, recommended = m.Recommended,
            memoryShort = m.MemoryShort, issue = m.Issue });
        return new
        {
            total = machine.Total, available = machine.Available, loaded = machine.Loaded,
            adjusted = memory.Available, needs = rows.Select(m => m.MemoryBytes),
            models, ids = RelaisModelCatalog.Shortlist(rows)
        };
    }),
    sheets = sheets.Select(s => new
    {
        key = s.Key, hash = s.ContentHash,
        vector = Convert.ToHexStringLower(SHA256.HashData(RelaisShippedVectors.Of(s.VectorText) ?? throw new InvalidDataException(s.Key))),
        weights = s.Words.ToDictionary(word => word, s.Weight)
    }),
    searches,
    generation = GenerationReference.Cases(),
    engine = EngineReference.Arguments(),
    threads = EngineReference.Threads(),
    measures = await EngineReference.Measures(),
    weights = RelaisModelCatalog.WeightCatalogue(),
    headers = RelaisModelCatalog.WeightChecks(Path.GetDirectoryName(Path.GetFullPath(file))!),
    selections = RelaisModelCatalog.SelectionCases(),
    days = Enumerable.Range(0, count).Select(i => first.AddDays(i))
        .Select(d => new { holiday = WorkingDays.Holiday(d), weekend = WorkingDays.IsWeekend(d) }),
    tickets = tickets.Select(q => new { q.held, q.text, id = TicketAsked.Of(q.text, q.held) }),
    ids = ids.Select(text => new { text, id = TicketNumber.TryParse(text, out var value) ? value : null })
});
