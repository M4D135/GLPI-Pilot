using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

internal sealed record HistoryPassage(string Key, string Revision, string Hash, string Text, bool Solution);
internal sealed record HistoryPassageBatch(IReadOnlyList<HistoryPassage> Items, bool More);
internal sealed record HistoryPassageProgress(int Tickets, int ReadyTickets, int Passages, int ReadyPassages,
    int Solutions, int ReadySolutions, int Queued, int Skipped, int? Reviewed)
{
    internal bool Reviewing => Reviewed.HasValue;
}
internal sealed record HistoryPassageHit(string Key, string Id, bool Solution, double Score);

public sealed partial class TicketLibraryStore
{
    internal const int PassageCharacters = 720;

    // One window never mixes two interventions. A long description, task or
    // resolution keeps its tail. A short overlap preserves phrases at boundaries.
    // Only the short rows of one table, never of the chronology, share a window.
    private static IEnumerable<HistoryPassage> HistoryPassages(TicketLibraryDocument document, CancellationToken ct)
    {
        var title = RelaisVectors.Cut(RelaisVectors.Flat(document.Seed.Title), 100);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in TicketLibrarySearch.Chunks(document, includeMetadata: false))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.SectionKey == "index" && entry.Row == -1) continue;
            var solution = !entry.IsAdministrativeClosure && (entry.IsSolution || entry.ResolutionOrigin != null);
            var kind = entry.IsAdministrativeClosure ? "Clôture administrative" :
                entry.IsSolution ? "Solution" : RelaisVectors.Cut(RelaisVectors.Flat(entry.Section), 56);
            var prefix = title + "\n" + kind + " · ";
            var body = RelaisVectors.Flat(entry.Excerpt);
            for (var start = 0; start < body.Length;)
            {
                ct.ThrowIfCancellationRequested();
                int end = Math.Min(start + PassageCharacters, body.Length);
                if (end < body.Length && char.IsHighSurrogate(body[end - 1])) end--;
                var text = prefix + body[start..end];
                var hash = TicketActionService.Hash(PassageModel + "\n" + text);
                if (seen.Add(hash)) yield return new(document.Key, document.ContentHash, hash, text, solution);
                if (end == body.Length) break;
                start = end - 96;
                if (char.IsLowSurrogate(body[start])) start--;
            }
        }
    }

    private static bool ValidPassageVector(byte[] vector) =>
        vector.Length == 1024 && vector.AsSpan().ContainsAnyExcept((byte)0);

    // Reconstruct eligibility and every digest locally, including on a private
    // pack import. The pack cannot supply its own excerpt or resolution flag.
    private static void PrepareHistoryTicket(SqliteConnection c, SqliteTransaction tx, HistorySync state, string key,
        CancellationToken ct, SqliteConnection? pack = null)
    {
        ct.ThrowIfCancellationRequested();
        Execute(c, tx, "DELETE FROM history_bge_work WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
        Execute(c, tx, "DELETE FROM history_bge_tickets WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
        var doc = Read(c, tx, key);
        if (doc == null || doc.Installation != state.Installation || !OwnHistoryCopy(c, tx, state.Scope, doc)) return;
        using var seed = Command(c, tx, """
            SELECT i.seed_json FROM ticket_search_index_rows i
            JOIN history_queue q ON q.run=i.run_id AND q.ticket_key=i.ticket_key
            JOIN history_pass h ON h.run=q.run
            WHERE i.run_id=$r AND i.ticket_key=$k AND q.pending=0 AND h.scope=$p AND h.source=$s
            """, ("$r", state.Run), ("$k", key), ("$p", state.Scope), ("$s", state.Source));
        if (seed.ExecuteScalar() is not string json ||
            JsonSerializer.Deserialize<TicketLibrarySeed>(json, TicketLibraryRules.Json) is not { } expected ||
            !MatchesPackTitle(doc, key, expected)) return;

        var retained = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var prior = Command(c, tx, """
            SELECT hash,vector FROM history_bge_parts WHERE run=$r AND ticket_key=$k AND vector IS NOT NULL
            """, ("$r", state.Run), ("$k", key)))
        using (var rd = prior.ExecuteReader())
            while (rd.Read()) retained[rd.GetString(0)] = rd.GetFieldValue<byte[]>(1);
        Execute(c, tx, "DELETE FROM history_bge_parts WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
        using var fromPack = pack == null ? null : Command(pack, null, """
            SELECT vector FROM pack_passages WHERE ticket_key=$k AND hash=$h AND typeof(vector)='blob' AND length(vector)=1024
            """, ("$k", key), ("$h", ""));
        var total = 0; var ready = 0; var solutions = 0; var done = 0;
        foreach (var item in HistoryPassages(doc, ct))
        {
            retained.TryGetValue(item.Hash, out var vector);
            if (vector == null && fromPack != null)
            {
                fromPack.Parameters["$h"].Value = item.Hash;
                vector = fromPack.ExecuteScalar() as byte[];
            }
            if (vector != null && !ValidPassageVector(vector)) vector = null;
            Execute(c, tx, "INSERT INTO history_bge_parts VALUES($r,$k,$h,$a,$t,$v)",
                ("$r", state.Run), ("$k", key), ("$h", item.Hash), ("$a", item.Solution),
                ("$t", vector == null ? item.Text : null), ("$v", vector));
            total++;
            if (vector != null) ready++;
            if (item.Solution) { solutions++; if (vector != null) done++; }
        }
        if (total == 0) return;
        Execute(c, tx, "INSERT INTO history_bge_tickets VALUES($r,$k,$id,$rev,$status,$n,$ok,$s,$done)",
            ("$r", state.Run), ("$k", key), ("$id", doc.Seed.Ticket.Id), ("$rev", doc.ContentHash),
            ("$status", doc.Seed.StatusCode ?? LibraryCollectionScopePlanner.ParseStatusCode(doc.Seed.Status)),
            ("$n", total), ("$ok", ready), ("$s", solutions), ("$done", done));
    }

    internal Task<HistoryPassageBatch> NextHistoryPassagesAsync(HistorySync state, int limit, CancellationToken ct) => Run(c =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using var tx = c.BeginTransaction();
        // Keep only a small working set of duplicated raw input on disk. A
        // backlog of 180 000 documents stays in the primary library until needed.
        bool review = false;
        if (ScalarLong(c, tx, """
                SELECT COUNT(*) FROM (SELECT 1 FROM history_bge_parts WHERE run=$r AND vector IS NULL LIMIT $n)
                """, ("$r", state.Run), ("$n", limit)) < limit)
        {
            var keys = new List<string>();
            using (var work = Command(c, tx, "SELECT ticket_key FROM history_bge_work WHERE run=$r ORDER BY rowid LIMIT 8", ("$r", state.Run)))
            using (var rd = work.ExecuteReader())
                while (rd.Read()) keys.Add(rd.GetString(0));
            foreach (var key in keys)
            {
                // Discard only the attempted derivative. A corrupt document
                // must not roll back valid neighbours on every automatic retry.
                tx.Save("document");
                try { PrepareHistoryTicket(c, tx, state, key, ct); }
                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                {
                    ct.ThrowIfCancellationRequested();
                    tx.Rollback("document");
                    Execute(c, tx, "DELETE FROM history_bge_tickets WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
                    Execute(c, tx, "DELETE FROM history_bge_work WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
                }
                tx.Release("document");
            }
            review = ReviewHistoryProofs(c, tx, state, ct);
        }

        var items = new List<HistoryPassage>();
        using (var select = Command(c, tx, """
            SELECT p.ticket_key,t.revision,p.hash,p.input,p.solution
              FROM history_bge_parts p INDEXED BY history_bge_missing
              CROSS JOIN history_bge_tickets t ON t.run=p.run AND t.ticket_key=p.ticket_key
             WHERE p.run=$r AND p.vector IS NULL ORDER BY p.solution DESC LIMIT $n
            """, ("$r", state.Run), ("$n", limit)))
        using (var rd = select.ExecuteReader())
            while (rd.Read()) items.Add(new(rd.GetString(0), rd.GetString(1), rd.GetString(2), rd.GetString(3), rd.GetBoolean(4)));
        bool more = review || items.Count == limit ||
            ScalarLong(c, tx, "SELECT EXISTS(SELECT 1 FROM history_bge_work WHERE run=$r)", ("$r", state.Run)) != 0;
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        return new HistoryPassageBatch(items, more);
    }, ct);

    internal Task<bool> SaveHistoryPassagesAsync(HistorySync state, IReadOnlyList<HistoryPassage> items, byte[][] vectors,
        CancellationToken ct) => Run(c =>
    {
        if (vectors.Length != items.Count || vectors.Any(v => !ValidPassageVector(v))) return false;
        using var tx = c.BeginTransaction();
        var saved = 0;
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[i];
            // A changed ticket or a competing worker must never get the old
            // result or increment a counter twice. Keep valid siblings.
            if (Execute(c, tx, """
                UPDATE history_bge_parts SET vector=$v,input=NULL
                 WHERE run=$r AND ticket_key=$k AND hash=$h AND solution=$s AND input=$text AND vector IS NULL
                   AND EXISTS (SELECT 1 FROM history_bge_tickets WHERE run=$r AND ticket_key=$k AND revision=$rev)
                """, ("$v", vectors[i]), ("$r", state.Run), ("$k", item.Key), ("$h", item.Hash),
                ("$s", item.Solution), ("$text", item.Text), ("$rev", item.Revision)) == 1)
            {
                Execute(c, tx, """
                    UPDATE history_bge_tickets SET ready=ready+1,done=done+$s WHERE run=$r AND ticket_key=$k
                    """, ("$r", state.Run), ("$k", item.Key), ("$s", item.Solution));
                saved++;
            }
        }
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        // A whole batch displaced by a concurrent write is not progress.
        return saved > 0 || items.Count == 0;
    }, ct);

    internal Task<HistoryPassageProgress> HistoryPassageProgressAsync(HistorySync state, CancellationToken ct) => Run(c =>
    {
        // Seed an existing 5.9.16 run once. Subsequent refreshes only read
        // counters, in a single snapshot with the passage receipts.
        if (ScalarLong(c, null, "SELECT EXISTS(SELECT 1 FROM history_bge_backlog WHERE run=$r)", ("$r", state.Run)) == 0)
            Execute(c, null, """
                INSERT OR IGNORE INTO history_bge_backlog
                SELECT run,(SELECT COUNT(*) FROM history_queue WHERE run=$r AND pending=0),
                    (SELECT COUNT(*) FROM history_bge_work WHERE run=$r)
                FROM history_pass WHERE run=$r
                """, ("$r", state.Run));
        using var command = Command(c, null, """
            SELECT COALESCE(tickets,0),COALESCE(complete,0),COALESCE(total,0),COALESCE(ready,0),
                   COALESCE(solutions,0),COALESCE(done,0),queued,MAX(0,confirmed-queued-COALESCE(tickets,0)),
                   (SELECT examined FROM history_bge_review WHERE run=$r)
            FROM history_bge_backlog LEFT JOIN history_bge_counts USING(run) WHERE run=$r
            """, ("$r", state.Run));
        using var rd = command.ExecuteReader();
        return rd.Read() ? new HistoryPassageProgress(rd.GetInt32(0), rd.GetInt32(1), rd.GetInt32(2),
            rd.GetInt32(3), rd.GetInt32(4), rd.GetInt32(5), rd.GetInt32(6), rd.GetInt32(7), rd.IsDBNull(8) ? null : rd.GetInt32(8))
            : new(0, 0, 0, 0, 0, 0, 0, 0, null);
    }, ct);
}
