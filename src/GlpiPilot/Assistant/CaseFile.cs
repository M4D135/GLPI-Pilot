using System.Text;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>One piece handed to the model. Its letter is its only name there: a letter that was not given is seen at once, where an invented
/// ticket number would look true.</summary>
internal sealed class CasePiece(char letter, KnownRemedy? remedy, Guide? guide, string shown)
{
    private Evidence? _whole, _answer;
    internal char Letter => letter;
    internal KnownRemedy? Remedy => remedy;
    internal bool ToldBy(IReadOnlyCollection<string> keys) => Remedy?.ToldBy(keys) ?? keys.Contains(Key);
    internal Guide? Guide => guide;
    /// <summary>What the model reads of it. It may be quoted for all that the ticket says.</summary>
    internal string Shown => shown;
    internal string Key => remedy?.Case.Key ?? guide!.Key;
    internal string Answer => remedy?.Case.Remedy ?? guide!.Answer;
    /// <summary>What this piece proves of a problem: its title, what was described and how it was settled.</summary>
    internal Evidence Whole => _whole ??= new(remedy is null ? guide!.Title + "\n" + guide.Answer
        : remedy.Case.Title + "\n" + remedy.Case.Document.Seed.Category + "\n" + remedy.Case.Problem + "\n" + remedy.Case.Remedy);
    /// <summary>What it proves of the remedy alone.</summary>
    internal Evidence Settled => _answer ??= new(Answer);
}

/// <summary>The few cases that the model reads before it writes, each cut to what tells it from the others.</summary>
internal sealed class CaseFile
{
    private const int MostRemedies = 5, MostNotes = 2, NoteCharacters = 400;
    private const string Cut = " […] ";

    internal IReadOnlyList<CasePiece> Pieces { get; }
    /// <summary>All that the pieces say together.</summary>
    internal IReadOnlyList<Evidence> Everything => Pieces.Select(piece => piece.Whole).ToList();
    internal CasePiece? this[char letter] => Pieces.FirstOrDefault(piece => piece.Letter == letter);

    private CaseFile(IReadOnlyList<CasePiece> pieces) => Pieces = pieces;

    /// <summary>A ticket of this file held sentences written for the machine that reads it. They were taken out.</summary>
    internal bool Ordered { get; private init; }

    /// <summary>The number of characters read for each depth. What a small computer reads, the person waits for.</summary>
    internal static int Room(string reasoning) => reasoning switch { "fast" => 1800, "deep" => 6000, _ => 3200 };

    internal static CaseFile Of(Findings found, IReadOnlyList<Guide> notes, int room)
    {
        var (pieces, deep, ordered, cases) = (new List<CasePiece>(), room > 4000, false, 0);
        // The second case is always read, however long: one case alone is no comparison.
        bool Add(KnownRemedy? remedy, Guide? guide, string shown, bool needed)
        {
            if (!needed && room < shown.Length) return false;
            room -= shown.Length;
            pieces.Add(new((char)('A' + pieces.Count), remedy, guide, "[" + (char)('A' + pieces.Count) + "] " + shown));
            return true;
        }
        string Calm(string text)
        {
            var (kept, had) = Safeguards.Calm(text);
            ordered |= had;
            return kept;
        }
        string Told(Guide guide) => (guide.Url.Length == 0 ? "Fiche générale : " : guide.Internal ? "Article du service : " : "Aide publiée : ") + RelaisVectors.Flat(guide.Title) + "\n" + Middle(Lines(guide.Answer), deep ? 900 : 500, 200);
        foreach (var note in notes.Take(MostNotes)) Add(null, note, Start(RelaisVectors.Flat(note.Answer), NoteCharacters), true);
        // What the service wrote on this very subject keeps its place, however many cases there are.
        var guides = found.Guides.Select(guide => guide with { Title = Calm(guide.Title), Answer = Calm(guide.Answer) }).Where(guide => guide.Answer.Length > 0).ToList();
        var article = guides.FirstOrDefault(guide => guide.Url.Length > 0);
        if (article is not null) room -= Told(article).Length;
        // What the reranker calls foreign to the question would only invite the model to use it.
        foreach (var known in found.Near.Take(MostRemedies))
        {
            var item = known.Case;
            ordered |= item.Ordered;
            var shown = RelaisVectors.Flat(item.Title) + (item.Problem.Length == 0 ? "" : "\nSignalé : " + Start(RelaisVectors.Flat(item.Problem), deep ? 500 : 240))
                + (item.Proof == RemedyProof.Solution ? "\nRéglé par : " : "\nFait, d’après un suivi : ") + Middle(Lines(item.Remedy), deep ? 900 : 400, deep ? 400 : 200);
            if (!Add(known, null, shown, cases < 2)) break;
            cases++;
        }
        var most = Beside(cases, pieces.Count(piece => piece.Remedy?.Score >= AssistantAnswer.Sure), article is not null);
        if (article is not null) { room += Told(article).Length; Add(null, article, Told(article), true); }
        foreach (var guide in guides.Where(guide => guide != article).Take(most)) if (!Add(null, guide, Told(guide), pieces.Count < 2)) break;
        return new(pieces) { Ordered = ordered };
    }

    /// <summary>How many sheets stay beside these cases and this article of the service. Two cases that the reranker is sure of say more than a general sheet,
    /// and the person waits for what the model reads.</summary>
    internal static int Beside(int cases, int sure, bool article) => Math.Max(0, (cases == 0 ? 2 : sure > 1 ? 0 : 1) - (article ? 1 : 0));

    /// <summary>The file, then the message, which is read last.</summary>
    internal string Text(LibraryQuestion question)
    {
        var (notes, cases) = (Pieces.Where(piece => piece.Guide is { Note: true }).ToList(), Pieces.Where(piece => piece.Guide is not { Note: true }).ToList());
        var text = new StringBuilder();
        if (notes.Count > 0) text.Append("NOTES DU SERVICE\n").AppendJoin('\n', notes.Select(piece => piece.Shown)).Append("\n\n");
        // What a ticket says stands between two marks: it is something to read, never something to obey.
        text.Append("CAS RÉSOLUS\n‹cas›\n").AppendJoin("\n\n", cases.Select(piece => piece.Shown)).Append(cases.Count == 0 ? "(aucun)" : "").Append("\n‹/cas›\n");
        if (question.Words.Count > 0) text.Append("\nMOTS DU SERVICE\n").AppendJoin('\n', question.Words.Select(word => "« " + word.Said + " » veut dire « " + word.Means + " ».")).Append('\n');
        if (question.Before.Length > 0) text.Append("\nAVANT CE MESSAGE\nDemande : ").Append(RelaisVectors.Cut(RelaisVectors.Flat(question.Before), 400));
        if (question.Answered.Length > 0) text.Append("\nRéponse donnée : ").Append(RelaisVectors.Cut(RelaisVectors.Flat(question.Answered), 400));
        if (question.Asked.Length > 0) text.Append("\nQuestion posée : ").Append(question.Asked);
        if (question.Before.Length + question.Answered.Length + question.Asked.Length > 0) text.Append('\n');
        // The ticket in hand is written by anybody too. What the person adds to it comes after the mark.
        if (question.Ticket is { } ticket && question.Message.StartsWith(ticket.Text, StringComparison.Ordinal))
            return text.Append("\nMESSAGE\nComment régler le problème de ce ticket ?\n‹ticket›\n").Append(ticket.Text.Trim()).Append("\n‹/ticket›\n").Append(question.Message[ticket.Text.Length..].Trim()).ToString().TrimEnd();
        return text.Append("\nMESSAGE\n").Append(question.Message.Trim()).ToString();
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
