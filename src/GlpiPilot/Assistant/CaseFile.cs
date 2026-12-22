using System.Text;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>One piece handed to the model. Its letter is its only name there: a letter that was not given is seen at once, where an invented
/// ticket number would look true.</summary>
internal sealed class CasePiece(char letter, KnownRemedy? remedy, RelaisSheet? sheet, string shown)
{
    private Evidence? _whole, _answer;
    internal char Letter => letter;
    internal KnownRemedy? Remedy => remedy;
    internal RelaisSheet? Sheet => sheet;
    /// <summary>What the model reads of it. It may be quoted for all that the ticket says.</summary>
    internal string Shown => shown;
    internal string Key => remedy?.Case.Key ?? sheet!.Key;
    internal string Answer => remedy?.Case.Remedy ?? sheet!.Answer;
    /// <summary>What this piece proves of a problem: its title, what was described and how it was settled.</summary>
    internal Evidence Whole => _whole ??= new(remedy is null ? sheet!.Title + "\n" + sheet.Answer
        : remedy.Case.Title + "\n" + remedy.Case.Document.Seed.Category + "\n" + remedy.Case.Problem + "\n" + remedy.Case.Remedy);
    /// <summary>What it proves of the remedy alone.</summary>
    internal Evidence Settled => _answer ??= new(Answer);
}

/// <summary>The few cases that the model reads before it writes, each cut to what tells it from the others.</summary>
internal sealed class CaseFile
{
    private const int MostRemedies = 5;
    private const string Cut = " […] ";

    internal IReadOnlyList<CasePiece> Pieces { get; }
    /// <summary>All that the pieces say together.</summary>
    internal IReadOnlyList<Evidence> Everything => Pieces.Select(piece => piece.Whole).ToList();
    internal CasePiece? this[char letter] => Pieces.FirstOrDefault(piece => piece.Letter == letter);

    private CaseFile(IReadOnlyList<CasePiece> pieces) => Pieces = pieces;

    /// <summary>The number of characters read for each depth. What a small computer reads, the person waits for.</summary>
    internal static int Room(string reasoning) => reasoning switch { "fast" => 1800, "deep" => 6000, _ => 3200 };

    internal static CaseFile Of(Findings found, int room, bool publishedOnly)
    {
        var pieces = new List<CasePiece>();
        var deep = room > 4000;
        foreach (var remedy in found.Remedies.Take(MostRemedies))
        {
            var letter = (char)('A' + pieces.Count);
            var item = remedy.Case;
            var settled = Middle(Lines(item.Remedy), deep ? 900 : 400, deep ? 400 : 200);
            var shown = new StringBuilder();
            shown.Append('[').Append(letter).Append("] ");
            if (publishedOnly) shown.Append("Solution publiée.");
            else
            {
                shown.Append(RelaisVectors.Flat(item.Title));
                if (item.Problem.Length > 0) shown.Append("\nSignalé : ").Append(Start(RelaisVectors.Flat(item.Problem), deep ? 500 : 240));
            }
            shown.Append(item.Proof == RemedyProof.Solution ? "\nRéglé par : " : "\nFait, d’après un suivi : ").Append(settled);
            if (pieces.Count > 1 && room < shown.Length) break;
            room -= shown.Length;
            pieces.Add(new(letter, remedy, null, shown.ToString()));
        }
        foreach (var sheet in found.Sheets.Take(pieces.Count == 0 ? 2 : 1))
        {
            var letter = (char)('A' + pieces.Count);
            var shown = "[" + letter + "] Fiche générale : " + RelaisVectors.Flat(sheet.Title) + "\n" + Middle(Lines(sheet.Answer), deep ? 900 : 500, 200);
            if (pieces.Count > 1 && room < shown.Length) break;
            room -= shown.Length;
            pieces.Add(new(letter, null, sheet, shown));
        }
        return new(pieces);
    }

    /// <summary>The file, then the message, which is read last.</summary>
    internal string Text(LibraryQuestion question)
    {
        var text = new StringBuilder("CAS RÉSOLUS\n").AppendJoin("\n\n", Pieces.Select(piece => piece.Shown));
        if (Pieces.Count == 0) text.Append("(aucun)");
        if (question.Context.Length > 0) text.Append("\n\nAVANT CE MESSAGE\n").Append(RelaisVectors.Cut(question.Context, 700));
        return text.Append("\n\nMESSAGE\n").Append(question.Message.Trim()).ToString();
    }

    private static string Lines(string text) => Regex.Replace(text.Replace('\u00a0', ' '), @"\s*\n\s*", "\n", RegexOptions.CultureInvariant).Trim();

    private static string Start(string text, int length)
    {
        if (text.Length <= length) return text;
        var space = text.LastIndexOf(' ', length - 1, length / 3);
        return RelaisVectors.Cut(text, space > 0 ? space : length).TrimEnd() + "…";
    }

    // The end of a long solution often says what held in the end.
    private static string Middle(string text, int first, int last)
    {
        if (text.Length <= first + last + Cut.Length) return text;
        var space = text.IndexOf(' ', text.Length - last);
        return Start(text, first).TrimEnd('…') + Cut + text[(space > 0 ? space + 1 : text.Length - last)..];
    }
}
