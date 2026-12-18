using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // One temporary body per ticket and scope. No FTS, BGE, replica or chat sees
    // these bytes until a second native observation has confirmed the batch.
    // A restart can pick up individual completed reads before advancing the cursor.
    internal const string HistoryDetailsSchemaSql = """
            CREATE TABLE IF NOT EXISTS ticket_history_stage(
              scope TEXT NOT NULL,ticket_key TEXT NOT NULL,revision INTEGER NOT NULL,document_json TEXT NOT NULL,
              PRIMARY KEY(scope,ticket_key));
            CREATE TABLE IF NOT EXISTS ticket_history_owner(
              ticket_key TEXT PRIMARY KEY,scope TEXT NOT NULL,confirmation TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS ticket_history_forms(
              ticket_key TEXT PRIMARY KEY REFERENCES ticket_library_tickets(ticket_key) ON DELETE CASCADE,
              confirmation TEXT NOT NULL, fingerprint TEXT NOT NULL);
            """;

    // Native list readers may attach forcetab or resolve numeric status from
    // different selectors. The underlying ticket, raw version and visible cells
    // must agree. Parsing a local date for display never changes its GLPI token.
    internal static bool HistorySeedMatches(TicketLibrarySeed a, TicketLibrarySeed b) =>
        TicketLibraryRules.Key(a.Ticket) == TicketLibraryRules.Key(b.Ticket)
        && a.LastModifiedRaw == b.LastModifiedRaw && a.Title == b.Title && a.Category == b.Category
        && a.Status == b.Status && (a.StatusCode is null || b.StatusCode is null || a.StatusCode == b.StatusCode)
        && (a.LastModifiedRaw.Length != 0 || a.IndexHeaders.SequenceEqual(b.IndexHeaders) && a.IndexValues.SequenceEqual(b.IndexValues)
            && a.Fields.Count == b.Fields.Count && a.Fields.All(field => b.Fields.TryGetValue(field.Key, out var value) && field.Value == value));

    // A changed or no longer visible automatic ticket immediately stops feeding
    // answers. Keep its bytes as a historical read. Current status is checked by
    // the FTS consumers and BGE joins; no chunk or vector needs regeneration here.
    internal static void RevokeHistoryBody(SqliteConnection c, SqliteTransaction tx, string scope, string key)
    {
        Execute(c, tx, "DELETE FROM ticket_history_stage WHERE ticket_key=$key AND scope=$scope", ("$key", key), ("$scope", scope));
        Execute(c, tx, """
            UPDATE ticket_library_tickets SET
              details_current=0,local_revision=local_revision+1,
              document_json=json_set(document_json,'$.detailsCurrent',json('false'),'$.confirmationPending',json('true'),
                '$.confirmedContentHash','','$.localRevision',local_revision+1)
            WHERE ticket_key=$key AND details_current=1 AND central_revision=0
              AND json_extract(document_json,'$.confirmationId')=
                (SELECT confirmation FROM ticket_history_owner WHERE ticket_key=$key AND scope=$scope)
              AND NOT EXISTS (SELECT 1 FROM ticket_library_outbox WHERE ticket_key=$key)
            """, ("$key", key), ("$scope", scope));
    }

    private static TicketLibraryDocument? ReadHistoryStage(SqliteConnection c, string scope, string key, long revision)
    {
        using var command = Command(c, null, """
            SELECT document_json FROM ticket_history_stage
            WHERE scope=$scope AND ticket_key=$key AND revision=$revision
            """, ("$scope", scope), ("$key", key), ("$revision", revision));
        if (command.ExecuteScalar() is not string json) return null;
        try { return TicketLibraryRules.Deserialize(json); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            // Staging is disposable. Only a new complete native read may
            // replace an unreadable draft. Published documents are untouched.
            return null;
        }
    }

    internal Task<TicketLibraryDocument?> ReadHistoryStageAsync(string scope, string key, long revision, CancellationToken ct) =>
        Run(c => ReadHistoryStage(c, scope, key, revision), ct);

    private static bool HistoryQueued(SqliteConnection c, SqliteTransaction? tx, HistorySync state, string key, string stamp) =>
        ScalarLong(c, tx, """
            SELECT COUNT(*) FROM history_queue q JOIN history_pass p ON p.run=q.run
            WHERE q.run=$run AND p.scope=$scope AND q.ticket_key=$key AND q.stamp=$stamp AND q.pending=1
            """, ("$run", state.Run), ("$scope", state.Scope), ("$key", key), ("$stamp", stamp)) == 1;

    internal sealed record HistoryTarget(bool Pending, long Revision = 0, bool AllTabs = false,
        TicketLibraryDocument? Stage = null, string Confirmation = "", string Form = "");

    // Both paths require an exact local owner and a fresh targeted GLPI check.
    // Never adopt a manual read, a pending write, another account's body or a
    // conflicting version just because its title and modification date match.
    private static HistoryTarget? ReusableHistoryTarget(SqliteConnection c, SqliteTransaction? tx,
        HistorySync state, TicketLibrarySeed seed, string key, long revision, bool allTabs)
    {
        var current = Read(c, tx, key);
        if (current == null || current.LocalRevision != revision || current.Installation != state.Installation
            || !MatchesPackTitle(current, key, seed) || !OwnHistoryCopy(c, tx, state.Scope, current)) return null;
        if (LibraryCollectionScopePlanner.CanReuse(seed, current, TicketLibraryAcquisition.ReaderSignature))
            return new(true, revision, allTabs, Confirmation: current.ConfirmationId);

        // A form fingerprint can only save tab reads for a short period. Its
        // lifetime is measured from the complete read, never the latest probe.
        var now = DateTimeOffset.UtcNow;
        if (current.ReadAt is not { } read || read > now || read < now.AddDays(-1)) return null;
        using var form = Command(c, tx, """
            SELECT fingerprint FROM ticket_history_forms WHERE ticket_key=$k AND confirmation=$proof
            """, ("$k", key), ("$proof", current.ConfirmationId));
        return form.ExecuteScalar() is string { Length: 64 } fingerprint
            ? new(true, revision, allTabs, Confirmation: current.ConfirmationId, Form: fingerprint) : null;
    }

    // Pausing for a conversation can restart the same in-memory batch after
    // only some of its final checks committed. Do not fetch those tickets again.
    internal Task<HistoryTarget> HistoryTargetAsync(HistorySync state, TicketLibrarySeed seed, string key, string stamp, CancellationToken ct) =>
        Run<HistoryTarget>(c =>
        {
            // Only a possible cache hit or the final merge needs the old body.
            // One malformed local ticket must not poison an entire batch.
            using var cmd = Command(c, null, """
                SELECT coalesce(t.local_revision,0),json_extract(t.document_json,'$.readerSignature'),
                    coalesce(t.details_current=1 AND t.detail_complete=1 AND o.scope=p.scope,0)
                FROM history_queue q JOIN history_pass p ON p.run=q.run
                LEFT JOIN ticket_library_tickets t ON t.ticket_key=q.ticket_key
                LEFT JOIN ticket_history_owner o ON o.ticket_key=q.ticket_key
                WHERE q.run=$run AND p.scope=$scope AND q.ticket_key=$key AND q.stamp=$stamp AND q.pending=1
                  AND (t.ticket_key IS NULL OR json_valid(t.document_json))
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=q.ticket_key)
                """, ("$run", state.Run), ("$scope", state.Scope), ("$key", key), ("$stamp", stamp));
            long revision;
            bool allTabs, owned;
            using (var rd = cmd.ExecuteReader())
            {
                if (!rd.Read()) return new(false);
                revision = rd.GetInt64(0);
                allTabs = !rd.IsDBNull(1) && rd.GetString(1) == TicketLibraryAcquisition.AllTabsReader;
                owned = rd.GetBoolean(2);
            }
            var stage = ReadHistoryStage(c, state.Scope, key, revision);
            if (stage == null && owned && ReusableHistoryTarget(c, null, state, seed, key, revision, allTabs) is { } known)
                return known;
            return new(true, revision, allTabs, stage);
        }, ct);

    internal Task<bool> ConfirmHistoryReuseAsync(HistorySync state, string key, string stamp, HistoryTarget target,
        TicketLibrarySeed latest, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        if (target.Confirmation.Length == 0 || !HistoryQueued(c, tx, state, key, stamp)
            || ReusableHistoryTarget(c, tx, state, latest, key, target.Revision, target.AllTabs) != target) return false;
        AcknowledgeHistory(c, tx, state, key, stamp);
        ct.ThrowIfCancellationRequested();
        tx.Commit(); return true;
    }, ct);

    // A native refusal or a missing ID in the final, scope-checked result
    // immediately retires the automatic copy. A transient network failure does not.
    internal Task RejectHistoryTargetAsync(HistorySync state, string key, string stamp,
        long revision, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        if (!HistoryQueued(c, tx, state, key, stamp)
            || ScalarLong(c, tx, "SELECT coalesce(MAX(local_revision),0) FROM ticket_library_tickets WHERE ticket_key=$k",
                ("$k", key)) != revision) return false;
        RevokeHistoryBody(c, tx, state.Scope, key);
        ct.ThrowIfCancellationRequested();
        tx.Commit(); return true;
    }, ct);

    internal Task StageHistoryDetailAsync(string scope, TicketLibraryDocument document, long revision, CancellationToken ct)
    {
        document.DetailsCurrent = false;
        document.ConfirmationPending = true;
        document.ConfirmedContentHash = "";
        TicketLibraryRules.Validate(document);
        return Run(c => Execute(c, null, """
            INSERT INTO ticket_history_stage(scope,ticket_key,revision,document_json) VALUES($scope,$key,$revision,$json)
            ON CONFLICT(scope,ticket_key) DO UPDATE SET revision=excluded.revision,document_json=excluded.document_json
            """, ("$scope", scope), ("$key", document.Key), ("$revision", revision),
            ("$json", TicketLibraryRules.Serialize(document))), ct);
    }

    internal Task<bool> FinishHistoryDetailAsync(HistorySync state, string key, string stamp, long revision, string proof,
        TicketLibraryDocument? confirmed, CancellationToken ct, string form = "") => Run(c =>
    {
        var scope = state.Scope;
        using var tx = c.BeginTransaction();
        // Clear only our attempt, even if another instance took over during a pause.
        if (Execute(c, tx, """
            DELETE FROM ticket_history_stage WHERE scope=$scope AND ticket_key=$key AND revision=$revision
            AND CASE WHEN json_valid(document_json) THEN json_extract(document_json,'$.confirmationId') END=$proof
            """, ("$scope", scope), ("$key", key), ("$revision", revision), ("$proof", proof)) != 1) return false;
        var current = Read(c, tx, key);
        if (confirmed is null || confirmed.Key != key || confirmed.ConfirmationId != proof
            || !confirmed.DetailComplete || !TicketLibraryRules.IsContentConfirmed(confirmed)
            || (current?.LocalRevision ?? 0) != revision || current is { Conflicts: > 0 }
            || !HistoryQueued(c, tx, state, key, stamp))
        {
            tx.Commit(); return false;
        }

        // Do not infer GLPI version order from the device clock. If a date is
        // missing/ambiguous, only our own original, untouched local observation
        // may be superseded by a newly verified read. Imports, manual reads and
        // conflicts remain subject to the library's existing merge rules.
        TicketLibraryDocument saved;
        if (current is not null && (current.ContentHash != confirmed.ContentHash || current.ConfirmationPending)
            && TicketLibraryRules.CompareVersion(confirmed.Seed, current.Seed) is null or 0
            && (current.Detail is null || OwnHistoryCopy(c, tx, scope, current)))
        {
            if (current.ContentHash != confirmed.ContentHash) AddHistory(c, tx, current, "history-native-refresh");
            confirmed.LocalRevision = checked(revision + 1);
            confirmed.CentralRevision = current.CentralRevision;
            Write(c, tx, confirmed, ct);
            saved = confirmed;
        }
        else
        {
            // Automatic history is local. It does not enqueue a full installation
            // in the optional team outbox on every workstation.
            saved = SaveCore(c, tx, confirmed, revision, ct, queueChanges: false).Document;
        }
        var accepted = saved.Conflicts == 0 && saved.DetailComplete
            && saved.ContentHash == confirmed.ContentHash && TicketLibraryRules.IsContentConfirmed(saved);
        if (accepted && saved.ConfirmationId == proof)
        {
            RecordHistoryOwner(c, tx, scope, saved);
            if (form.Length == 64)
                Execute(c, tx, """
                    INSERT OR REPLACE INTO ticket_history_forms(ticket_key,confirmation,fingerprint) VALUES($k,$proof,$form)
                    """, ("$k", key), ("$proof", proof), ("$form", form));
        }
        // The visibility of this body and its acknowledgement must survive a
        // stop together. An interrupted batch then has only unfinished work.
        if (accepted) AcknowledgeHistory(c, tx, state, key, stamp);
        ct.ThrowIfCancellationRequested();
        tx.Commit(); return accepted;
    }, ct);

    private static void AcknowledgeHistory(SqliteConnection c, SqliteTransaction tx, HistorySync state, string key, string stamp) =>
        Execute(c, tx, """
            UPDATE history_queue SET pending=0,failures=0,retry=0,checked=unixepoch()
            WHERE run=$r AND ticket_key=$k AND stamp=$s AND pending=1
            """, ("$r", state.Run), ("$k", key), ("$s", stamp));

    private static void RecordHistoryOwner(SqliteConnection c, SqliteTransaction tx, string scope, TicketLibraryDocument document) =>
        Execute(c, tx, """
            INSERT INTO ticket_history_owner(ticket_key,scope,confirmation) VALUES($key,$scope,$proof)
            ON CONFLICT(ticket_key) DO UPDATE SET scope=excluded.scope,confirmation=excluded.confirmation
            """, ("$key", document.Key), ("$scope", scope), ("$proof", document.ConfirmationId));

    private static bool OwnHistoryCopy(SqliteConnection c, SqliteTransaction? tx, string scope, TicketLibraryDocument document)
    {
        if (document.Pending || document.CentralRevision != 0 ||
            !document.ConfirmationPending && !TicketLibraryRules.IsContentConfirmed(document)) return false;
        using var owner = Command(c, tx, "SELECT confirmation FROM ticket_history_owner WHERE ticket_key=$key AND scope=$scope",
            ("$key", document.Key), ("$scope", scope));
        return owner.ExecuteScalar() is string confirmation && confirmation == document.ConfirmationId;
    }
}
