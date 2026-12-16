using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

if (args is ["--index-sans-suivis", var source])
{
    await BuildWithoutFollowUpsAsync(Path.GetFullPath(source));
    return;
}
var directory = Path.GetFullPath(args.Single());
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var questions = JsonSerializer.Deserialize<Question[]>(File.ReadAllText(Path.Combine(directory, "questions.privees.json")), json)!;
var store = new TicketLibraryStore(Path.Combine(directory, "copie-privee.sqlite"));
var installation = (await store.ReadSourcesAsync()).Single();
var inventory = await store.SearchAsync(new() { Installation = installation, Limit = 1 });
if (inventory.Total != 878) throw new InvalidDataException("Inventaire inattendu.");
var results = new List<Result>();
var queries = questions.SelectMany(q => new[] { q.Plain, q.Variant }).OfType<string>().Distinct().Order(StringComparer.Ordinal);
foreach (string query in queries)
{
    var clock = Stopwatch.StartNew();
    var found = await store.SearchAsync(new() { Text = query, Installation = installation, Limit = 10 });
    clock.Stop();
    var ids = found.Rows.Select(row => row.Ticket.Id).ToList();
    if (ids.Distinct().Count() != ids.Count) throw new InvalidDataException("Tickets en double.");
    foreach (var q in questions.Where(q => q.Plain == query || q.Variant == query))
        results.Add(new(q.Id, q.Status, q.Plain == query ? "litteral" : "substitution", query, ids.IndexOf(q.Id) + 1, found.Total, clock.Elapsed.TotalMilliseconds));
}
File.WriteAllText(Path.Combine(directory, "sorties.privees.json"), JsonSerializer.Serialize(results, json));
Console.WriteLine($"{inventory.Total} tickets, {questions.Length} cas éligibles, {results.Count} observations.");

static async Task BuildWithoutFollowUpsAsync(string input)
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var documents = JsonSerializer.Deserialize<Document[]>(File.ReadAllText(Path.Combine(input, "projection.privee.json")), json)!;
    var file = Path.Combine(input, "bibliotheque-privee.sqlite");
    if (File.Exists(file)) throw new InvalidOperationException("La bibliothèque de destination existe déjà.");
    var library = new TicketLibraryStore(file);
    const string site = "https://corpus.example.test/glpi";
    foreach (var document in documents)
    {
        var ticket = new TicketReference(document.Id, site + "/front/ticket.form.php?id=" + document.Id);
        var observed = DateTimeOffset.Parse(document.Observed, CultureInfo.InvariantCulture);
        var seed = new TicketLibrarySeed
        {
            Ticket = ticket, Title = document.Title, Status = document.Status, StatusCode = document.Code,
            Category = document.Category, LastModifiedRaw = document.Modified,
            LastModifiedAt = DateTimeOffset.Parse(document.Modified, CultureInfo.InvariantCulture),
            LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = observed
        };
        var hits = document.Rows.Where(r => r.Kind != "Suivi").Select(r => new[] { r.Kind, "", "", r.Text, "", "" }).ToList();
        var detail = new TicketDetailResult
        {
            Ticket = ticket, Title = document.Title, ReadAt = observed,
            Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
            {
                Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = hits, Complete = true
            } }]
        };
        await library.SaveDetailAsync(seed, detail, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "projection-confirmee");
    }
    var all = await library.SearchAsync(new() { Installation = (await library.ReadSourcesAsync()).Single(), Limit = 1 });
    if (all.Total != 878) throw new InvalidDataException("Projection incomplète.");
}
record Document(string Id, string Title, string Category, string Status, int Code, string Modified, string Observed, Line[] Rows);
record Line(string Kind, string Text);
record Question(string Id, int Status, string Plain, string? Variant);
record Result(string Id, int Status, string Mode, string Query, int Rank, long Total, double Ms);
