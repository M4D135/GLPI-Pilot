using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

/// <summary>What the person would do next after one answer, beside its mark. Right: the good case is named first, or no case is affirmed where
/// none is good. A case shown as close, to compare, is not affirmed. The lines are those that the check of the written answer kept and removed.</summary>
internal sealed record ExamDecision(bool Known, bool Right, int Kept, int Removed)
{
    internal const string With = "-avec", Without = "-sans";

    /// <summary>Read from the result as it was recorded: an examination made before this figure existed gives it too.</summary>
    internal static ExamDecision Of(JsonElement result, bool known)
    {
        var journal = result.GetProperty("journal");
        var exam = result.GetProperty("ligne").GetProperty("examen");
        var good = Texts(journal.GetProperty("examen").GetProperty("precedents"));
        var steps = journal.TryGetProperty("chemin", out var path) ? path.EnumerateArray().ToList() : [];
        List<JsonElement> Named(string step) => steps.Where(item => item.GetProperty("etape").GetString() == step).ToList();
        string first; bool affirmed;
        if (Named("ecran").LastOrDefault() is { ValueKind: JsonValueKind.Object } screen && screen.TryGetProperty("etat", out var state))
        {
            // The words of AnswerView: a case settled before in this way, or cases that are only close.
            affirmed = state.GetString() == "settled";
            first = affirmed || state.GetString() == "close" ? Texts(screen.GetProperty("remedes")).FirstOrDefault("") : "";
        }
        else
        {
            var sources = journal.GetProperty("sourcesCompletes").EnumerateArray().ToList();
            first = sources.Count > 0 ? sources[0].GetProperty("ticket").GetString()! : "";
            affirmed = sources.Any(source => source.GetProperty("solution").GetBoolean());
        }
        bool failed = exam.GetProperty("verdict").GetString() == RelaisExam.Void || exam.GetProperty("cause").GetString() == RelaisExam.Error;
        int Lines(string name) => Named("controle").Sum(item => item.TryGetProperty(name, out var lines) ? lines.GetArrayLength() : 0);
        return new(known, !failed && (known ? good.Contains(first) : !affirmed), Lines("gardees"), Lines("retirees"));
    }

    private static List<string> Texts(JsonElement list) => list.EnumerateArray().Select(item => item.GetString()!).ToList();

    internal static string Told(IReadOnlyList<(string Id, ExamDecision Decision)> rows)
    {
        int Right(bool known) => rows.Count(row => row.Decision.Known == known && row.Decision.Right);
        int known = rows.Count(row => row.Decision.Known), kept = rows.Sum(row => row.Decision.Kept), removed = rows.Sum(row => row.Decision.Removed);
        return string.Create(CultureInfo.InvariantCulture, $"- **Bonnes décisions** : {Right(true) + Right(false)} sur {rows.Count}, dont le bon cas nommé en premier {Right(true)} sur {known} et aucun cas affirmé quand il n’y en a pas {Right(false)} sur {rows.Count - known}\n- **Contrôle** : {removed} passages retirés pour {kept} lignes gardées\n");
    }

    /// <summary>Against the witness, a message asked twice counts once: won when more of its two decisions are right.</summary>
    internal static string Against(IReadOnlyList<(string Id, ExamDecision Decision)> rows, IReadOnlyList<(string Id, ExamDecision Decision)> witness)
    {
        var both = rows.Select(row => row.Id).Intersect(witness.Select(row => row.Id)).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, int> Right(IReadOnlyList<(string Id, ExamDecision Decision)> all) => all.Where(row => both.Contains(row.Id))
            .GroupBy(row => row.Id.EndsWith(With, StringComparison.Ordinal) ? row.Id[..^With.Length] : row.Id.EndsWith(Without, StringComparison.Ordinal) ? row.Id[..^Without.Length] : row.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(row => row.Decision.Right), StringComparer.Ordinal);
        Dictionary<string, int> mine = Right(rows), other = Right(witness);
        int won = mine.Count(item => item.Value > other[item.Key]), lost = mine.Count(item => item.Value < other[item.Key]);
        return string.Create(CultureInfo.InvariantCulture, $"- **Décisions face au témoin** : {won} gagnées, {lost} perdues sur {mine.Count} messages communs, hasard {ExamSummary.Chance(won, lost):0.000}\n");
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        /// <summary>One message for each subject of the invented library, asked as it is, then with every ticket that answers it hidden: the right
        /// answer is then that no case is known. The bench asks, keeps and marks them as it does a paper.</summary>
        internal async Task<int> ExamTwiceAsync(string kind)
        {
            var library = await TicketLibrary.RelaisExamLibraryAsync(ObjectIdentity.Installation(Settings.PortalUrl), default);
            var rows = library.Rows.Select((row, index) => (row.Id, index)).ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
            var none = new HashSet<string>();
            // Asked after every ticket of the library.
            var asked = new RelaisExamRow("", (library.Rows[^1].Number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "", "");
            var cases = RelaisQualityChecks.Shipped().Questions.Where(question => question.Genre == kind).SelectMany(question =>
            {
                var source = question.Attendus.First(rows.ContainsKey);
                var said = TicketLibraryResolutionService.RelaisContentWords(question.Texte).ToHashSet(StringComparer.Ordinal);
                var remedy = library.Remedy(rows[source]).Where(word => !said.Contains(word)).ToDictionary(word => word, library.Weight, StringComparer.Ordinal);
                var solution = RelaisQualityChecks.Shipped().Tickets.Single(ticket => ticket.Id == source).Solution;
                var good = question.Attendus.ToHashSet(StringComparer.Ordinal);
                return new RelaisExamCase[]
                {
                    new(question.Sujet + ExamDecision.With, asked, question.Texte, solution, none, good, remedy),
                    new(question.Sujet + ExamDecision.Without, asked, question.Texte, solution, good, none, remedy)
                };
            }).ToList();
            _relaisExam = cases.ToDictionary(item => item.Id, StringComparer.Ordinal);
            _relaisBenchQuestions = cases.Select(item => new RelaisBenchQuestion(item.Id, item.Question, RelaisExam.Category, Confidential: true, SameConversation: false,
                new([], new Dictionary<string, string>(StringComparer.Ordinal), [], [], [], [], null, null, null, null, null))).ToArray();
            _examples = null; _relaisBenchSet = "Jeu double";
            return cases.Count;
        }
    }
}
