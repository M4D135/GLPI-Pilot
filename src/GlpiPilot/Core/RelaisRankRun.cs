using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>What the reranker actually did for one question, shared by every search of the question: how many searches it was given, how
/// many sources it ordered, and why it kept the order of a search when it did. A stopped question leaves it working, for the turn to mark.
/// A score orders sources; it proves nothing and gives no right.</summary>
internal sealed class RelaisRankRun
{
    private readonly object _gate = new();
    private int _calls, _ordered, _texts, _active;
    private string _kept = "", _unavailable = "";

    internal Action<RelaisComponent>? Changed { get; set; }
    internal RelaisComponent View { get { lock (_gate) return Snapshot(); } }

    internal void Starting() => Change(() => { _calls++; _active++; });
    internal void Ranked(int texts) => Change(() => { _active = Math.Max(0, _active - 1); _ordered++; _texts += texts; });
    internal void Kept(string reason) => Change(() => { _active = Math.Max(0, _active - 1); _kept = reason; });
    /// <summary>Asked for, but not possible for this question. A search already given to the reranker in the same question keeps its account.</summary>
    internal void Unavailable(string reason) => Change(() =>
    {
        if (_calls == 0) _kept = reason;
        else _unavailable = reason;
    });

    // Only the passages actually scored can move. Named tickets keep their original
    // positions, and an unavailable or incomplete ranking never discards a candidate.
    internal static async Task<T[]> OrderAsync<T>(Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank,
        string question, T[] candidates,
        Func<T, string> text, CancellationToken ct, Func<T, bool>? pinned = null)
    {
        ct.ThrowIfCancellationRequested();
        if (rank is null || candidates.Length == 0 || string.IsNullOrWhiteSpace(question)) return candidates;
        var pool = candidates.Select((candidate, position) => (candidate, position))
            .Where(item => pinned?.Invoke(item.candidate) != true)
            .Select(item => (item.position, passage: text(item.candidate)))
            .Where(item => !string.IsNullOrWhiteSpace(item.passage))
            .Take(RelaisThresholds.RerankTickets).ToArray();
        if (pool.Length == 0) return candidates;
        float[]? scores;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            scores = await rank(RelaisVectors.Cut(question, RelaisSearch.RankedQuestion),
                pool.Select(item => RelaisVectors.Cut(item.passage, RelaisSearch.RankedCharacters)).ToArray(), ct).ConfigureAwait(false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is TimeoutException or InvalidOperationException or System.IO.IOException or System.IO.InvalidDataException)
        {
            RelaisTurnFacts.Current?.RecordPhase("rerank", watch.ElapsedMilliseconds);
            RelaisJournal.Note("reclassement", () => new { candidats = pool.Length, duree = watch.ElapsedMilliseconds, reussi = false });
            return candidates;
        }
        RelaisTurnFacts.Current?.RecordPhase("rerank", watch.ElapsedMilliseconds);
        RelaisJournal.Note("reclassement", () => new { candidats = pool.Length, duree = watch.ElapsedMilliseconds, reussi = scores is not null && scores.Length == pool.Length });
        ct.ThrowIfCancellationRequested();
        if (scores is null || scores.Length != pool.Length || scores.Any(score => !float.IsFinite(score))) return candidates;
        var order = Enumerable.Range(0, pool.Length).OrderByDescending(i => scores[i]).ToArray();
        var result = candidates.ToArray();
        for (var i = 0; i < order.Length; i++) result[pool[i].position] = candidates[pool[order[i]].position];
        return result;
    }

    private RelaisComponent Snapshot()
    {
        string state, detail;
        if (_active > 0) (state, detail) = ("working", "Le reclasseur ordonne les sources trouvées.");
        else if (_kept.Length > 0)
            (state, detail) = ("fallback", (_ordered > 0 ? Evaluated() + " " : "") + _kept + (_ordered > 0
                ? " L’ordre de la recherche est conservé pour les sources qu’il n’a pas classées." : " L’ordre de la recherche est conservé."));
        else if (_ordered > 0)
            (state, detail) = ("used", Evaluated() + (_unavailable.Length > 0 ? " Un autre lot a conservé son ordre initial. " + _unavailable : ""));
        else (state, detail) = ("skipped", "Aucune source à reclasser pour cette question.");
        return new(state, detail, Calls: _calls, Texts: _texts);
    }

    private string Evaluated() => _texts == 1 ? "Le reclasseur a évalué un passage. Il était seul dans son lot."
        : "Le reclasseur a évalué " + _texts.ToString(CultureInfo.InvariantCulture) + " passages en "
            + _ordered.ToString(CultureInfo.InvariantCulture) + (_ordered == 1 ? " lot." : " lots.");

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            // A closed page never interrupts a search.
            try { Changed?.Invoke(Snapshot()); }
            catch (Exception) { }
        }
    }
}
