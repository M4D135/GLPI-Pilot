using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>What the cache knows of a ticket before GLPI shows it again: its status, whether a repair is documented, and which one.</summary>
internal sealed record HistoryOutline(int? Status, bool Documented, string Title, string Text, string Remedy);

public sealed partial class TicketLibraryStore
{
    // Only to choose which tickets to open first. Nothing of an outline is told, and a ticket without one is read as before: a form still to be
    // read, changed since, in conflict or of another scope has none.
    internal Task<IReadOnlyDictionary<string, HistoryOutline>> HistoryOutlinesAsync(string installation, string scope,
        IReadOnlyCollection<string> ids, CancellationToken ct) => Run<IReadOnlyDictionary<string, HistoryOutline>>(c =>
    {
        CheckObservationScope(installation, scope);
        var found = new Dictionary<string, HistoryOutline>(StringComparer.Ordinal);
        if (ids.Count == 0) return found;
        var keys = System.Text.Json.JsonSerializer.Serialize(ids.Select(id => ObjectIdentity.Key(installation + "/front/ticket.form.php?id=" + id, "Ticket", id)));
        return Interruptible(c, ct, () =>
        {
            using var command = Command(c, null, """
                SELECT t.ticket_id,t.status,t.solutions,l.title,
                  (SELECT group_concat(k.body,char(10)) FROM ticket_library_chunks k WHERE k.ticket_key=t.ticket_key),
                  (SELECT group_concat(s.body,char(10)) FROM ticket_library_chunks s WHERE s.ticket_key=t.ticket_key
                    AND CASE WHEN json_valid(s.citation_json) THEN COALESCE(json_extract(s.citation_json,'$.isAdministrativeClosure'),0)=0
                      AND (json_extract(s.citation_json,'$.isSolution')=1 OR json_extract(s.citation_json,'$.resolutionOrigin') IS NOT NULL) ELSE 0 END)
                FROM json_each($keys) w
                CROSS JOIN history_bge_tickets t ON t.ticket_key=w.value
                CROSS JOIN history_pass h ON h.run=t.run AND h.scope=$scope
                CROSS JOIN ticket_search_index_runs i ON i.run_id=h.run AND i.installation=$installation
                CROSS JOIN ticket_library_tickets l ON l.ticket_key=t.ticket_key AND l.installation=$installation
                WHERE l.detail_complete=1 AND l.details_current=1
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_outbox o WHERE o.ticket_key=t.ticket_key)
                """, ("$keys", keys), ("$scope", scope), ("$installation", installation));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                found[reader.GetString(0)] = new(reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt64(2) > 0, reader.GetString(3),
                    reader.IsDBNull(4) ? "" : reader.GetString(4), reader.IsDBNull(5) ? "" : EventLabels.Replace(reader.GetString(5), ""));
            }
            return (IReadOnlyDictionary<string, HistoryOutline>)found;
        });
    }, ct);

    // « Type: Tâche », « Auteur: … »: only the text of the event says what was done.
    private static readonly Regex EventLabels = new(@"^Type: [^\n]*\n(?:(?!Contenu: )[^\n]*\n){0,4}Contenu: |^(?:Informations|Visibilité): [^\n]*(?:\n|$)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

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
                if (id.Length is 0 or > 20 || id[0] == '0' || !id.All(char.IsAsciiDigit) || seen.Contains(id)) continue;
                if (reader.GetString(0) != ObjectIdentity.Key(installation + "/front/ticket.form.php?id=" + id, "Ticket", id)) continue;
                seen.Add(id);
                ids.Add(id);
            }
        }
    }
}
