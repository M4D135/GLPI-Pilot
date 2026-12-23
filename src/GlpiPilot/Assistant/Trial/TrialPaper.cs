using System.Globalization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>Chooses the questions of a trial: solved tickets of the service, problems that no ticket can describe, and the invented messages. The kinds
/// are mixed, so that a trial stopped halfway still says something of each.</summary>
internal static class TrialPaper
{
    // The same number draws the same tickets again, as long as the library keeps them: two trials can then be compared question by question.
    private const int Paper = 1;
    // Products that do not exist: whatever the library holds, the only right answer is that nobody met this problem. To hide the tickets of a real one
    // proves nothing, since others still describe it, with another remedy that is right too.
    internal static readonly string[] Unheard =
    [
        "Le logiciel de planning Zorbélia s’ouvre sur une page grise avec le message « grille ZB-731 introuvable »",
        "La borne Pélikor de l’accueil affiche « capsule absente » et refuse toutes les signatures",
        "L’export Sérapix vers la comptabilité s’arrête à 62 % avec le code SPX-4410",
        "L’application Trévanix n’envoie plus les bons de sortie, le voyant « pont TX-12 » reste orange",
        "Le connecteur Ostrélia double chaque ligne de commande depuis le passage en version 9.4",
        "Le boîtier Miradrol du local technique clignote en violet et ne répond plus à la télécommande",
        "Dans Fluxandre, le bouton « Valider la tournée » reste gris pour tout le service",
        "Karbénis compte mal les heures de nuit depuis la règle KB-208",
        "La tablette Volnéria du quai réclame un « jeton de zone » à chaque lecture de palette",
        "Le tableau mural Noctilium reste figé sur la température d’hier"
    ];
    internal static (int Exam, int Counter) Size(string length) => length == TrialCodes.Full ? (30, 10) : (8, 3);
    internal static int Turns(string length) => Size(length) is var (exam, counter) ? exam + counter + TrialScenarios.All.Sum(item => item.Messages.Count) : 0;

    internal static async Task<IReadOnlyList<TrialItem>> DrawAsync(RelaisExamLibrary library, string length,
        Func<string, CancellationToken, Task<(string Problem, string Remedy)>> texts, Func<string, bool> answerable, CancellationToken ct)
    {
        var (exam, counter) = Size(length);
        var paper = library.Rows.Count == 0 ? [] : await RelaisExam.PaperAsync(library, exam, Paper, texts, answerable, ct).ConfigureAwait(false);
        static string Name(string letter, int index) => letter + (index + 1).ToString("00", CultureInfo.InvariantCulture);
        return Mixed([
            paper.Select((asked, index) => new TrialItem(Name("E", index), TrialCodes.Exam)
            {
                Messages = [asked.Question], Ticket = asked.Ticket.Id, Title = asked.Ticket.Title, Expected = asked.Solution, Remedy = asked.Remedy, Copies = [.. asked.Copies], Precedents = [.. asked.Precedents]
            }).ToList(),
            Unheard.Take(counter).Select((message, index) => new TrialItem(Name("C", index), TrialCodes.Counter) { Messages = [message] }).ToList(), TrialScenarios.All]);
    }

    private static List<TrialItem> Mixed(IReadOnlyList<IReadOnlyList<TrialItem>> kinds) =>
        [.. kinds.SelectMany((items, kind) => items.Select((item, index) => (item, kind, at: (index + .5) / items.Count))).OrderBy(entry => entry.at).ThenBy(entry => entry.kind).Select(entry => entry.item)];
}
