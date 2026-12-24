using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // Leads only. Neither the stored status nor a match in a field authorizes
    // disclosing the ticket. The caller verifies the ID and the live detail.
    internal Task<IReadOnlyList<string>> HistoryIncidentLeadsAsync(string installation, string scope,
        string[] terms, IReadOnlySet<string> alreadyRead, CancellationToken ct, int statuses = 0)
        => Run<IReadOnlyList<string>>(c =>
    {
        CheckObservationScope(installation, scope);
        var tokens = TicketLibrarySearch.MatchTokens(string.Join(" ", terms));
        if (tokens.Length == 0) return [];
        return Interruptible(c, ct, () => HistoryTextMatches(c, installation, scope, tokens, alreadyRead, statuses, ct));
    }, ct);

    private static IReadOnlyList<string> HistoryTextMatches(SqliteConnection c, string installation, string scope,
        string[] tokens, IReadOnlySet<string> alreadyRead, int statuses, CancellationToken ct)
    {
        const int candidates = 24;
        var ids = new List<string>();
        var seen = new HashSet<string>(alreadyRead, StringComparer.Ordinal);
        using var tx = c.BeginTransaction(deferred: true);
        if (ScalarLong(c, tx, "SELECT EXISTS(SELECT 1 FROM ticket_history_owner)") == 0) return [];
        var literal = tokens.Select(TicketLibrarySearch.QuoteTerm).ToArray();
        // Prefer all words in the same event. Also find an error code in a task
        // when the application is named only in the title or another follow-up.
        Collect(string.Join(" AND ", literal), false);
        if (ids.Count < candidates && literal.Length > 1)
            Collect(string.Join(" OR ", literal), true);
        return ids;

        void Collect(string match, bool acrossEvents)
        {
            ct.ThrowIfCancellationRequested();
            // The MATCH arguments are quoted literals. Only generated parameter
            // numbers enter the statement. Each arm retains the same ticket key.
            var intersection = !acrossEvents ? "" : "AND c.ticket_key IN (" +
                string.Join(" INTERSECT ", literal.Select((_, i) =>
                    "SELECT a.ticket_key FROM ticket_library_fts JOIN ticket_library_chunks a ON a.chunk_id=ticket_library_fts.rowid " +
                    "WHERE ticket_library_fts MATCH $word" + i)) + ")";
            using var command = Command(c, tx, $"""
                SELECT t.ticket_key,i.ticket_id FROM ticket_library_fts
                CROSS JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid
                CROSS JOIN ticket_history_owner h ON h.ticket_key=c.ticket_key
                CROSS JOIN ticket_library_tickets t ON t.ticket_key=h.ticket_key
                CROSS JOIN history_queue q ON q.ticket_key=t.ticket_key AND q.pending=0
                CROSS JOIN history_pass p ON p.run=q.run AND p.scope=h.scope
                CROSS JOIN ticket_search_index_rows i ON i.run_id=p.run AND i.ticket_key=q.ticket_key
                WHERE ticket_library_fts MATCH $match AND h.scope=$scope AND t.installation=$installation
                  AND ($states=0 OR (t.status_code BETWEEN 1 AND 6 AND ($states & (1 << t.status_code)) != 0))
                  AND CASE WHEN json_valid(c.citation_json) THEN
                       json_extract(c.citation_json,'$.sectionKey')<>'index'
                       AND COALESCE(json_extract(c.citation_json,'$.isAdministrativeClosure'),0)=0
                       AND json_extract(c.citation_json,'$.contentHash')=t.content_hash ELSE 0 END
                  AND t.detail_complete=1 AND t.details_current=1 AND t.central_revision=0
                  AND CASE WHEN json_valid(t.document_json) THEN {CaptureConfirmedContentSql}
                       AND h.confirmation=json_extract(t.document_json,'$.confirmationId') ELSE 0 END
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_outbox o WHERE o.ticket_key=t.ticket_key)
                {intersection}
                ORDER BY ticket_library_fts.rank
                """, ("$match", match), ("$scope", scope), ("$installation", installation), ("$states", statuses));
            if (acrossEvents)
                for (int i = 0; i < literal.Length; i++) command.Parameters.AddWithValue("$word" + i, literal[i]);
            using var reader = command.ExecuteReader();
            while (ids.Count < candidates && reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var id = reader.GetString(1);
                if (id.Length is 0 or > 20 || id[0] == '0' || !id.All(char.IsAsciiDigit) || seen.Contains(id) || RelaisExamVeil.Hides(id)) continue;
                if (reader.GetString(0) != ObjectIdentity.Key(installation + "/front/ticket.form.php?id=" + id, "Ticket", id)) continue;
                seen.Add(id);
                ids.Add(id);
            }
        }
    }
}
