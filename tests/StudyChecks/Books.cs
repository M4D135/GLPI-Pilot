using System.Globalization;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>One invented ticket. Its mark is a word that no other ticket has.</summary>
internal sealed record Book(string Id, string Title, string Problem, string Remedy)
{
    public (string Kind, string Text, string Visibility)[] Follows { get; init; } = [];
    public bool Private { get; init; }
    public string Mark { get; init; } = "";
    /// <summary>Days after which it was changed again.</summary>
    public int Later { get; init; }
}

internal static class Books
{
    private const string Address = "https://assistance.example/glpi/front/ticket.form.php?id=";
    internal static readonly string Site = ObjectIdentity.Installation(Address + "1");

    /// <summary>Badges refused, settled in three ways, far enough from one another not to be one event, among other subjects.</summary>
    internal static List<Book> Badges()
    {
        string[] marks = ["Orvane", "Belmor", "Cadrin", "Dorsal", "Estival", "Falguier", "Gravelin", "Hautval", "Isoline", "Jonquet"];
        string[] remedies =
        [
            "Réencodage du badge depuis le poste d'accueil avec le profil {0}. Contrôle du passage au portillon avec la personne.",
            "Remplacement du lecteur mural par un modèle {0}, puis synchronisation du contrôleur d'accès."
        ];
        var badges = marks.Select((mark, index) => new Book((100 + 50 * index).ToString(CultureInfo.InvariantCulture), "Badge refusé au portillon " + (index % 2 == 0 ? "nord" : "sud"),
            "Bonjour, le badge est refusé au portillon du site " + mark + ". Le voyant du lecteur reste rouge.", string.Format(CultureInfo.InvariantCulture, remedies[index % 3 == 2 ? 1 : 0], mark))
        { Mark = mark, Follows = index % 4 == 0 ? [("Suivi", "Le badge était désactivé dans le contrôleur d'accès.", "")] : [("Suivi", "Code du coffre changé à cette occasion.", "Privé")] }).ToList();
        badges.Add(new("620", "Scanner du comptoir en panne", "Le scanner du comptoir ne répond plus.", "Changement du câble du scanner et redémarrage du poste."));
        badges.Add(new("640", "Écran noir en salle de réunion", "L'écran de la salle reste noir.", "Remplacement du câble vidéo par un câble neuf."));
        return badges;
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    private static (TicketLibrarySeed Seed, TicketDetailResult Detail) Written(Book ticket)
    {
        var date = Start.AddDays(int.Parse(ticket.Id, CultureInfo.InvariantCulture) / 10 + ticket.Later);
        var seed = new TicketLibrarySeed
        {
            Ticket = new(ticket.Id, Address + ticket.Id), Title = ticket.Title, StatusCode = 6, Status = "Clos", Category = "Essai", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds",
            LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ObservedAt = date.AddDays(1)
        };
        var rows = new List<string[]> { new[] { "Description initiale", "", "Demandeur synthétique", ticket.Problem, "", "" } };
        rows.AddRange(ticket.Follows.Select(follow => new[] { follow.Kind, "", "MARTIN Technicien", follow.Text, "", follow.Visibility }));
        rows.Add(["Solution", "", "Technicien synthétique", ticket.Remedy, "", ticket.Private ? "Privé" : ""]);
        return (seed, new()
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new() { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
        });
    }

    internal static SolvedCase Solved(Book ticket)
    {
        var (seed, detail) = Written(ticket);
        return new(new() { Key = "essai:Ticket:" + ticket.Id, Seed = seed, Detail = detail }, RelaisExam.Told(ticket.Problem).Trim(), ticket.Remedy, RemedyProof.Solution, "Solution", new HashSet<string>());
    }

    internal static async Task SaveAsync(TicketLibraryStore store, Book ticket)
    {
        var (seed, detail) = Written(ticket);
        await store.SaveDetailAsync(seed, detail, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "essai-v1");
    }
}
