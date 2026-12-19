using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    internal async Task<(IReadOnlyList<HistoryPassageHit> Items, int Compared)> SearchHistoryPassagesAsync(
        string installation, string scope, byte[] query, int limit, CancellationToken ct,
        IReadOnlySet<string>? excludedIds = null, int statuses = 0)
    {
        CheckObservationScope(installation, scope);
        return await ClosestPassagesAsync(installation, scope, query, limit, statuses, ct, excludedIds).ConfigureAwait(false);
    }

    private static double PassagePriority(HistoryPassageHit hit) => hit.Score + (hit.Solution ? .03 : 0);

    // The best of each range hold the best of all. A ticket read in two inventories may be in two ranges: only its better passage counts.
    private async Task<(IReadOnlyList<HistoryPassageHit> Items, int Compared)> ClosestPassagesAsync(string installation, string? scope, byte[] query,
        int limit, int statuses, CancellationToken ct, IReadOnlySet<string>? excludedIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (first, last) = await Run(c => (ScalarLong(c, null, "SELECT COALESCE(MIN(rowid),1) FROM history_bge_tickets"),
            ScalarLong(c, null, "SELECT COALESCE(MAX(rowid),0) FROM history_bge_tickets")), ct).ConfigureAwait(false);
        var shares = await InSharesAsync(first, last, 4096, (c, from, to) => ClosestPassages(c, installation, scope, query, limit, statuses, from, to, ct, excludedIds), ct).ConfigureAwait(false);
        return (shares.SelectMany(share => share.Items).GroupBy(hit => hit.Key, StringComparer.Ordinal).Select(hits => hits.MaxBy(PassagePriority)!)
            .OrderByDescending(PassagePriority).ThenBy(hit => hit.Key, StringComparer.Ordinal).Take(limit).ToArray(), shares.Sum(share => share.Compared));
    }

    // One streaming pass over the current vectors. CROSS JOIN keeps the windows
    // of each receipt together. No temp sort of blobs, JSON reads or ticket texts.
    // One long discussion cannot fill the shortlist on its own.
    private static (IReadOnlyList<HistoryPassageHit> Items, int Compared) ClosestPassages(SqliteConnection c,
        string installation, string? scope, byte[] query, int limit, int statuses, long from, long to, CancellationToken ct,
        IReadOnlySet<string>? excludedIds = null)
    {
        var comparison = new RelaisVectors.IndexQuery(query);
        var compared = 0;
        // A ticket can occur in two saved inventories. Deduplicate *before*
        // the cut so a continuation still gets a full set of unread leads.
        var best = new Dictionary<string, HistoryPassageHit>(StringComparer.Ordinal);
        var ordered = new SortedSet<HistoryPassageHit>(Comparer<HistoryPassageHit>.Create((a, b) =>
        {
            var delta = PassagePriority(b).CompareTo(PassagePriority(a));
            return delta != 0 ? delta : string.CompareOrdinal(a.Key, b.Key);
        }));
        using var select = Command(c, null, """
            SELECT t.rowid,p.solution,p.vector,t.ticket_key,t.ticket_id
            FROM history_pass h
            CROSS JOIN ticket_search_index_runs i ON i.run_id=h.run
            CROSS JOIN history_bge_tickets t INDEXED BY history_bge_scan ON t.run=h.run AND t.rowid BETWEEN $from AND $to
            CROSS JOIN history_bge_parts p ON p.run=h.run AND p.ticket_key=t.ticket_key
            WHERE i.installation=$i AND ($scope IS NULL OR h.scope=$scope)
              AND t.ready>0 AND p.vector IS NOT NULL AND ($states=0 OR ($states & (1 << t.status)) != 0)
              AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
              AND NOT EXISTS (SELECT 1 FROM ticket_library_outbox o WHERE o.ticket_key=t.ticket_key)
            """, ("$i", installation), ("$scope", scope), ("$states", statuses), ("$from", from), ("$to", to));
        using var reader = select.ExecuteReader();
        long? current = null;
        HistoryPassageHit? winner = null;
        double rank = 0, minimum = 0;
        void Flush()
        {
            if (winner == null) return;
            if (!best.TryGetValue(winner.Key, out var previous) || PassagePriority(previous) < rank)
            {
                if (previous != null) ordered.Remove(previous);
                best[winner.Key] = winner;
                ordered.Add(winner);
                if (best.Count > limit)
                {
                    var last = ordered.Max!;
                    ordered.Remove(last);
                    best.Remove(last.Key);
                }
                if (best.Count == limit) minimum = PassagePriority(ordered.Max!);
            }
            winner = null;
            rank = 0;
        }
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            long row = reader.GetInt64(0);
            if (current != row) { Flush(); current = row; }
            // SQLite owns the bytes until the next step. Consume them immediately
            // to avoid a managed 1 KiB allocation for every passage in the cache.
            var score = comparison.Compare(SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 2));
            compared++;
            if (score <= 0) continue;
            bool solution = reader.GetBoolean(1);
            // Prefer a documented remedy between similar candidates. Keep the
            // original cosine for every downstream confidence threshold.
            var priority = score + (solution ? .03 : 0);
            if (priority <= rank || priority < minimum) continue;
            var id = reader.GetString(4);
            if (excludedIds?.Contains(id) == true) continue;
            rank = priority;
            winner = new(reader.GetString(3), id, solution, score);
        }
        Flush();
        return (ordered.ToArray(), compared);
    }

    // Offline technical search uses the same local installation and status
    // restrictions as the existing library. Live search always requires its
    // verified GLPI scope. Public search only reads the dedicated public index.
    private async Task MergeOfflinePassagesAsync(string installation, string model, byte[] query, int statuses,
        int limit, List<(string Key, double Closeness)> closest, CancellationToken ct)
    {
        if (model != RelaisVectors.Model || query.Length != 1024 || limit <= 0 ||
            RelaisChatPolicy.Current?.Audience != "technical" ||
            RelaisTurnFacts.Current is not { Interactive: true, LiveQuestion: false, Measuring: false } facts) return;
        var (hits, compared) = await ClosestPassagesAsync(installation, null, query, limit, statuses, ct).ConfigureAwait(false);
        facts.ContentInventory(compared, hits);
        if (hits.Count == 0) return;
        var scores = hits.ToDictionary(x => x.Key, x => x.Score, StringComparer.Ordinal);
        for (var i = 0; i < closest.Count; i++)
            if (scores.Remove(closest[i].Key, out var score) && score > closest[i].Closeness)
                closest[i] = (closest[i].Key, score);
        foreach (var (key, score) in scores) closest.Add((key, score));
    }
}
