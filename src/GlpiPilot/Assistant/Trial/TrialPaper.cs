using System.Globalization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>Chooses the questions of a trial: solved tickets of the service, the same ones asked again with every known case hidden, and the invented
/// messages. The kinds are mixed, so that a trial stopped halfway still says something of each.</summary>
internal static class TrialPaper
{
    // The same number draws the same tickets again, as long as the library keeps them: two trials can then be compared question by question.
    private const int Paper = 1;
    internal static (int Exam, int Counter) Size(string length) => length == TrialCodes.Full ? (30, 10) : (8, 3);
    internal static int Turns(string length) => Size(length) is var (exam, counter) ? exam + counter + TrialScenarios.All.Sum(item => item.Messages.Count) : 0;

    internal static async Task<IReadOnlyList<TrialItem>> DrawAsync(RelaisExamLibrary library, string length,
        Func<string, CancellationToken, Task<(string Problem, string Remedy)>> texts, Func<string, bool> answerable, CancellationToken ct)
    {
        var (exam, counter) = Size(length);
        var paper = library.Rows.Count == 0 ? [] : await RelaisExam.PaperAsync(library, exam, Paper, texts, answerable, ct).ConfigureAwait(false);
        TrialItem Item(RelaisExamCase asked, string kind, int number) => new((kind == TrialCodes.Exam ? "E" : "C") + (number + 1).ToString("00", CultureInfo.InvariantCulture), kind)
        {
            Messages = [asked.Question], Ticket = asked.Ticket.Id, Title = asked.Ticket.Title, Expected = asked.Solution, Remedy = asked.Remedy,
            Copies = kind == TrialCodes.Exam ? [.. asked.Copies] : [.. asked.Copies.Union(asked.Precedents)], Precedents = kind == TrialCodes.Exam ? [.. asked.Precedents] : []
        };
        return Mixed([paper.Select((asked, index) => Item(asked, TrialCodes.Exam, index)).ToList(),
            paper.Where(asked => asked.Known).Take(counter).Select((asked, index) => Item(asked, TrialCodes.Counter, index)).ToList(), TrialScenarios.All]);
    }

    private static List<TrialItem> Mixed(IReadOnlyList<IReadOnlyList<TrialItem>> kinds) =>
        [.. kinds.SelectMany((items, kind) => items.Select((item, index) => (item, kind, at: (index + .5) / items.Count))).OrderBy(entry => entry.at).ThenBy(entry => entry.kind).Select(entry => entry.item)];
}
