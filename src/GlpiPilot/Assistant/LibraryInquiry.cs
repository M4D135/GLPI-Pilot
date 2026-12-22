using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>Finds how a problem was settled before. Words, meaning and exact codes each propose tickets; their ranks are merged; the
/// tickets are opened, and those settled the same way become one remedy. Nothing is thrown away because it is unlike the question: it is
/// placed further down. Only the rights of the person hide a ticket.</summary>
internal static class LibraryInquiry
{
    /// <summary>How far each list is read, how many settled tickets are opened, and how many remedies the reranker reads.</summary>
    internal const int Depth = 60, Opened = 24, Ranked = 16;
    // The constant of each merge, and what each list is worth in it.
    private const int MergeConstant = 20, RankConstant = 10, ExactHolders = 5;
    private const double WordsWeight = .7, MeaningWeight = 1, ProblemWeight = .8, ExactWeight = 1.5;
    // Two remedies that share this part of their words are the same one.
    internal const double Same = .8;
    private const int SearchedCharacters = 2000, RankedProblem = 600, RankedRemedy = 500;
    /// <summary>The note of the reranker from which this computer knows enough, and the number of remedies that is enough without it.</summary>
    internal const float Confident = 0f;
    private const int Several = 3, MostGuides = 2;

    internal static async Task<Findings> SearchAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        var searched = RelaisVectors.Cut(question.Searched, SearchedCharacters);
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var order = new List<string>();
        void Add(IEnumerable<string> keys, double weight)
        {
            var rank = 0;
            foreach (var key in keys.Take(Depth))
            {
                if (!scores.TryGetValue(key, out var score)) order.Add(key);
                scores[key] = score + weight / (MergeConstant + rank++);
            }
        }

        var match = TicketLibraryResolutionService.RelaisFts(searched);
        var byWords = match.Length == 0 ? [] : await store.RelaisCandidateKeysAsync(question.Installation, match, ct, question.PublishedOnly, Depth).ConfigureAwait(false);
        Add(byWords, WordsWeight);
        var vector = tools.Vector is null ? null : await tools.Vector(searched, ct).ConfigureAwait(false);
        List<string> byMeaning = [], byProblem = [], exact = [];
        if (vector is not null)
        {
            var close = await store.RelaisClosestAsync(question.Installation, RelaisVectors.Model, vector, ct, question.PublishedOnly).ConfigureAwait(false);
            tools.Meaning.Tickets(close.Select(item => item.Key));
            byMeaning = close.Take(Depth).Select(item => item.Key).ToList();
            // What the requester described is compared alone too: a remedy speaks of the cause, and a question of the symptom.
            if (!question.PublishedOnly)
                byProblem = await store.RelaisClosestDescriptionsAsync(question.Installation, RelaisVectors.Model, vector, [5, 6], Depth, ct).ConfigureAwait(false);
        }
        Add(byMeaning, MeaningWeight);
        Add(byProblem, ProblemWeight);
        foreach (var code in RelaisSearch.PreciseQueries(searched))
        {
            var holders = await store.RelaisCandidateKeysAsync(question.Installation, code, ct, question.PublishedOnly, ExactHolders + 1).ConfigureAwait(false);
            if (holders.Count <= ExactHolders) exact.AddRange(holders);
        }
        Add(exact.Distinct(StringComparer.Ordinal), ExactWeight);
        // A stable sort: equal scores keep the order in which they were proposed.
        var keys = order.OrderByDescending(key => scores[key]).ToList();

        var closures = await store.RelaisClosuresAsync(question.Installation, ct).ConfigureAwait(false);
        var cases = new List<SolvedCase>();
        var silent = new List<RelaisTicketMention>();
        var opened = 0;
        void Open(TicketLibraryDocument document, IReadOnlyList<TicketLibraryCitation> solutions, List<SolvedCase> into)
        {
            opened++;
            if (Read(document, solutions, closures, question.PublishedOnly) is { } solved) into.Add(solved);
            else if (!question.PublishedOnly) silent.Add(new(document.Key, document.Seed.Ticket, document.Seed.Title, document.Seed.LastModifiedAt));
        }
        foreach (var part in keys.Chunk(12))
        {
            foreach (var (document, solutions) in await store.RelaisTicketsAsync(question.Installation, part, ct).ConfigureAwait(false)) Open(document, solutions, cases);
            if (cases.Count >= Opened) break;
        }
        cases = cases.Take(Opened).ToList();
        var remedies = await OrderAsync(Group(cases), question, tools, ct).ConfigureAwait(false);
        tools.Note?.Invoke("recherche", () => new { ou = "tickets", parMots = byWords.Take(10), parSens = byMeaning.Take(10), parProbleme = byProblem.Take(10), exacts = exact, ouverts = opened, remedes = remedies.Count, sansRemede = silent.Count });

        // What this computer holds may be old, or miss this problem: GLPI is asked when nothing here is close enough.
        int live = 0; var unreachable = false;
        if (tools.Elsewhere is not null && !question.PublishedOnly && !Enough(remedies))
        {
            tools.Progress?.Invoke(remedies.Count == 0 ? "Rien de sûr sur ce poste : je cherche dans GLPI" : "Je cherche aussi dans GLPI");
            try
            {
                var fresh = new List<SolvedCase>();
                foreach (var document in await tools.Elsewhere(question, keys.Concat(question.Tried).ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false))
                {
                    live++;
                    Open(document, TicketLibrarySearch.Chunks(document).Where(part => part.IsSolution || part.IsAdministrativeClosure).ToList(), fresh);
                }
                // A ticket just read stands before the same one kept here.
                if (fresh.Count > 0) remedies = await OrderAsync(Group(fresh.Concat(cases).DistinctBy(item => item.Key)), question, tools, ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { unreachable = true; }
            tools.Note?.Invoke("recherche", () => new { ou = "glpi", lus = live, remedes = remedies.Count, echec = unreachable });
        }
        tools.Retained?.Invoke(remedies.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(item => item.Id));

        var guides = new List<Guide>();
        if (tools.Published is not null)
        {
            tools.Progress?.Invoke("Je cherche dans l’aide publiée");
            try { guides.AddRange((await tools.Published(question, ct).ConfigureAwait(false)).Take(MostGuides)); }
            catch (Exception) when (!ct.IsCancellationRequested) { unreachable = true; }
            tools.Note?.Invoke("recherche", () => new { ou = "aide publiée", trouves = guides.Select(guide => guide.Title), echec = unreachable });
        }
        if (guides.Count < MostGuides && tools.Sheets.Count > 0)
            guides.AddRange((await RelaisSheets.RankAsync(store, tools.Sheets, searched, vector, ct, null, tools.Meaning).ConfigureAwait(false))
                .Where(item => item.Closeness is null or >= RelaisThresholds.Sheet).Take(MostGuides - guides.Count).Select(item => Guide.Of(item.Sheet)));
        return new(remedies, guides, silent, opened) { Live = live, Unreachable = unreachable };
    }

    /// <summary>The reranker is confident in one of them; without a reranker, there are several to compare.</summary>
    private static bool Enough(IReadOnlyList<KnownRemedy> remedies) => remedies.Any(remedy => remedy.Score is not null) ? remedies.Any(remedy => remedy.Score >= Confident) : remedies.Count >= Several;

    /// <summary>How a ticket was settled, in the words of the ticket. Null when it does not say.</summary>
    internal static SolvedCase? Read(TicketLibraryDocument document, IReadOnlyList<TicketLibraryCitation> solutions, RelaisClosures closures, bool publishedOnly)
    {
        var view = RelaisTicketView.Read(document, solutions, closures, publishedOnly);
        // A ticket reopened after a refused solution holds several: the last one is the one that held.
        var written = view.Solutions.Where(row => row.Documented && row.Citation.IsSolution).Select(row => (Row: row, Text: Text(document, row), At: Date(document, row.Citation)))
            .Where(item => item.Text.Length > 0).OrderBy(item => item.At ?? DateTime.MinValue).ToList();
        var problem = publishedOnly ? "" : RelaisExam.Told(RelaisTicketView.Description(document)).Trim();
        SolvedCase Case(string remedy, RemedyProof proof, string section) => new(document, problem, remedy, proof, section,
            TicketLibraryResolutionService.RelaisContentWords(remedy).Where(word => !closures.Lexicon.Contains(word)).ToHashSet(StringComparer.Ordinal));
        if (written.Count > 0) return Case(written[^1].Text, RemedyProof.Solution, "Solution") with { Citation = written[^1].Row.Citation };
        return publishedOnly || Done(document) is not { } done ? null : Case(done.Text, RemedyProof.FollowUp, done.Section);
    }

    // Many technicians write « Résolu » as the solution, and what they did in the follow-up just before. An intention, a question or an
    // attempt that failed is not what was done, and what GLPI keeps private is never repeated.
    private static (string Text, string Section)? Done(TicketLibraryDocument document)
    {
        (string Text, string Section, DateTime? At)? last = null;
        foreach (var section in document.Detail?.Sections.Where(section => section.Kind == "timeline") ?? [])
            foreach (var row in section.Data.Rows)
            {
                if (row.Length <= 3 || row[0] is not ("Suivi" or "Tâche") || TicketLibrarySearch.IsWithheld(row) || !RelaisHistoryProof.Completed(row[3])) continue;
                DateTime? at = TicketReadingService.TryDate(row[1], out var date) ? date : null;
                if (last is null || at is null || last.Value.At is null || at >= last.Value.At) last = (row[3].Trim(), row[0], at);
            }
        return last is { } found ? (found.Text, found.Section) : null;
    }

    private static string Text(TicketLibraryDocument document, RelaisSolutionRow row) =>
        (TicketLibrarySearch.TimelineRow(document, row.Citation) is { Length: > 3 } line ? line[3] : string.Concat(row.Parts.Select(part => part.Excerpt))).Trim();

    private static DateTime? Date(TicketLibraryDocument document, TicketLibraryCitation citation) =>
        TicketLibrarySearch.TimelineRow(document, citation) is { Length: > 1 } line && TicketReadingService.TryDate(line[1], out var date) ? date : null;

    /// <summary>The tickets settled the same way make one remedy, told by the closest of them.</summary>
    internal static List<KnownRemedy> Group(IEnumerable<SolvedCase> cases)
    {
        var remedies = new List<(SolvedCase Case, List<SolvedCase> Also)>();
        foreach (var solved in cases)
        {
            var known = remedies.FindIndex(remedy => Alike(remedy.Case.Words, solved.Words));
            if (known >= 0) remedies[known].Also.Add(solved);
            else remedies.Add((solved, []));
        }
        return remedies.Select(remedy => new KnownRemedy(remedy.Case, remedy.Also)).ToList();
    }

    private static bool Alike(IReadOnlySet<string> one, IReadOnlySet<string> other)
    {
        var shared = one.Count(other.Contains);
        return shared > 0 && shared >= Same * (one.Count + other.Count - shared);
    }

    /// <summary>What worked for such a question comes first, what the person says to have tried comes last, whatever their notes. A remedy that was
    /// proposed here and did not help goes away with every ticket that tells it.</summary>
    private static async Task<List<KnownRemedy>> OrderAsync(List<KnownRemedy> remedies, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        bool Told(KnownRemedy remedy, IReadOnlyCollection<string> keys) => keys.Count > 0 && remedy.Also.Prepend(remedy.Case).Any(item => keys.Contains(item.Key));
        remedies = await JudgedAsync(remedies.Where(remedy => !Told(remedy, question.Tried)).ToList(), question, tools, ct).ConfigureAwait(false);
        var attempts = new Attempts(question.Searched);
        return remedies.OrderBy(remedy => attempts.Covers(remedy.Case.Remedy) ? 2 : Told(remedy, question.Worked) ? 0 : 1).ToList();
    }

    /// <summary>The order of the search and the order of the reranker correct each other. Without the reranker, the first one stays.</summary>
    private static async Task<List<KnownRemedy>> JudgedAsync(List<KnownRemedy> remedies, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        if (tools.Rank is null || remedies.Count == 0) return remedies;
        var pool = remedies.Take(Ranked).ToList();
        float[]? scores;
        try
        {
            scores = await tools.Rank(RelaisVectors.Cut(question.Searched, SearchedCharacters), pool.Select(remedy => Passage(remedy.Case, question.PublishedOnly)).ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return remedies; }
        if (scores is null || scores.Length != pool.Count || scores.Any(score => !float.IsFinite(score))) return remedies;
        var places = Enumerable.Range(0, pool.Count).OrderByDescending(index => scores[index]).Select((index, place) => (index, place)).ToDictionary(item => item.index, item => item.place);
        var ordered = Enumerable.Range(0, pool.Count).OrderByDescending(index => 1d / (RankConstant + index) + 1d / (RankConstant + places[index]))
            .Select(index => pool[index] with { Score = scores[index] }).ToList();
        tools.Note?.Invoke("classement", () => new { ou = "remedes", tickets = ordered.Select(remedy => new { id = remedy.Case.Id, titre = remedy.Case.Title, fois = remedy.Times, score = Math.Round(remedy.Score!.Value, 2) }) });
        return [.. ordered, .. remedies.Skip(Ranked)];
    }

    private static string Passage(SolvedCase item, bool publishedOnly) => publishedOnly ? RelaisVectors.Cut(item.Remedy, RankedProblem + RankedRemedy)
        : item.Title + "\n" + (item.Problem.Length > 0 ? RelaisVectors.Cut(item.Problem, RankedProblem) + "\n" : "") + RelaisVectors.Cut(item.Remedy, RankedRemedy);
}
