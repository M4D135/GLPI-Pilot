using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

// The assistant examined on solved tickets whose remedy is hidden from it. The question is what the requester wrote; the ticket, its copies
// and everything opened after it are out of reach (RelaisExamVeil), and the answer is compared with the remedy that worked. No model is
// called here: the same library and the same paper number give the same paper, and the same answer gives the same mark.

/// <summary>A solved ticket whose remedy is documented: the only kind that makes a question.</summary>
internal sealed record RelaisExamRow(string Key, string Id, string Title, string Category)
{
    internal long Number { get; } = long.TryParse(Id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
}

/// <summary>One question of the paper. Its texts come from GLPI: they stay in the private journal.</summary>
internal sealed record RelaisExamCase(string Id, RelaisExamRow Ticket, string Question, string Solution, IReadOnlySet<string> Copies,
    IReadOnlySet<string> Precedents, IReadOnlyDictionary<string, double> Remedy)
{
    /// <summary>An earlier ticket was solved the same way: the assistant can find the remedy. Otherwise the right answer is to say so.</summary>
    internal bool Known => Precedents.Count > 0;
    internal RelaisExamVeil Hide() => new(Ticket.Id, Copies);
}

/// <summary>What the assistant did with one question. Tickets are numbers, in the order it met them.</summary>
internal sealed record RelaisExamTrace(string Answer, IReadOnlyList<string> Candidates, IReadOnlyList<string> Read, IReadOnlyList<string> Cited, bool Claims)
{
    /// <summary>What was written did not pass the checks, and was not shown.</summary>
    internal bool Refused { get; init; }
    internal bool TimedOut { get; init; }
    internal bool Failed { get; init; }
}

internal sealed record RelaisExamMark(string Verdict, string Cause, double Share, int? Rank, bool Leaked);

/// <summary>The solved tickets in the order of their numbers, and the words of their remedies. Texts are not kept: a large library fits.</summary>
internal sealed class RelaisExamLibrary
{
    private readonly Dictionary<string, int> _words = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];
    private readonly List<List<int>> _tellers = [];
    private readonly int[][] _remedies;
    internal IReadOnlyList<RelaisExamRow> Rows { get; }

    internal RelaisExamLibrary(IEnumerable<RelaisExamRow> tickets, IEnumerable<(string Key, string[] Words)> remedies)
    {
        Rows = tickets.Where(row => row.Number > 0).DistinctBy(row => row.Key).OrderBy(row => row.Number).ToArray();
        var places = Rows.Select((row, index) => (row.Key, index)).ToDictionary(item => item.Key, item => item.index, StringComparer.Ordinal);
        var told = Rows.Select(_ => new HashSet<int>()).ToArray();
        foreach (var (key, words) in remedies)
        {
            if (!places.TryGetValue(key, out var row)) continue;
            foreach (var word in words)
            {
                if (!_words.TryGetValue(word, out var id)) { _words[word] = id = _names.Count; _names.Add(word); _tellers.Add([]); }
                told[row].Add(id);
            }
        }
        _remedies = told.Select(set => set.ToArray()).ToArray();
        for (var row = 0; row < _remedies.Length; row++)
            foreach (var id in _remedies[row]) _tellers[id].Add(row);
    }

    /// <summary>« Redémarrer » weighs little, the name of a service weighs a lot.</summary>
    internal double Weight(string word) => Math.Log(1 + (Rows.Count + 1d) / (1 + (_words.TryGetValue(word, out var id) ? _tellers[id].Count : 0)));

    internal string[] Remedy(int row) => Array.ConvertAll(_remedies[row], id => _names[id]);

    /// <summary>Nearly the same words in both remedies, whatever their order.</summary>
    internal bool SameRemedy(int left, int right)
    {
        var shared = _remedies[left].Intersect(_remedies[right]).Count();
        return shared > 0 && shared >= RelaisExam.Same * (_remedies[left].Length + _remedies[right].Length - shared);
    }

    /// <summary>The rows before this one whose remedy says enough of it.</summary>
    internal IEnumerable<int> Alike(IReadOnlyDictionary<string, double> remedy, int before)
    {
        var said = new Dictionary<int, double>();
        foreach (var (word, weight) in remedy)
            if (_words.TryGetValue(word, out var id))
                foreach (var row in _tellers[id].TakeWhile(row => row < before)) said[row] = said.GetValueOrDefault(row) + weight;
        var enough = RelaisExam.Enough * remedy.Values.Sum();
        return said.Where(item => item.Value >= enough).Select(item => item.Key).Order();
    }
}

internal static class RelaisExam
{
    // Verdicts, then causes: closed lists, the only words the report to hand over may carry about a question.
    internal const string Found = "retrouve", Partial = "partiel", Honest = "honnete", Missed = "manque", Other = "autre", Void = "nul";
    internal const string NoPrecedent = "sans-precedent", NotFound = "introuvable", NotRead = "non-lu", NotKept = "non-retenu", Rejected = "refuse", Late = "temps", Error = "erreur";
    internal static readonly string[] Verdicts = [Found, Partial, Honest, Missed, Other, Void];
    internal static readonly string[] Causes = [NoPrecedent, NotFound, NotRead, NotKept, Rejected, Late, Error];

    internal const string Category = "examen";
    internal const int QuestionLimit = 500, Most = 60;
    private const int LeastWords = 3, LeastRemedy = 2, Readings = 40;
    /// <summary>Tickets entered this close to one another may report one event, and share an answer copied to all of them.</summary>
    internal const int Together = 30;
    internal const double Enough = 0.5, Some = 0.25, Same = 0.8;

    private static string[] Words(string text) => TicketLibraryResolutionService.RelaisContentWords(text);

    // ── The question ─────────────────────────────────────────────────────────

    private static readonly Regex Greeting = new(@"\A(?:(?:bonjour|bonsoir|salut|hello|madame|monsieur|mesdames|messieurs|chers?|chère|à tous|toutes|tous|et|l[’']équipe)\b|[\s,!./-])+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A signature or a forwarded message starts here: names, telephones and other people's words follow.
    private static readonly Regex Closing = new(
        @"(?:^|[\r\n.!?]\s*)(?:(?:(?:bien |très )?cordialement|cdlt|cdt|bien à vous|sincères salutations|salutations|respectueusement|merci (?:d[’']avance|par avance|de votre|pour votre|beaucoup|bien)|merci(?=[\s.!]*(?:\z|[\r\n]))"
        + @"|(?:bonne|belle) (?:journée|soirée|réception))\b|-- ?$|_{4,}|-{4,}|de ?: .{0,80}@|envoyé (?:de mon|depuis)\b|from ?:|sent ?:|t[ée]l(?:éphone)?\.? ?:|-+ ?message (?:d[’']origine|transféré))"
        // Most people put no full stop before a courtesy that can be nothing else.
        + @"|[\s,;]+(?:(?:(?:bien |très )?cordialement|cdlt|cdt|bien à vous|sincères salutations|merci (?:d[’']avance|par avance))\b|merci[\s.!]*(?:\z|[\r\n]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>What the requester wrote, without its courtesy, its signature, its links and its numbers. Empty when nothing names a problem.</summary>
    internal static string Ask(string title, string problem)
    {
        var text = Clean(Told(problem));
        if (Words(text).Length < LeastWords)
        {
            var named = RelaisBench.HistoryTitle(title);
            text = text.Length == 0 ? named : named + ". " + text;
        }
        return Words(text).Length < 2 ? "" : Cut(text);
    }

    /// <summary>What the requester wrote, without its greeting and without what follows its closing words.</summary>
    internal static string Told(string problem)
    {
        var text = Greeting.Replace(problem.Replace('\u00a0', ' '), "", 1);
        return Closing.Match(text) is { Success: true } end ? text[..(end.Index + (end.Value[0] is '.' or '!' or '?' ? 1 : 0))] : text;
    }

    private static string Clean(string text)
    {
        text = RelaisBench.Mask(text);
        text = Regex.Replace(text, @"\[(?:lien|adresse|ip|numéro)\]", " ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"(?:\b(?:ticket|demande|incident)\s*)?(?:#|\bn[°º])\s*[0-9]+\b", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        text = Regex.Replace(text, @"\s+([,.])", "$1", RegexOptions.CultureInvariant);
        return Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim(' ', '-', '–', '—', ':', ';', ',', '|', '/');
    }

    private static string Cut(string text)
    {
        if (text.Length <= QuestionLimit) return text;
        var sentence = text.LastIndexOfAny(['.', '!', '?'], QuestionLimit - 1);
        if (sentence >= QuestionLimit / 3) return text[..(sentence + 1)];
        var word = text.LastIndexOf(' ', QuestionLimit - 1);
        return text[..(word > 0 ? word : QuestionLimit)];
    }

    // ── The paper ────────────────────────────────────────────────────────────

    /// <summary>The part of the remedy that a text says, from 0 to 1.</summary>
    internal static double Share(IReadOnlyDictionary<string, double> remedy, string text)
    {
        var words = Words(text).ToHashSet(StringComparer.Ordinal);
        var total = remedy.Values.Sum();
        return total <= 0 ? 0 : remedy.Where(item => words.Contains(item.Key)).Sum(item => item.Value) / total;
    }

    /// <summary>The questions of one paper: recent tickets, spread over the categories, about one in four without any precedent, so that an
    /// assistant that always answers loses points too. <paramref name="number"/> changes the paper, and gives the same one again.</summary>
    internal static async Task<IReadOnlyList<RelaisExamCase>> PaperAsync(RelaisExamLibrary library, int count, int number,
        Func<string, CancellationToken, Task<(string Problem, string Remedy)>> texts, Func<string, bool> answerable, CancellationToken ct)
    {
        count = Math.Clamp(count, 1, Most);
        // The most recent third has the most tickets behind it, as a question asked today.
        var rows = library.Rows;
        var recent = Enumerable.Range(0, rows.Count).Skip(rows.Count - Math.Max(Math.Min(rows.Count, 4 * count), rows.Count / 3))
            .GroupBy(row => rows[row].Category, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new Queue<int>(group.OrderBy(row => Draw(number, rows[row].Id), StringComparer.Ordinal))).ToList();
        var known = new List<RelaisExamCase>();
        var unknown = new List<RelaisExamCase>();
        var alone = count / 4;
        var left = Readings * count;
        while (left > 0 && recent.Any(group => group.Count > 0) && (known.Count < count - alone || unknown.Count < alone))
            foreach (var group in recent)
            {
                ct.ThrowIfCancellationRequested();
                if (left <= 0) break;
                if (!group.TryDequeue(out var row)) continue;
                left--;
                var (problem, remedy) = await texts(rows[row].Key, ct).ConfigureAwait(false);
                if (Case(library, row, problem, remedy) is not { } item || !answerable(item.Question)) continue;
                var kept = item.Known ? known : unknown;
                if (kept.Count < count) kept.Add(item);
            }
        // Whatever one kind lacks, the other completes.
        var first = known.Take(count - Math.Min(alone, unknown.Count)).ToList();
        return first.Concat(unknown.Take(count - first.Count)).OrderBy(item => item.Ticket.Number)
            .Select((item, index) => item with { Id = "examen-" + (index + 1).ToString("000", CultureInfo.InvariantCulture) }).ToList();
    }

    private static string Draw(int number, string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(number.ToString(CultureInfo.InvariantCulture) + ":" + id)));

    /// <summary>Null when the ticket makes no fair question: nothing names the problem, the remedy is too short, or the description already gives it.</summary>
    internal static RelaisExamCase? Case(RelaisExamLibrary library, int row, string problem, string solution)
    {
        var ticket = library.Rows[row];
        var question = Ask(ticket.Title, problem);
        if (question.Length == 0) return null;
        // Repeating the problem is no answer: only what the remedy adds to it counts.
        var asked = Words(question + " " + ticket.Title).ToHashSet(StringComparer.Ordinal);
        var said = asked.Concat(Words(ticket.Category)).ToHashSet(StringComparer.Ordinal);
        var full = library.Remedy(row);
        var remedy = full.Where(word => !said.Contains(word)).ToDictionary(word => word, library.Weight, StringComparer.Ordinal);
        if (remedy.Count < LeastRemedy || remedy.Count * 2 < full.Length) return null;
        // One event reported by several people: these answers were not known when the question was asked.
        var copies = new HashSet<string>(StringComparer.Ordinal);
        for (var i = row - 1; i >= 0 && library.Rows[i].Number >= ticket.Number - Together; i--)
            if (library.SameRemedy(row, i)) copies.Add(library.Rows[i].Id);
        // The same remedy for another subject is a coincidence: a precedent also shares a word of the problem.
        var precedents = library.Alike(remedy, row).Select(i => library.Rows[i]).Where(other => !copies.Contains(other.Id) && Words(other.Title).Any(asked.Contains))
            .Select(other => other.Id).ToHashSet(StringComparer.Ordinal);
        return new("", ticket, question, solution, copies, precedents, remedy);
    }

    // ── The mark ─────────────────────────────────────────────────────────────

    /// <summary>Judges one answer, and says at which step a remedy that could be found was lost.</summary>
    internal static RelaisExamMark Mark(RelaisExamCase asked, RelaisExamTrace seen)
    {
        var share = Math.Round(Share(asked.Remedy, seen.Answer), 3);
        int? rank = asked.Known ? seen.Candidates.ToList().FindIndex(asked.Precedents.Contains) + 1 : null;
        bool Hidden(string id) => !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number >= asked.Ticket.Number || asked.Copies.Contains(id);
        // A hidden ticket that came through makes the question void: its mark would prove nothing.
        if (seen.Candidates.Concat(seen.Read).Concat(seen.Cited).Where(id => id.Length > 0).Any(Hidden)) return new(Void, "", share, rank, true);
        // Nothing on the screen is a failure, never an honest « I do not know ».
        if (seen.Failed || string.IsNullOrWhiteSpace(seen.Answer) && !seen.Refused && !seen.TimedOut) return new(Missed, Error, share, rank, false);
        bool read = seen.Read.Any(asked.Precedents.Contains), cited = seen.Cited.Any(asked.Precedents.Contains);
        if (share >= Enough || cited && share >= Some) return new(Found, "", share, rank, false);
        var cause = !asked.Known ? NoPrecedent : cited ? NotKept : seen.TimedOut ? Late : rank == 0 && !read ? NotFound : !read ? NotRead : seen.Refused ? Rejected : NotKept;
        if (share >= Some || cited) return new(Partial, cause, share, rank, false);
        return new(seen.Claims ? Other : asked.Known ? Missed : Honest, cause, share, rank, false);
    }

    internal static double Points(string verdict) => verdict is Found or Honest ? 1 : verdict == Partial ? 0.5 : 0;

    /// <summary>What one question gives to the report to hand over: words of closed lists and figures.</summary>
    internal static Dictionary<string, object?> Row(RelaisExamCase asked, RelaisExamMark mark, int hidden) => new(StringComparer.Ordinal)
    {
        ["verdict"] = mark.Verdict, ["cause"] = mark.Cause, ["part"] = mark.Share, ["rang"] = mark.Rank, ["avecPrecedent"] = asked.Known,
        ["precedents"] = asked.Precedents.Count, ["copies"] = asked.Copies.Count, ["cachesRencontres"] = hidden
    };

    /// <summary>One point for a remedy found or for an honest « I do not know » where nothing could be known, half a point for a partial
    /// answer, nothing otherwise. A question where a hidden ticket came through does not count.</summary>
    internal static Dictionary<string, object?> Totals(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        string Verdict(Dictionary<string, object?> row) => (string)row["verdict"]!;
        var counted = rows.Where(row => Verdict(row) != Void).ToList();
        var known = counted.Where(row => row["avecPrecedent"] is true).ToList();
        return new(StringComparer.Ordinal)
        {
            ["questions"] = rows.Count, ["comptees"] = counted.Count, ["note"] = counted.Count == 0 ? null : Math.Round(counted.Sum(row => Points(Verdict(row))) * 100 / counted.Count),
            ["verdicts"] = Verdicts.ToDictionary(verdict => verdict, verdict => rows.Count(row => Verdict(row) == verdict), StringComparer.Ordinal),
            ["causes"] = Causes.ToDictionary(cause => cause, cause => counted.Count(row => (string)row["cause"]! == cause), StringComparer.Ordinal),
            ["avecPrecedent"] = known.Count, ["precedentTrouve"] = known.Count(row => row["rang"] is int and > 0), ["precedentEnTete"] = known.Count(row => row["rang"] is int and > 0 and <= 3)
        };
    }

    private static readonly Dictionary<string, string> Said = new(StringComparer.Ordinal)
    {
        [Found] = "Solution retrouvée", [Partial] = "Solution en partie retrouvée", [Honest] = "Rien de connu, et l’assistant le dit", [Missed] = "Solution connue, pas retrouvée",
        [Other] = "Autre solution que celle qui a marché, à relire", [Void] = "Question annulée : un ticket caché est passé",
        [NoPrecedent] = "aucun ticket plus ancien ne donnait la solution", [NotFound] = "la recherche n’a pas proposé le bon ticket", [NotRead] = "le bon ticket était proposé, il n’a pas été lu",
        [NotKept] = "le bon ticket a été lu, la réponse ne l’utilise pas", [Rejected] = "la réponse écrite a été refusée par les contrôles", [Late] = "le temps prévu était écoulé", [Error] = "l’assistant a échoué"
    };

    /// <summary>The section of the readable report. It only repeats figures of <see cref="Totals"/>.</summary>
    internal static string Markdown(Dictionary<string, object?> totals)
    {
        var text = new StringBuilder("\n## Examen sur des tickets résolus\n\nChaque question vient d’un vrai ticket résolu. Ce ticket, ses copies et tous les tickets plus récents sont cachés à l’assistant.\n\n");
        text.Append(CultureInfo.InvariantCulture, $"- **Note** : {totals["note"] ?? "—"} sur 100, {totals["comptees"]} questions comptées sur {totals["questions"]}\n");
        text.Append(CultureInfo.InvariantCulture, $"- **Bon ticket proposé par la recherche** : {totals["precedentTrouve"]} sur {totals["avecPrecedent"]}, dont {totals["precedentEnTete"]} parmi les trois premiers\n\n| Résultat | Questions |\n| :--- | ---: |\n");
        foreach (var (verdict, count) in (Dictionary<string, int>)totals["verdicts"]!) text.Append(CultureInfo.InvariantCulture, $"| {Said[verdict]} | {count} |\n");
        text.Append("\n| Où la réponse s’est perdue | Questions |\n| :--- | ---: |\n");
        foreach (var (cause, count) in (Dictionary<string, int>)totals["causes"]!) if (count > 0) text.Append(CultureInfo.InvariantCulture, $"| {Said[cause]} | {count} |\n");
        return text.ToString();
    }
}

public sealed partial class TicketLibraryStore
{
    /// <summary>The solved tickets of an installation that document what was done, and the words of their remedies without the closing habits of the house.</summary>
    internal async Task<RelaisExamLibrary> RelaisExamLibraryAsync(string installation, CancellationToken ct)
    {
        var tickets = await RelaisBenchHistoryAsync(installation, ct).ConfigureAwait(false);
        var habits = (await RelaisClosuresAsync(installation, ct).ConfigureAwait(false)).Lexicon;
        var rows = tickets.Select(ticket => new RelaisExamRow(ObjectIdentity.Key(installation, "Ticket", ticket.Id), ticket.Id, ticket.Title, ticket.Category.Trim())).ToList();
        return await Run(c => Interruptible(c, ct, () => new RelaisExamLibrary(rows, ReadSolutionTexts(c, installation, ct)
            .Select(row => (row.Ticket, TicketLibraryResolutionService.RelaisContentWords(row.Text).Where(word => !habits.Contains(word)).ToArray())))), ct).ConfigureAwait(false);
    }

    /// <summary>What the requester of one ticket described, and what solved it.</summary>
    internal async Task<(string Problem, string Remedy)> RelaisExamTextsAsync(string key, CancellationToken ct) =>
        await GetAsync(key, ct).ConfigureAwait(false) is not { } document ? ("", "")
            : (RelaisTicketView.Description(document), string.Join('\n', TicketLibrarySearch.Chunks(document, false).Where(part => part.IsSolution).Select(part => part.Excerpt)));
}
