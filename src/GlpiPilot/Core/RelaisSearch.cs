using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>One documented solution among the kept tickets: the ticket it is read from, others that record the same text, and whether the
/// ticket holds what the message names exactly.</summary>
internal sealed record RelaisCase(RelaisTicketView Ticket, List<RelaisTicketView> Also, bool Precise = false, float? Score = null);

/// <summary>The keys a search found, the closest first, how close each is by its meaning, up to 1, and those of the tickets that hold what
/// the message names exactly.</summary>
internal sealed record RelaisRanking(IReadOnlyList<string> Keys, IReadOnlyDictionary<string, double> Meaning, IReadOnlyList<string> Precise)
{
    /// <summary>The tickets that the memory leaves out of this question.</summary>
    internal IReadOnlyCollection<string> Left { get; init; } = [];
    /// <summary>The tickets that the words, then the meaning, place first.</summary>
    internal IReadOnlyList<string> Leading { get; init; } = [];
    internal IReadOnlyList<string> ToConfirm { get; init; } = [];
    internal string OperatorQuestion { get; init; } = "";
    /// <summary>The memory that explains the words of the house in the question.</summary>
    internal RelaisRecall? Recall { get; init; }
    internal double? Closeness(string key) => Meaning.TryGetValue(key, out var closeness) ? closeness : null;
    /// <summary>How close the closest ticket of all is.</summary>
    internal double Closest { get; } = Meaning.Values.DefaultIfEmpty().Max();
    /// <summary>Whether a ticket is close enough by its meaning to be read. One whose vector is not known yet is.</summary>
    internal bool Reads(double? closeness, bool failed) =>
        !(closeness < (failed ? Math.Max(RelaisThresholds.TicketAgain, Closest - RelaisThresholds.BehindClosest) : RelaisThresholds.Ticket));
}

/// <summary>Which solved tickets answer a message: those that share its words and those that share its meaning, merged by their ranks.</summary>
internal static class RelaisSearch
{
    // What the reranker reads: the title of a ticket and the text of its best solution, and the question. Cut as the passages of a
    // document are, so that no passage is longer than what the engine reads; the search of documents cuts its question the same way.
    internal const int RankedCharacters = 1200, RankedQuestion = 4096, RankConstant = 10;

    /// <summary>Only the rank in each list counts: scores of words and of meaning do not compare. Equal ranks keep the order of the words.
    /// The first keys of what the previous answer was drawn from count for more, and so do those that worked for such a question.</summary>
    internal static List<string> Fuse(IReadOnlyList<string> words, IReadOnlyList<string> meaning, IReadOnlyList<string>? cited = null, IReadOnlyList<string>? worked = null, string query = "")
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var order = new List<string>();
        void Add(IReadOnlyList<string> ranking, double weight)
        {
            for (int rank = 0; rank < Math.Min(ranking.Count, RelaisThresholds.Depth); rank++)
            {
                if (!scores.TryGetValue(ranking[rank], out var score)) order.Add(ranking[rank]);
                scores[ranking[rank]] = score + weight / (RelaisThresholds.MergeConstant + rank);
            }
        }
        if (cited is not null) Add(cited.Take(RelaisThresholds.Continued).ToList(), RelaisThresholds.ContinuedWeight);
        if (worked is not null) Add(worked, RelaisMemoryThresholds.WorkedWeight);
        bool trial = RelaisTurnFacts.Current?.Trial == "adaptive" && query.Length > 0;
        bool code = trial && RelaisMessage.Distinctive(query).Any(t => t.Code);
        Add(words, RelaisThresholds.WordsWeight * (code ? 1.5 : 1));
        Add(meaning, RelaisThresholds.MeaningWeight * (trial && !code ? 1.5 : 1));
        return order.OrderByDescending(key => scores[key]).ToList();
    }

    // A code, a file or its extension, a model, a version: neither an hour nor a rank.
    private static readonly Regex Precise = new(@"(?<!\w)(?!\d{1,2}(?:h\d{0,2}|er|[eè]me|[eè]re|e)\b)(?:\.[a-z]{2,5}|0x[0-9a-f]{4,}|-?\d+(?:[.,/_-]\d+)+[.-]*(?![\w.-]|[,/]\d)|[\w-]*\d[\w.-]*|[a-z]{2,}[\w-]*_[\w-]+|\w+\.(?:msc|exe|xml|ini|dll|cpl))(?!\w)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What a message names exactly, as the full text is asked for it: its parts in a row, the last one whole or begun, except an
    /// extension or a numeric value.</summary>
    internal static IReadOnlyList<string> PreciseQueries(string message) => PreciseValues(message).Distinct(StringComparer.Ordinal).Take(4).Select(PreciseQuery).ToList();

    private static IEnumerable<string> PreciseValues(string text) => Precise.Matches(text).Select(m => m.Value.TrimEnd('.', '-').ToLowerInvariant())
        .Where(value => value.Length >= RelaisThresholds.PreciseCharacters);

    private static string PreciseQuery(string value) => "\"" + string.Join(' ', Regex.Matches(value, @"[\p{L}\p{N}]+").Select(m => m.Value))
        + (value[0] == '.' || !value.Any(char.IsLetter) ? "\"" : "\"*");

    // FTS splits punctuation: decimals, dates and addresses must match as complete original values.
    private static bool HoldsNumeric(TicketLibraryDocument document, string value, bool publicOnly) => TicketLibrarySearch.Chunks(document)
        .Where(part => !publicOnly || part.IsPublicSolution).GroupBy(part => (part.Section, part.SectionKey, part.Row, part.IsSolution))
        .Any(parts => PreciseValues(string.Concat(parts.Select(part => part.Excerpt))).Contains(value, StringComparer.Ordinal));

    /// <summary>The solved tickets closest to a message: by the words searched, by its vector when there is one, and those that hold what
    /// the message names exactly. The memory widens, raises and leaves out.</summary>
    internal static async Task<RelaisRanking> RankAsync(TicketLibraryStore store, string installation, string words, byte[]? vector, bool publicOnly, CancellationToken ct,
        IReadOnlyList<string>? cited = null, string message = "", RelaisRecall? recall = null, RelaisMeaningRun? meaningRun = null)
    {
        var match = RelaisRecall.Match(recall, TicketLibraryResolutionService.RelaisFts(publicOnly ? words : await store.RelaisSpelledAsync(words, ct).ConfigureAwait(false)));
        var lexical = match.Length == 0 ? [] : await store.RelaisCandidateKeysAsync(installation, match, ct, publicOnly, RelaisThresholds.Depth).ConfigureAwait(false);
        var meaning = vector is null ? [] : await store.RelaisClosestAsync(installation, RelaisVectors.Model, vector, ct, publicOnly).ConfigureAwait(false);
        if (vector is not null) meaningRun?.Tickets(meaning.Select(item => item.Key));
        var keys = Fuse(lexical, meaning.Select(m => m.Key).ToList(), cited, recall?.Worked.Where(RelaisAnswer.IsTicket).ToList(), words);
        var precise = new HashSet<string>(StringComparer.Ordinal);
        if (!publicOnly)
        {
            var named = RelaisAttribution.ReferencedIds(message).Select(id => ObjectIdentity.Key(installation, "Ticket", id)).ToList();
            if (named.Count > 0)
                precise.UnionWith((await store.RelaisTicketsAsync(installation, named, ct).ConfigureAwait(false)).Select(t => t.Document.Key));
        }
        foreach (var value in PreciseValues(message).Distinct(StringComparer.Ordinal).Take(4))
        {
            var holders = await store.RelaisCandidateKeysAsync(installation, PreciseQuery(value), ct, publicOnly, RelaisThresholds.PreciseTickets + 1).ConfigureAwait(false);
            if (holders.Count > RelaisThresholds.PreciseTickets) continue;
            if (value.Any(char.IsLetter)) precise.UnionWith(holders);
            else precise.UnionWith((await store.RelaisTicketsAsync(installation, holders, ct).ConfigureAwait(false))
                .Where(ticket => HoldsNumeric(ticket.Document, value, publicOnly)).Select(ticket => ticket.Document.Key));
        }
        var ranking = new RelaisRanking(keys, meaning.ToDictionary(m => m.Key, m => m.Closeness, StringComparer.Ordinal), keys.Where(precise.Contains).Union(precise).ToList())
            { OperatorQuestion = message, Recall = recall, Leading = lexical.Take(1).Union(meaning.Take(1).Select(m => m.Key)).ToList(),
                ToConfirm = meaning.Take(2).Select(m => m.Key).Union(lexical.Take(1)).ToList() };
        RelaisJournal.Note("recherche", () => new { ou = "solutions", mots = words, parMots = lexical.Take(RelaisJournal.Listed),
            parSens = meaning.Take(RelaisJournal.Listed).Select(m => new { cle = m.Key, proximite = Math.Round(m.Closeness, 3) }), exacts = ranking.Precise });
        return recall is not { Failed.Count: > 0 } ? ranking : ranking with
        {
            Keys = keys.Where(key => !recall.Failed.Contains(key)).ToList(), Precise = ranking.Precise.Where(key => !recall.Failed.Contains(key)).ToList(), Left = recall.Failed.Where(RelaisAnswer.IsTicket).ToList(),
            Leading = ranking.Leading.Where(key => !recall.Failed.Contains(key)).ToList()
        };
    }

    /// <summary>What is read for a message: first the tickets that hold what it names exactly, then those close enough by their meaning, in
    /// the order of the ranking. After a failure, what did not help is left out with all that says the same. The reranker, when there is
    /// one, orders only what follows those: it never moves them and never drops them.</summary>
    internal static async Task<List<RelaisCase>> ReadAsync(TicketLibraryStore store, string installation, RelaisRanking ranking, string question,
        IReadOnlyCollection<string>? failed, bool publicOnly, CancellationToken ct,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null, List<RelaisCase>? discarded = null, string? asked = null)
    {
        var left = (failed?.Where(RelaisAnswer.IsTicket) ?? []).Union(ranking.Left).ToList();
        bool Close(string key) => ranking.Reads(ranking.Closeness(key), failed is not null);
        var named = publicOnly ? [] : RelaisAttribution.ReferencedIds(ranking.OperatorQuestion);
        var precise = ranking.Precise.Where(key => failed is null || Close(key)).ToList();
        if (precise.Count > 0)
            precise = (await CasesAsync(store, installation, left.Union(precise).ToList(), question, RelaisThresholds.PreciseRead, publicOnly, ct, left, named).ConfigureAwait(false))
                .Select(c => c.Ticket.Document.Key).ToList();
        var candidates = left.Union(precise).Union(ranking.Keys.Where(Close)).ToList();
        var heads = precise.ToHashSet(StringComparer.Ordinal);
        var protectedHeads = new HashSet<string>(heads, StringComparer.Ordinal);
        if (failed is null && RelaisAttribution.NeedsWiderRead(ranking.OperatorQuestion))
        {
            // Before truncating to three answers, check actual passages for the object and its qualifying detail.
            var pool = await CasesAsync(store, installation, left.Union(ranking.Precise).Union(ranking.Keys.Take(RelaisThresholds.Depth)).ToList(),
                question, RelaisThresholds.RerankTickets * 2, publicOnly, ct, left, named).ConfigureAwait(false);
            var members = pool.SelectMany(c => c.Also.Prepend(c.Ticket)).Select(t => RelaisAttributionItem.Of(t, publicOnly)).ToList();
            var choice = RelaisAttribution.Choose(ranking.OperatorQuestion, [], members, ranking.Recall);
            if (choice.Grounded)
            {
                var matching = choice.Evidence.Select(i => members[i].Key).Take(RelaisThresholds.Tickets).ToList();
                candidates = left.Union(precise).Union(matching).Union(candidates).ToList();
                protectedHeads.UnionWith(matching);
            }
        }
        var ranked = rank is null ? null : await RankedAsync(store, installation, candidates, question, publicOnly, ct, left, protectedHeads, named, rank, discarded, asked).ConfigureAwait(false);
        var cases = ranked ?? await CasesAsync(store, installation, candidates, question, RelaisThresholds.Tickets, publicOnly, ct, left, named, confirming: discarded is not null).ConfigureAwait(false);
        return cases.Select(c => c with { Precise = heads.Contains(c.Ticket.Document.Key) }).ToList();
    }

    /// <summary>The reading a reranker gives: a wider pool of the same candidates, read and left out the same way, ordered by its score
    /// with the order of the search breaking a tie (« asked », for a model that then reads each ticket: both orders merged), and the tickets that hold what the message names exactly kept first.
    /// A single passage can still receive a relevance score. Null preserves search order on failure.</summary>
    private static async Task<List<RelaisCase>?> RankedAsync(TicketLibraryStore store, string installation, IReadOnlyList<string> candidates, string question,
        bool publicOnly, CancellationToken ct, IReadOnlyCollection<string> left, HashSet<string> heads, IReadOnlyList<string> named,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>> rank, List<RelaisCase>? discarded, string? asked)
    {
        var pool = await CasesAsync(store, installation, candidates, question, RelaisThresholds.RerankTickets, publicOnly, ct, left, named, confirming: discarded is not null).ConfigureAwait(false);
        if (pool.Count == 0) return pool;
        float[]? scores;
        try
        {
            scores = await rank(RelaisVectors.Cut(asked ?? question, RankedQuestion),
                pool.Select(found => RelaisVectors.Cut(publicOnly ? found.Ticket.Excerpt : Ranked(found.Ticket, asked is not null), RankedCharacters)).ToList(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
        if (scores is null || scores.Length != pool.Count || scores.Any(score => !float.IsFinite(score))) return null;
        var scored = pool.Select((found, index) => found with { Score = scores[index] }).ToList();
        var kept = scored.Where(found => heads.Contains(found.Ticket.Document.Key)).Take(RelaisThresholds.Tickets).ToList();
        var rest = scored.Where(found => !heads.Contains(found.Ticket.Document.Key)).ToList();
        var ordered = rest.OrderByDescending(found => found.Score).ToList();
        if (asked is not null)
        {
            // Each order corrects the other: alone, the reranker moves down a ticket worded unlike the question that its meaning places first.
            var searched = rest.Select((found, index) => (found.Ticket.Document.Key, index)).ToDictionary(x => x.Key, x => x.index, StringComparer.Ordinal);
            ordered = ordered.Select((found, place) => (Found: found, Order: searched[found.Ticket.Document.Key], Place: place))
                .OrderByDescending(x => 1d / (RankConstant + x.Order) + 1d / (RankConstant + x.Place)).ThenBy(x => x.Order).Select(x => x.Found).ToList();
        }
        if (!publicOnly)
            RelaisJournal.Note("classement", () => new { ou = "solutions", tickets = kept.Concat(ordered).Select(item => new { cle = item.Ticket.Document.Key, titre = item.Ticket.Document.Seed.Title, score = Math.Round(item.Score!.Value, 2) }) });
        var take = Math.Max(0, RelaisThresholds.Tickets - kept.Count);
        discarded?.AddRange(ordered.Skip(take));
        return kept.Concat(ordered.Take(take)).ToList();
    }

    // With its problem, a ticket is recognised by what the question describes; its solution alone often speaks of something else.
    private static string Ranked(RelaisTicketView ticket, bool described) => ticket.Document.Seed.Title + "\n"
        + (described && RelaisTicketView.Description(ticket.Document) is { Length: > 0 } problem ? RelaisVectors.Cut(problem, RankedCharacters / 2) + "\n" : "") + ticket.Excerpt;

    // Each problem needs its own reading, even when several tickets record the same solution.
    internal static async Task<List<RelaisCase>> CandidatesAsync(TicketLibraryStore store, string installation, RelaisRanking ranking, string question,
        IReadOnlyCollection<string>? failed, List<RelaisCase> cases, List<RelaisCase> discarded, CancellationToken ct)
    {
        static IEnumerable<RelaisCase> Tickets(IEnumerable<RelaisCase> groups) => groups.SelectMany(group =>
            group.Also.Select(ticket => new RelaisCase(ticket, [])).Prepend(group with { Also = [] }));
        var candidates = Tickets(cases).Take(RelaisTurnFacts.Candidates).ToList();
        List<RelaisCase> Measured()
        {
            RelaisTurnFacts.Current?.CandidateTickets(candidates.Select(c => c.Ticket.Document.Seed.Ticket.Id), true);
            RelaisTurnFacts.Current?.Instrument("solutions", candidates.Count);
            return candidates;
        }
        if (candidates.Count == RelaisTurnFacts.Candidates) return Measured();
        var left = (failed?.Where(RelaisAnswer.IsTicket) ?? []).Union(ranking.Left).ToList();
        var extra = ranking.ToConfirm.Except(left).Except(candidates.Select(c => c.Ticket.Document.Key)).ToList();
        var pool = Tickets(discarded).ToDictionary(c => c.Ticket.Document.Key);
        var missing = extra.Except(pool.Keys).ToList();
        if (missing.Count > 0)
        {
            var more = await CasesAsync(store, installation, left.Concat(missing).ToList(), question, missing.Count, false, ct, left, confirming: true).ConfigureAwait(false);
            foreach (var item in Tickets(more)) pool.Add(item.Ticket.Document.Key, item);
        }
        candidates.AddRange(extra.Where(pool.ContainsKey).Take(RelaisTurnFacts.Candidates - candidates.Count).Select(key => pool[key]));
        return Measured();
    }

    internal static List<RelaisCase> Group(IEnumerable<RelaisCase> tickets)
    {
        var cases = new List<RelaisCase>();
        foreach (var ticket in tickets)
        {
            var same = SolutionKey(ticket.Ticket);
            var found = same is null ? null : cases.Find(c => string.Equals(SolutionKey(c.Ticket), same, StringComparison.OrdinalIgnoreCase));
            if (found is null) cases.Add(ticket with { Also = [] });
            else found.Also.Add(ticket.Ticket);
        }
        return cases;
    }

    /// <summary>The first documented solutions of a ranking, each read from the passage that speaks most of the question. Tickets that
    /// record the same solution make one case; those to leave out, and those that say the same, make none.</summary>
    internal static async Task<List<RelaisCase>> CasesAsync(TicketLibraryStore store, string installation, IReadOnlyList<string> ranking, string question,
        int keep, bool publicOnly, CancellationToken ct, IReadOnlyCollection<string>? leave = null, IReadOnlyList<string>? named = null, bool confirming = false)
    {
        var closures = await store.RelaisClosuresAsync(installation, ct).ConfigureAwait(false);
        var terms = TicketLibraryResolutionService.RelaisContentWords(question).ToHashSet(StringComparer.Ordinal);
        var procedure = RelaisAdministrativeClosure.RequestsProcedure(question);
        var asksOutcome = RelaisAttribution.AsksForRecordedOutcome(question);
        var cases = new List<RelaisCase>();
        var known = new Dictionary<string, RelaisCase?>(StringComparer.OrdinalIgnoreCase);
        foreach (var keys in ranking.Chunk(12))
        {
            foreach (var (document, solutions) in await store.RelaisTicketsAsync(installation, keys, ct).ConfigureAwait(false))
            {
                // Recognition may inspect the original closure. Only an explicit history request may cite it.
                var history = !procedure && named?.Contains(document.Seed.Ticket.Id) == true;
                var view = RelaisTicketView.Read(document, solutions, closures, publicOnly, confirming || history);
                // The solution that speaks most of the question, then the one that says most.
                view.Best = view.Solutions.Where(s => s.Documented || s.Citation.IsAdministrativeClosure || named?.Contains(document.Seed.Ticket.Id) == true
                    && s.Parts.Any(p => RelaisAttribution.RecordedOperation(p.Excerpt) || asksOutcome && RelaisAttribution.RecordedOutcome(p.Excerpt)))
                    .OrderBy(s => !history && s.Citation.IsAdministrativeClosure)
                    .ThenBy(s => s.Citation.ResolutionOrigin is not null)
                    .ThenByDescending(s => s.Words.Count(terms.Contains)).ThenByDescending(s => s.Actions).FirstOrDefault();
                if (view.Best is null) continue;
                var same = SolutionKey(view);
                if (same is not null && known.TryGetValue(same, out var found))
                {
                    if (found is null) continue;
                    found.Also.Add(view);
                }
                else
                {
                    if (leave is not null && leave.Contains(document.Key)) { if (same is not null) known[same] = null; continue; }
                    if (cases.Count == keep) continue;
                    var added = new RelaisCase(view, []);
                    if (same is not null) known[same] = added;
                    cases.Add(added);
                }
                (view.Cited, view.Excerpt) = TicketLibraryRelaisAssistant.Window(view.Best, terms);
            }
            if (cases.Count == keep) break;
        }
        return cases;
    }

    // The full source row remains available even when its indexed fragments were capped.
    private static string? SolutionKey(RelaisTicketView view) => SolutionText(view) is { } text ? Regex.Replace(text, @"\s+", " ").Trim() : null;

    internal static string? SolutionText(RelaisTicketView view)
    {
        var citation = view.Best!.Citation;
        var sections = view.Document.Detail?.Sections.Where(s => s.Kind == "timeline" && s.Name == citation.Section
            && s.TabKey == citation.SectionKey && citation.Row >= 0 && citation.Row < s.Data.Rows.Count).ToList();
        if (sections is not { Count: 1 }) return null;
        var row = sections[0].Data.Rows[citation.Row];
        return row.Length > 3 && row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase) ? row[3] : null;
    }
}
