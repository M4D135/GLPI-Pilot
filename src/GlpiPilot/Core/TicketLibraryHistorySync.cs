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

    internal Task<TicketLibraryDocument?> ReadHistoryStageAsync(string scope, string key, long revision, CancellationToken ct) =>
        Run(c =>
        {
            using var command = Command(c, null, """
                SELECT document_json FROM ticket_history_stage
                WHERE scope=$scope AND ticket_key=$key AND revision=$revision
                """, ("$scope", scope), ("$key", key), ("$revision", revision));
            return command.ExecuteScalar() is string json ? TicketLibraryRules.Deserialize(json) : null;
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

    internal Task<bool> FinishHistoryDetailAsync(string scope, string key, long revision, string proof,
        TicketLibraryDocument? confirmed, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        // Clear only our attempt, even if another instance took over during a pause.
        if (Execute(c, tx, """
            DELETE FROM ticket_history_stage WHERE scope=$scope AND ticket_key=$key AND revision=$revision
            AND json_extract(document_json,'$.confirmationId')=$proof
            """, ("$scope", scope), ("$key", key), ("$revision", revision), ("$proof", proof)) != 1) return false;
        var current = Read(c, tx, key);
        if (confirmed is null || confirmed.Key != key || confirmed.ConfirmationId != proof
            || !confirmed.DetailComplete || !TicketLibraryRules.IsContentConfirmed(confirmed)
            || (current?.LocalRevision ?? 0) != revision || current is { Conflicts: > 0 })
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
            RecordHistoryOwner(c, tx, scope, saved);
        ct.ThrowIfCancellationRequested();
        tx.Commit(); return accepted;
    }, ct);

    private static void RecordHistoryOwner(SqliteConnection c, SqliteTransaction tx, string scope, TicketLibraryDocument document) =>
        Execute(c, tx, """
            INSERT INTO ticket_history_owner(ticket_key,scope,confirmation) VALUES($key,$scope,$proof)
            ON CONFLICT(ticket_key) DO UPDATE SET scope=excluded.scope,confirmation=excluded.confirmation
            """, ("$key", document.Key), ("$scope", scope), ("$proof", document.ConfirmationId));

    private static bool OwnHistoryCopy(SqliteConnection c, SqliteTransaction tx, string scope, TicketLibraryDocument document)
    {
        if (document.Pending || document.CentralRevision != 0 ||
            !document.ConfirmationPending && !TicketLibraryRules.IsContentConfirmed(document)) return false;
        using var owner = Command(c, tx, "SELECT confirmation FROM ticket_history_owner WHERE ticket_key=$key AND scope=$scope",
            ("$key", document.Key), ("$scope", scope));
        return owner.ExecuteScalar() is string confirmation && confirmation == document.ConfirmationId;
    }
}
