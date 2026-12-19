using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

internal sealed record RelaisVectorJob(string Key, string Installation, long Position, string Hash);

/// <summary>SQLite keeps no queue: a write that finds the base taken only tries again every 150 ms, and gives up after ten seconds. A loop that
/// commits and starts again at once keeps every other writer out for as long as it lasts. It leaves them this gap after each two seconds of work.</summary>
internal sealed class LibraryWriterTurn
{
    internal static readonly TimeSpan Work = TimeSpan.FromSeconds(2), Gap = TimeSpan.FromMilliseconds(250);
    private long _start = Stopwatch.GetTimestamp();

    internal void Leave(CancellationToken ct)
    {
        if (Stopwatch.GetElapsedTime(_start) < Work) return;
        ct.WaitHandle.WaitOne(Gap);
        ct.ThrowIfCancellationRequested();
        _start = Stopwatch.GetTimestamp();
    }

    internal async Task LeaveAsync(CancellationToken ct)
    {
        if (Stopwatch.GetElapsedTime(_start) < Work) return;
        await Task.Delay(Gap, ct).ConfigureAwait(false);
        _start = Stopwatch.GetTimestamp();
    }
}

public sealed partial class TicketLibraryStore
{
    // This is a work list, not an authority for chat evidence. Keep it separate
    // from the private history and from the vectors for published solutions.
    // Updating one ticket invalidates just its three possible inputs.
    private const string VectorQueueSchemaSql = """
        CREATE TABLE IF NOT EXISTS relais_vector_model(singleton INTEGER PRIMARY KEY,model TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS relais_vector_dirty(ticket_key TEXT PRIMARY KEY
            REFERENCES ticket_library_tickets(ticket_key) ON DELETE CASCADE);
        CREATE TABLE IF NOT EXISTS relais_vector_plan(
            ticket_key TEXT NOT NULL REFERENCES ticket_library_tickets(ticket_key) ON DELETE CASCADE,
            audience INTEGER NOT NULL,position INTEGER NOT NULL,installation TEXT NOT NULL,
            hash TEXT NOT NULL,ready INTEGER NOT NULL,PRIMARY KEY(ticket_key,audience));
        CREATE INDEX IF NOT EXISTS relais_vector_work ON relais_vector_plan(audience,ready,position DESC);
        CREATE TRIGGER IF NOT EXISTS relais_vector_input_ai AFTER INSERT ON ticket_library_tickets BEGIN
            INSERT INTO relais_vector_dirty VALUES(NEW.ticket_key) ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_input_au AFTER UPDATE OF document_json,status_code,details_current,
            detail_complete,content_hash ON ticket_library_tickets BEGIN
            INSERT INTO relais_vector_dirty VALUES(NEW.ticket_key) ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_chunks_ai AFTER INSERT ON ticket_library_knowledge_index BEGIN
            INSERT INTO relais_vector_dirty VALUES(NEW.ticket_key) ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_chunks_au AFTER UPDATE ON ticket_library_knowledge_index BEGIN
            INSERT INTO relais_vector_dirty VALUES(NEW.ticket_key) ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_conflict_ai AFTER INSERT ON ticket_library_conflicts BEGIN
            INSERT INTO relais_vector_dirty SELECT ticket_key FROM ticket_library_tickets
                WHERE ticket_key=NEW.ticket_key ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_conflict_ad AFTER DELETE ON ticket_library_conflicts BEGIN
            INSERT INTO relais_vector_dirty SELECT ticket_key FROM ticket_library_tickets
                WHERE ticket_key=OLD.ticket_key ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_ready_ai AFTER INSERT ON ticket_library_relais_vectors BEGIN
            UPDATE relais_vector_plan SET ready=(hash=NEW.content_hash AND NEW.model=(SELECT model FROM relais_vector_model WHERE singleton=1))
                WHERE ticket_key=NEW.source AND audience=NEW.published;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_ready_au AFTER UPDATE ON ticket_library_relais_vectors BEGIN
            UPDATE relais_vector_plan SET ready=(hash=NEW.content_hash AND NEW.model=(SELECT model FROM relais_vector_model WHERE singleton=1))
                WHERE ticket_key=NEW.source AND audience=NEW.published;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_vector_ready_ad AFTER DELETE ON ticket_library_relais_vectors BEGIN
            UPDATE relais_vector_plan SET ready=0 WHERE ticket_key=OLD.source AND audience=OLD.published;
        END;
        """;

    private static void InitializeVectorQueue(SqliteConnection c, SqliteTransaction tx)
    {
        Execute(c, tx, VectorQueueSchemaSql);
        using var check = Command(c, tx, "SELECT model FROM relais_vector_model WHERE singleton=1");
        if (check.ExecuteScalar() as string == RelaisVectors.Model) return;
        // Only keys at startup. Parsing existing citations is a cancellable
        // background migration, checkpointed independently of the BGE process.
        Execute(c, tx, """
            DELETE FROM relais_vector_plan;
            INSERT OR IGNORE INTO relais_vector_dirty SELECT ticket_key FROM ticket_library_tickets;
            INSERT OR REPLACE INTO relais_vector_model VALUES(1,$model);
            """, ("$model", RelaisVectors.Model));
    }

    private const string RefreshVectorPlanSql = """
        DELETE FROM relais_vector_plan WHERE ticket_key IN
            (SELECT ticket_key FROM relais_vector_dirty WHERE rowid<=$end);
        WITH valid AS MATERIALIZED (
            SELECT t.rowid AS position,t.ticket_key,t.installation,t.content_hash,t.status_code
              FROM relais_vector_dirty d CROSS JOIN ticket_library_tickets t ON t.ticket_key=d.ticket_key
             WHERE d.rowid<=$end AND t.details_current=1 AND t.detail_complete=1
               AND CASE WHEN json_valid(t.document_json) THEN
        """ + "\n" + CaptureConfirmedContentSql + "\n" + """
                   ELSE 0 END
               AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
        ), solutions AS MATERIALIZED (
            SELECT t.ticket_key,MAX(COALESCE(json_extract(c.citation_json,'$.isPublicSolution'),0)) AS published
              FROM valid t CROSS JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key
             WHERE t.status_code IN (5,6) AND CASE WHEN json_valid(c.citation_json) THEN
                 json_extract(c.citation_json,'$.isSolution')=1 OR json_extract(c.citation_json,'$.resolutionOrigin') IN ('Suivi','Tâche')
                 ELSE 0 END
             GROUP BY t.ticket_key
        ), inputs AS (
            SELECT ticket_key,0 AS audience FROM solutions
            UNION ALL SELECT ticket_key,1 FROM solutions WHERE published=1
            UNION ALL SELECT ticket_key,2 FROM valid
        )
        INSERT INTO relais_vector_plan(ticket_key,audience,position,installation,hash,ready)
        SELECT t.ticket_key,i.audience,t.position,t.installation,t.content_hash,EXISTS(
            SELECT 1 FROM ticket_library_relais_vectors v WHERE v.source=t.ticket_key
                AND v.published=i.audience AND v.content_hash=t.content_hash AND v.model=$model)
          FROM inputs i JOIN valid t ON t.ticket_key=i.ticket_key;
        DELETE FROM relais_vector_dirty WHERE rowid<=$end;
        """;

    internal Task<(int Ready, int Total)> RefreshVectorQueueAsync(CancellationToken ct) => Run(c =>
    {
        // Freeze the high-water mark: a continuous stream of new changes must
        // leave time for actual inference. The next wake sees the remaining keys.
        long until = ScalarLong(c, null, "SELECT COALESCE(MAX(rowid),0) FROM relais_vector_dirty");
        // After a private pack the list holds up to 180,000 forms, several minutes of small transactions.
        var turn = new LibraryWriterTurn();
        while (until != 0)
        {
            ct.ThrowIfCancellationRequested();
            using var tx = c.BeginTransaction();
            long end = ScalarLong(c, tx, """
                SELECT COALESCE(MAX(id),0) FROM (
                    SELECT rowid AS id FROM relais_vector_dirty WHERE rowid<=$until ORDER BY rowid LIMIT 64)
                """, ("$until", until));
            if (end == 0) break;
            Interruptible(c, ct, () => Execute(c, tx, RefreshVectorPlanSql, ("$end", end), ("$model", RelaisVectors.Model)));
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            if (end == until) break;
            turn.Leave(ct);
        }
        using var totals = Command(c, null, """
            SELECT COALESCE(SUM(ready),0),COUNT(*) FROM relais_vector_plan WHERE audience=0
            """);
        using var rd = totals.ExecuteReader();
        rd.Read();
        return (rd.GetInt32(0), rd.GetInt32(1));
    }, ct);

    internal Task<List<RelaisVectorJob>> NextVectorJobsAsync(int audience, long before, CancellationToken ct) => Run(c =>
    {
        using var query = Command(c, null, """
            SELECT p.ticket_key,p.installation,p.position,p.hash
              FROM relais_vector_plan p
             WHERE p.audience=$audience AND p.ready=0 AND p.position<$before
               AND NOT EXISTS (SELECT 1 FROM relais_vector_dirty d WHERE d.ticket_key=p.ticket_key)
             ORDER BY p.position DESC LIMIT 128
            """, ("$audience", audience), ("$before", before));
        var page = new List<RelaisVectorJob>();
        using var rd = query.ExecuteReader();
        while (rd.Read())
        {
            ct.ThrowIfCancellationRequested();
            page.Add(new(rd.GetString(0), rd.GetString(1), rd.GetInt64(2), rd.GetString(3)));
        }
        return page;
    }, ct);
}
