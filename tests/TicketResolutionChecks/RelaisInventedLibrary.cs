using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;

// The invented library of the checks: 288 tickets, 294 messages, nothing of any company. The examination with real engines fills the
// library of the application with the same tickets.
internal static partial class RelaisQualityChecks
{
    private const string Site = "https://assistance.example/glpi";
    internal sealed record Ticket(string Id, string Sujet, string Titre, string Categorie, string Description, string[] Suivis, string Solution, int Jour);
    internal sealed record Question(string Id, string Sujet, string Genre, string Texte, string[] Attendus, string Apres = "", string Attendu = "");
    internal sealed record Library(Ticket[] Tickets, Question[] Questions);
    private static readonly JsonSerializerOptions Loose = new() { PropertyNameCaseInsensitive = true };

    internal static Library Shipped()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("bibliotheque.json")!;
        return JsonSerializer.Deserialize<Library>(stream, Loose)!;
    }

    internal static async Task<(TicketLibraryStore Store, string Installation)> OpenAsync(string root, Library library)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "relais-quality.db"));
        await FillAsync(store, library);
        return (store, ObjectIdentity.Installation(Site + "/front/ticket.form.php?id=1"));
    }

    internal static async Task FillAsync(TicketLibraryStore store, Library library)
    {
        var start = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        foreach (var ticket in library.Tickets)
        {
            var date = start.AddDays(ticket.Jour);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(ticket.Id, Site + "/front/ticket.form.php?id=" + ticket.Id), Title = ticket.Titre, StatusCode = 6, Status = "Clos",
                Category = ticket.Categorie, LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            var rows = new List<string[]> { new[] { "Description initiale", "", "Demandeur synthétique", ticket.Description, "", "" } };
            foreach (var follow in ticket.Suivis) rows.Add(["Suivi", "", "Technicien synthétique", follow, "", ""]);
            rows.Add(["Solution", "", "Technicien synthétique", ticket.Solution, "", ""]);
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = seed.Title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
    }

    /// <summary>One later ticket for each subject that documents a remedy: the trouble told in other words, the same remedy. Its source is the
    /// ticket whose remedy it took.</summary>
    internal static (Ticket[] Tickets, Dictionary<string, string> Sources) Later()
    {
        var shipped = Shipped();
        var tickets = new List<Ticket>();
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var question in shipped.Questions.Where(q => q.Genre == "proche"))
        {
            var words = TicketLibraryResolutionService.RelaisContentWords(question.Texte).ToHashSet(StringComparer.Ordinal);
            if (shipped.Tickets.FirstOrDefault(t => t.Sujet == question.Sujet && TicketLibraryResolutionService.RelaisContentWords(t.Solution).Length > 12
                && TicketLibraryResolutionService.RelaisContentWords(t.Titre).Any(words.Contains)) is not { } source) continue;
            var id = (20001 + tickets.Count).ToString();
            tickets.Add(new(id, question.Sujet, RelaisVectors.Cut(question.Texte, 60), source.Categorie, "Bonjour, " + question.Texte + " Merci d’avance.", [], source.Solution + " Contrôlé avec la personne.", 400 + tickets.Count));
            sources[id] = source.Id;
        }
        return ([.. tickets], sources);
    }
}
