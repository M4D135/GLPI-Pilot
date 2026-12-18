using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // Keep the text/vector contract independent of evidence classification.
    // A changed proof rule alone must not flush the cache or break MasterPacks.
    private const string PassageModel = RelaisVectors.Model + "/history/1";
    private const string PassagePolicy = PassageModel + "/proof/5";

    private static void InitializeHistoryPassages(SqliteConnection c, SqliteTransaction tx)
    {
        Execute(c, tx, HistoryPassageSchemaSql);
        using var version = Command(c, tx, "SELECT model FROM history_bge_version WHERE singleton=1");
        var stored = version.ExecuteScalar() as string;
        if (stored == PassagePolicy) return;
        if (stored == PassageModel || stored == PassageModel + "/proof/2" || stored == PassageModel + "/proof/3"
            || stored == PassageModel + "/proof/4")
        {
            Execute(c, tx, """
                INSERT OR REPLACE INTO history_bge_review(run,after_key,last_key)
                SELECT h.run,'',(SELECT t.ticket_key FROM history_bge_tickets t
                    WHERE t.run=h.run ORDER BY t.ticket_key DESC LIMIT 1)
                FROM history_pass h WHERE EXISTS(SELECT 1 FROM history_bge_tickets t WHERE t.run=h.run);
                UPDATE history_bge_version SET model=$m WHERE singleton=1;
                """, ("$m", PassagePolicy));
            return;
        }
        Execute(c, tx, """
            DELETE FROM history_bge_review;
            DELETE FROM history_bge_parts;
            DELETE FROM history_bge_tickets;
            DELETE FROM history_bge_counts;
            DELETE FROM history_bge_work;
            INSERT INTO history_bge_work SELECT run,ticket_key FROM history_queue WHERE pending=0;
            INSERT OR REPLACE INTO history_bge_version VALUES(1,$m);
            """, ("$m", PassagePolicy));
    }

    private const string HistoryPassageSchemaSql = """
        CREATE TABLE IF NOT EXISTS history_bge_version(singleton INTEGER PRIMARY KEY,model TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS history_bge_review(
            run TEXT PRIMARY KEY REFERENCES history_pass(run) ON DELETE CASCADE,
            after_key TEXT NOT NULL,last_key TEXT NOT NULL,examined INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS history_queue_key ON history_queue(ticket_key,run);
        CREATE TABLE IF NOT EXISTS history_bge_work(
            run TEXT NOT NULL,ticket_key TEXT NOT NULL,PRIMARY KEY(run,ticket_key),
            FOREIGN KEY(run,ticket_key) REFERENCES history_queue(run,ticket_key) ON DELETE CASCADE);
        -- Follow the order of confirmed reads, including the reserved share
        -- of active incidents. Newer keys must not jump the queue indefinitely.
        CREATE INDEX IF NOT EXISTS history_bge_order ON history_bge_work(run);
        CREATE TABLE IF NOT EXISTS history_bge_backlog(
            run TEXT PRIMARY KEY REFERENCES history_pass(run) ON DELETE CASCADE,
            confirmed INTEGER NOT NULL,queued INTEGER NOT NULL);
        CREATE TRIGGER IF NOT EXISTS history_bge_queue_plus AFTER INSERT ON history_queue WHEN NEW.pending=0 BEGIN
            UPDATE history_bge_backlog SET confirmed=confirmed+1 WHERE run=NEW.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_queue_minus AFTER DELETE ON history_queue WHEN OLD.pending=0 BEGIN
            UPDATE history_bge_backlog SET confirmed=confirmed-1 WHERE run=OLD.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_queue_delta AFTER UPDATE OF pending ON history_queue
          WHEN OLD.pending<>NEW.pending BEGIN
            UPDATE history_bge_backlog SET confirmed=confirmed+OLD.pending-NEW.pending WHERE run=NEW.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_work_plus AFTER INSERT ON history_bge_work BEGIN
            UPDATE history_bge_backlog SET queued=queued+1 WHERE run=NEW.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_work_minus AFTER DELETE ON history_bge_work BEGIN
            UPDATE history_bge_backlog SET queued=queued-1 WHERE run=OLD.run;
        END;
        CREATE TABLE IF NOT EXISTS history_bge_tickets(
            run TEXT NOT NULL,ticket_key TEXT NOT NULL,ticket_id TEXT NOT NULL,revision TEXT NOT NULL,
            status INTEGER, total INTEGER NOT NULL,ready INTEGER NOT NULL,solutions INTEGER NOT NULL,done INTEGER NOT NULL,
            PRIMARY KEY(run,ticket_key),
            FOREIGN KEY(run,ticket_key) REFERENCES history_queue(run,ticket_key) ON DELETE CASCADE);
        CREATE INDEX IF NOT EXISTS history_bge_key ON history_bge_tickets(ticket_key);
        CREATE INDEX IF NOT EXISTS history_bge_scan ON history_bge_tickets(run);
        -- Inactive vectors are reusable by hash only. Every reader joins the current
        -- ticket receipt. Removing a queue entry also removes all its saved bytes.
        CREATE TABLE IF NOT EXISTS history_bge_parts(
            run TEXT NOT NULL,ticket_key TEXT NOT NULL,hash TEXT NOT NULL,solution INTEGER NOT NULL,
            input TEXT,vector BLOB,PRIMARY KEY(run,ticket_key,hash),
            FOREIGN KEY(run,ticket_key) REFERENCES history_queue(run,ticket_key) ON DELETE CASCADE,
            CHECK ((vector IS NULL AND input IS NOT NULL) OR (length(vector)=1024 AND input IS NULL)));
        CREATE INDEX IF NOT EXISTS history_bge_missing ON history_bge_parts(run,solution DESC) WHERE vector IS NULL;
        CREATE TABLE IF NOT EXISTS history_bge_counts(
            run TEXT PRIMARY KEY REFERENCES history_pass(run) ON DELETE CASCADE,
            tickets INTEGER NOT NULL,complete INTEGER NOT NULL,total INTEGER NOT NULL,ready INTEGER NOT NULL,
            solutions INTEGER NOT NULL,done INTEGER NOT NULL);
        CREATE TRIGGER IF NOT EXISTS history_bge_add AFTER INSERT ON history_bge_tickets BEGIN
            INSERT INTO history_bge_counts VALUES(NEW.run,1,NEW.total=NEW.ready,NEW.total,NEW.ready,NEW.solutions,NEW.done)
            ON CONFLICT(run) DO UPDATE SET tickets=tickets+1,complete=complete+(NEW.total=NEW.ready),
                total=total+NEW.total,ready=ready+NEW.ready,solutions=solutions+NEW.solutions,done=done+NEW.done;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_saved AFTER UPDATE OF ready ON history_bge_tickets BEGIN
            UPDATE history_bge_counts SET complete=complete+(NEW.total=NEW.ready)-(OLD.total=OLD.ready),
                ready=ready+NEW.ready-OLD.ready,done=done+NEW.done-OLD.done WHERE run=NEW.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_remove AFTER DELETE ON history_bge_tickets BEGIN
            UPDATE history_bge_counts SET tickets=tickets-1,complete=complete-(OLD.total=OLD.ready),
                total=total-OLD.total,ready=ready-OLD.ready,solutions=solutions-OLD.solutions,done=done-OLD.done WHERE run=OLD.run;
            DELETE FROM history_bge_parts WHERE run=OLD.run AND ticket_key=OLD.ticket_key AND vector IS NULL;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_enqueue AFTER INSERT ON history_queue WHEN NEW.pending=0 BEGIN
            INSERT INTO history_bge_work VALUES(NEW.run,NEW.ticket_key) ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_refresh AFTER UPDATE OF pending ON history_queue BEGIN
            DELETE FROM history_bge_tickets WHERE run=NEW.run AND ticket_key=NEW.ticket_key;
            DELETE FROM history_bge_work WHERE run=NEW.run AND ticket_key=NEW.ticket_key;
            INSERT INTO history_bge_work SELECT NEW.run,NEW.ticket_key WHERE NEW.pending=0;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_forget AFTER DELETE ON ticket_library_tickets BEGIN
            DELETE FROM history_bge_tickets WHERE ticket_key=OLD.ticket_key;
            DELETE FROM history_bge_parts WHERE (run,ticket_key) IN
                (SELECT run,ticket_key FROM history_queue WHERE ticket_key=OLD.ticket_key);
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_restore AFTER INSERT ON ticket_library_tickets BEGIN
            DELETE FROM history_bge_tickets WHERE ticket_key=NEW.ticket_key;
            INSERT INTO history_bge_work SELECT run,ticket_key FROM history_queue WHERE ticket_key=NEW.ticket_key AND pending=0
                ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_changed AFTER UPDATE OF document_json,central_revision ON ticket_library_tickets BEGIN
            DELETE FROM history_bge_tickets WHERE ticket_key=NEW.ticket_key;
            INSERT INTO history_bge_work SELECT run,ticket_key FROM history_queue WHERE ticket_key=NEW.ticket_key AND pending=0
                ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_owner AFTER UPDATE ON ticket_history_owner BEGIN
            DELETE FROM history_bge_tickets WHERE ticket_key=NEW.ticket_key;
            INSERT INTO history_bge_work SELECT run,ticket_key FROM history_queue WHERE ticket_key=NEW.ticket_key AND pending=0
                ON CONFLICT DO NOTHING;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_conflict AFTER INSERT ON ticket_library_conflicts BEGIN
            DELETE FROM history_bge_tickets WHERE ticket_key=NEW.ticket_key;
        END;
        CREATE TRIGGER IF NOT EXISTS history_bge_resolved AFTER DELETE ON ticket_library_conflicts BEGIN
            INSERT INTO history_bge_work SELECT run,ticket_key FROM history_queue WHERE ticket_key=OLD.ticket_key AND pending=0
                ON CONFLICT DO NOTHING;
        END;
        """;
}
