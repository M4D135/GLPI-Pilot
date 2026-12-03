namespace GlpiPilot.Core;

/// <summary>One documented solution among the kept tickets: the ticket it is read from, and others that record the same text.</summary>
internal sealed record RelaisCase(RelaisTicketView Ticket, List<RelaisTicketView> Also);

/// <summary>The keys a search found, the closest first, and how close each is by its meaning, up to 1.</summary>
internal sealed record RelaisRanking(IReadOnlyList<string> Keys, IReadOnlyDictionary<string, double> Meaning)
{
    internal double? Closeness(string key) => Meaning.TryGetValue(key, out var closeness) ? closeness : null;
    /// <summary>The keys to read, in order: those close enough by their meaning, where it is known. After a failure, what did not help
    /// comes first, to be left out with all that says the same.</summary>
    internal List<string> After(bool failed, IReadOnlyCollection<string> said) =>
        (failed ? said : []).Concat(Keys.Where(key => RelaisAnswer.Reads(Closeness(key), failed))).Distinct().ToList();
}

/// <summary>Which solved tickets answer a message: those that share its words and those that share its meaning, merged by their ranks.</summary>
internal static class RelaisSearch
{
    /// <summary>How far each ranking is read, and the weights measured on the invented library of the checks.</summary>
    internal const int Depth = 60;
    private const int Constant = 20;
    private const double WordsWeight = 0.5, MeaningWeight = 1, ContinuedWeight = 0.7;
    private const int Continued = 2;

    /// <summary>Only the rank in each list counts: scores of words and of meaning do not compare. Equal ranks keep the order of the words.
    /// The first keys of what the previous answer was drawn from count for more.</summary>
    internal static List<string> Fuse(IReadOnlyList<string> words, IReadOnlyList<string> meaning, IReadOnlyList<string>? cited = null)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var order = new List<string>();
        void Add(IReadOnlyList<string> ranking, double weight)
        {
            for (int rank = 0; rank < Math.Min(ranking.Count, Depth); rank++)
            {
                if (!scores.TryGetValue(ranking[rank], out var score)) order.Add(ranking[rank]);
                scores[ranking[rank]] = score + weight / (Constant + rank);
            }
        }
        if (cited is not null) Add(cited.Take(Continued).ToList(), ContinuedWeight);
        Add(words, WordsWeight); Add(meaning, MeaningWeight);
        return order.OrderByDescending(key => scores[key]).ToList();
    }

    /// <summary>The solved tickets closest to a message: by its words, and by its vector when there is one.</summary>
    internal static async Task<RelaisRanking> RankAsync(TicketLibraryStore store, string installation, string words, byte[]? vector, bool publicOnly, CancellationToken ct,
        IReadOnlyList<string>? cited = null)
    {
        var match = TicketLibraryResolutionService.RelaisFts(words);
        var lexical = match.Length == 0 ? [] : await store.RelaisCandidateKeysAsync(installation, match, ct, publicOnly, Depth).ConfigureAwait(false);
        var meaning = vector is null ? [] : await store.RelaisClosestAsync(installation, RelaisVectors.Model, vector, ct, publicOnly).ConfigureAwait(false);
        return new(Fuse(lexical, meaning.Select(m => m.Key).ToList(), cited), meaning.ToDictionary(m => m.Key, m => m.Closeness, StringComparer.Ordinal));
    }

    /// <summary>The first documented solutions of a ranking, each read from the passage that speaks most of the question. Tickets that
    /// record the same solution make one case; those to leave out, and those that say the same, make none.</summary>
    internal static async Task<List<RelaisCase>> CasesAsync(TicketLibraryStore store, string installation, IReadOnlyList<string> ranking, string question,
        int keep, bool publicOnly, CancellationToken ct, IReadOnlyCollection<string>? leave = null)
    {
        var closures = await store.RelaisClosuresAsync(installation, ct).ConfigureAwait(false);
        var terms = TicketLibraryResolutionService.RelaisContentWords(question).ToHashSet(StringComparer.Ordinal);
        var cases = new List<RelaisCase>();
        var known = new Dictionary<string, RelaisCase?>(StringComparer.Ordinal);
        foreach (var keys in ranking.Chunk(12))
        {
            foreach (var (document, solutions) in await store.RelaisTicketsAsync(installation, keys, ct).ConfigureAwait(false))
            {
                var view = RelaisTicketView.Read(document, solutions, closures, publicOnly);
                // The solution that speaks most of the question, then the one that says most.
                view.Best = view.Solutions.Where(s => s.Documented).OrderByDescending(s => s.Words.Count(terms.Contains)).ThenByDescending(s => s.Actions).FirstOrDefault();
                if (view.Best is null) continue;
                var same = RelaisClosures.Key(view.Best.Words);
                if (known.TryGetValue(same, out var found)) { found?.Also.Add(view); continue; }
                if (leave is not null && leave.Contains(document.Key)) { known[same] = null; continue; }
                if (cases.Count == keep) continue;
                (view.Cited, view.Excerpt) = TicketLibraryRelaisAssistant.Window(view.Best, terms);
                known[same] = new(view, []);
                cases.Add(known[same]!);
            }
            if (cases.Count == keep) break;
        }
        return cases;
    }
}
