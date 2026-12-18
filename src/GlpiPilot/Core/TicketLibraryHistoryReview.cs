using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // Review the previous classifier's hints without opening GLPI. Keep the
    // old vectors available until a replacement is ready in the same commit.
    // Every status is concerned: the short rows of a table now share a passage.
    // The cursor advances with the lot and survives cancellation or shutdown.
    private static bool ReviewHistoryProofs(SqliteConnection c, SqliteTransaction tx, HistorySync state, CancellationToken ct)
    {
        const int batch = 12;
        var rows = new List<(string Key, string Revision)>();
        using (var query = Command(c, tx, """
            SELECT t.ticket_key,t.revision FROM history_bge_review r
            CROSS JOIN history_bge_tickets t ON t.run=r.run
            WHERE r.run=$r AND t.ticket_key>r.after_key AND t.ticket_key<=r.last_key
            ORDER BY t.ticket_key LIMIT $n
            """, ("$r", state.Run), ("$n", batch)))
        using (var reader = query.ExecuteReader())
            while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1)));

        foreach (var (key, revision) in rows)
        {
            ct.ThrowIfCancellationRequested();
            tx.Save("proof");
            try
            {
                var document = Read(c, tx, key);
                if (document == null || document.Installation != state.Installation || document.ContentHash != revision ||
                    !TicketLibraryRules.IsContentConfirmed(document) || !OwnHistoryCopy(c, tx, state.Scope, document))
                    throw new InvalidDataException("La fiche locale doit être vérifiée.");
                if (RequiresReview(c, tx, state.Run, document, ct))
                {
                    RebuildKnowledgeChunks(c, tx, document, ct);
                    Execute(c, tx, "DELETE FROM ticket_library_relais_vectors WHERE source=$k AND published IN (0,1)", ("$k", key));
                    PrepareHistoryTicket(c, tx, state, key, ct);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                ct.ThrowIfCancellationRequested();
                tx.Rollback("proof");
                Execute(c, tx, "DELETE FROM history_bge_tickets WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
            }
            tx.Release("proof");
        }
        if (rows.Count == batch)
        {
            Execute(c, tx, "UPDATE history_bge_review SET after_key=$k,examined=examined+$n WHERE run=$r",
                ("$r", state.Run), ("$k", rows[^1].Key), ("$n", rows.Count));
            return true;
        }
        if (rows.Count != 0 || ScalarLong(c, tx, "SELECT EXISTS(SELECT 1 FROM history_bge_review WHERE run=$r)", ("$r", state.Run)) != 0)
            Execute(c, tx, "DELETE FROM history_bge_review WHERE run=$r", ("$r", state.Run));
        return false;
    }

    private static bool RequiresReview(SqliteConnection c, SqliteTransaction tx, string run,
        TicketLibraryDocument document, CancellationToken ct)
    {
        var flags = new Dictionary<string, bool>(StringComparer.Ordinal);
        using var select = Command(c, tx, """
            SELECT hash,solution FROM history_bge_parts WHERE run=$r AND ticket_key=$k
            """, ("$r", run), ("$k", document.Key));
        using (var reader = select.ExecuteReader())
            while (reader.Read()) flags.Add(reader.GetString(0), reader.GetBoolean(1));
        foreach (var part in HistoryPassages(document, ct))
            if (!flags.Remove(part.Hash, out bool old) || old != part.Solution) return true;
        return flags.Count != 0;
    }
}
