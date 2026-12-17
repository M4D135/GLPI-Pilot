using System.IO;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // Private history packs transfer complete, confirmed ticket content only.
    // The title and body are checked separately; a matching ID alone is insufficient.
    private static bool MatchesPackTitle(TicketLibraryDocument document, string key, TicketLibrarySeed seed) =>
        document.Key == key && document.Conflicts == 0 && document.DetailComplete
        && TicketLibraryRules.IsContentConfirmed(document)
        && TicketLibraryAcquisition.Continues(document.ReaderSignature, TicketLibraryAcquisition.ReaderSignature)
        && HistorySeedMatches(seed, document.Seed);

    internal static bool ExportHistoryBody(SqliteConnection source, SqliteTransaction sourceTx, SqliteConnection pack,
        SqliteTransaction packTx, string key, TicketLibrarySeed seed, string scope = "", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var body = Read(source, sourceTx, key);
        if (body is null || !MatchesPackTitle(body, key, seed)
            || scope.Length == 0 || !OwnHistoryCopy(source, sourceTx, scope, body)) return false;
        var json = TicketLibraryRules.Serialize(LibraryBootstrapFormat.Portable(body));
        ct.ThrowIfCancellationRequested();
        return Execute(pack, packTx, "INSERT INTO pack_bodies(ticket_key,document_json) VALUES($key,$json)",
            ("$key", key), ("$json", json)) == 1;
    }

    internal static bool ImportHistoryBody(SqliteConnection local, SqliteTransaction tx, string key,
        TicketLibrarySeed seed, string json, string scope = "", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var body = TicketLibraryRules.Deserialize(json);
        // Only accept the exact portable serialization produced by this format.
        // This rejects shadow/duplicate properties and workstation-specific state.
        if (scope.Length == 0 || !MatchesPackTitle(body, key, seed)
            || body.Pending || body.CentralRevision != 0 || body.LocalRevision != 0
            || TicketLibraryRules.Serialize(body) != json)
            throw new InvalidDataException("La fiche du pack ne correspond pas au titre, à sa version ou au format de confirmation.");
        var existing = Read(local, tx, key);
        if (existing is not null)
        {
            if (existing.Conflicts > 0) return false;
            if (existing.ContentHash == body.ContentHash && TicketLibraryRules.IsContentConfirmed(existing))
                return OwnHistoryCopy(local, tx, scope, existing) && MatchesPackTitle(existing, key, seed);
            if (existing.Pending || existing.ConfirmationPending) return false;
            var merge = TicketLibraryRules.Merge(existing, body);
            // An import cannot erase a newer local read, create a conflict or
            // promote a pending verification to a confirmed observation.
            if (merge.Conflict || merge.Document.ContentHash != body.ContentHash
                || !TicketLibraryRules.IsContentConfirmed(merge.Document)) return false;
            AddHistory(local, tx, existing, "history-pack-import");
        }
        body.LocalRevision = checked((existing?.LocalRevision ?? 0) + 1);
        body.CentralRevision = existing?.CentralRevision ?? 0;
        ct.ThrowIfCancellationRequested();
        Write(local, tx, body, ct);
        RecordHistoryOwner(local, tx, scope, body);
        return true;
    }
}
