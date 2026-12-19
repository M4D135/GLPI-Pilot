using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisSameIncidentChecks
{
    private const string Offline = "L’imprimante du couloir apparaît hors ligne sur tous les postes, comment la remettre en service ?";
    private static readonly (string Id, string Title, string Problem, string Remedy)
        Jam = ("3996", "Bourrage à répétition IMP-417", "Le papier se froisse à chaque tirage recto verso.", "Remplacement du galet d’entraînement du bac 2 de l’imprimante."),
        Cable = ("35", "Imprimante IMP-208 hors ligne", "L’imprimante apparaît hors ligne sur tous les postes du bureau.", "Rebranchement du câble de l’imprimante sur la prise murale."),
        Told = ("512", "Plus aucune sortie papier", "La machine du palier est vue comme déconnectée.", "Attribution d’une adresse fixe à l’appareil.");

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: la solution de la même panne écarte celle d’une autre panne du même appareil", () =>
        {
            Require(PilotApplication.SameIncidentFixture(Offline, Jam, Cable).SequenceEqual(["35"]),
                "« Remplacez le galet d’entraînement » ne répare pas une imprimante hors ligne.");
            Require(PilotApplication.SameIncidentFixture("L’imprimante du couloir apparaît hors ligne sur tous les postes.", Jam, Cable).SequenceEqual(["35"]),
                "Demander « comment la remettre en service » ne change rien à la panne décrite.");
            Require(PilotApplication.SameIncidentFixture("Le rétablissement du tunnel échoue, comment le rétablir ?",
                    ("7", "Tunnel coupé", "Le rétablissement du tunnel échoue après la veille.", "Suppression du profil puis nouvelle importation.")).SequenceEqual(["7"]),
                "Un verbe de réparation qui décrit aussi la panne compte toujours.");
            Require(PilotApplication.SameIncidentFixture(Offline, Jam, Told).Length == 2, "Sans ticket de la même panne, rien n’est écarté à ce stade.");
            return Task.CompletedTask;
        }),
        ("Relais actions: une fois ces solutions données, une autre panne n’est pas une autre piste", async () =>
        {
            string asked = ""; string[] read = [];
            Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>> Scores(params float[] scores) => (question, reports, _) =>
            { asked = question; read = [.. reports]; return Task.FromResult<float[]?>(scores); };
            Require((await PilotApplication.ReportedAlikeFixture(Offline, Scores(-5.4f, -2f), Jam, Told)).SequenceEqual(["512"]),
                "La même panne dite autrement reste proposée, le bourrage non.");
            Require(asked == Offline && read.Length == 2 && read[0].StartsWith("Bourrage", StringComparison.Ordinal) && !read.Any(report => report.Contains("galet", StringComparison.Ordinal)),
                "Le reclasseur compare la demande d’origine à ce que le ticket signale, pas à son remède.");
            Require((await PilotApplication.ReportedAlikeFixture(Offline, Scores(-5.4f, -3.6f), Jam, Told)).Length == 0, "Plus rien à proposer : la réponse dira sa limite.");
            read = [];
            Require((await PilotApplication.ReportedAlikeFixture(Offline, Scores(), Cable, Jam)).SequenceEqual(["35"]) && read.Length == 0,
                "La même panne dite avec les mêmes mots n’a pas besoin du reclasseur.");
            Require((await PilotApplication.ReportedAlikeFixture(Offline, null, Jam, Told)).Length == 2 &&
                (await PilotApplication.ReportedAlikeFixture(Offline, (_, _, _) => Task.FromException<float[]?>(new InvalidOperationException("arrêté")), Jam, Told)).Length == 2,
                "Sans reclasseur, ou s’il s’arrête, la relance garde ce qu’elle a lu.");
        }),
        ("Relais actions: le reclasseur ne lit que les fiches intégrées qui parlent de la panne", async () =>
        {
            string[] read = [];
            Task<float[]?> Rank(string question, IReadOnlyList<string> passages, CancellationToken ct) { read = [.. passages]; return Task.FromResult<float[]?>(new float[passages.Count]); }
            var sheets = RelaisSheets.Parse("""
                [{"titre":"Imprimante hors ligne","questions":["Pourquoi mon imprimante est-elle hors ligne ?"],"reponse":"Vérifiez le câble réseau."},
                 {"titre":"Imprimante lente","questions":["Pourquoi mon imprimante est-elle lente ?"],"reponse":"Réduisez la qualité."},
                 {"titre":"Imprimante sans couleur","questions":["Pourquoi mon imprimante sort-elle du gris ?"],"reponse":"Activez la couleur."}]
                """);
            // Without a vector, the sheets are found by their words and the library is never opened.
            var every = await RelaisSheets.RankAsync(null!, sheets, "imprimante hors ligne", null, default, rank: Rank);
            Require(every.Count == 3 && read.Length == 3, "Les trois fiches nomment l’imprimante.");
            var kept = await RelaisSheets.RankAsync(null!, sheets, "imprimante hors ligne", null, default, rank: Rank, about: sheet => sheet.Title.Contains("hors ligne", StringComparison.Ordinal));
            Require(kept.Count == 1 && kept[0].Sheet.Key == sheets[0].Key && read.Length == 1 && read[0].StartsWith("Imprimante hors ligne", StringComparison.Ordinal),
                "Une fiche écartée d’avance ne coûte aucun calcul.");
        })
    ];

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        private static RelaisPiece SolvedPieceFixture((string Id, string Title, string Problem, string Remedy) ticket) =>
            new(ticket.Title + "\n" + ticket.Remedy, new("S" + ticket.Id, "Ticket #" + ticket.Id + " · " + ticket.Title, ticket.Remedy, ticket.Id,
                RelaisResponseBrowser.TicketUrl(ticket.Id), VerifiedSolution: true)) { Title = ticket.Title, Problem = ticket.Problem };

        internal static string[] SameIncidentFixture(string question, params (string Id, string Title, string Problem, string Remedy)[] tickets) =>
            [.. SameIncidentFirst(new(question, []), tickets.Select(SolvedPieceFixture)).Select(piece => piece.Source.TicketId)];

        internal static async Task<string[]> ReportedAlikeFixture(string question, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank,
            params (string Id, string Title, string Problem, string Remedy)[] tickets)
        {
            var chat = new RelaisConversation { Installation = "", Profile = "", Audience = "tech" };
            var turn = new RelaisTurn(chat, new RelaisTalk { Rank = rank }, "Ça n’a pas suffi.", question, false, [], (_, _) => { }, _ => { });
            var focus = new RelaisTitleFocus(question, []);
            var kept = await ReportedAlikeAsync(turn, focus, SameIncidentFirst(focus, tickets.Select(SolvedPieceFixture)), default);
            return [.. kept.Select(piece => piece.Source.TicketId)];
        }
    }
}
