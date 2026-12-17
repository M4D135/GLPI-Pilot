using System.Text.Json;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // A second, short snapshot prevents a now-obsolete preliminary hit from being
    // presented as a confirmed solution. No body/chunk collection leaves this method.
    internal Task<TicketLibraryResolutionEvidence?> ReadResolutionEvidenceAsync(string key, string text, CancellationToken ct, bool publicOnly = false, string? fts = null)
        => Run<TicketLibraryResolutionEvidence?>(connection =>
        {
            ct.ThrowIfCancellationRequested();
            using var transaction = connection.BeginTransaction(deferred: true);
            var document = Read(connection, transaction, key);
            if (!TicketLibraryResolutionService.Eligible(document)) return null;
            var owner = document!;
            var history = TicketLibraryHistory.Read(owner);
            var citations = new List<TicketLibraryCitation>();
            void ReadCitations(bool remediesOnly, string sql, params (string Name, object? Value)[] parameters)
            {
                using var command = Command(connection, transaction, sql, parameters);
                using var reader = command.ExecuteReader();
                var accepted = 0;
                while (accepted < 2 && reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var json = reader.GetString(0);
                    if (json.Length > 65536) throw new InvalidDataException("Un extrait de bibliothèque dépasse la limite autorisée.");
                    var citation = JsonSerializer.Deserialize<TicketLibraryCitation>(json, TicketLibraryRules.Json)
                        ?? throw new InvalidDataException("Un extrait de bibliothèque est vide.");
                    if (citation.Key != owner.Key || citation.ContentHash != owner.ContentHash || publicOnly && !citation.IsPublicSolution
                        || citation.Ticket != owner.Seed.Ticket || citation.Url != owner.Seed.Ticket.Url
                        || citation.Excerpt.Length > TicketLibrarySearch.ChunkCharacters || citation.SectionKey == "index") continue;
                    TicketLibrarySearch.RecheckSolution(owner, citation);
                    var confirmed = history.Classify(citation, bodyOnly: true);
                    if (!citation.IsSolution && !confirmed && (remediesOnly ||
                        TicketLibrarySearch.TimelineRow(owner, citation) is ["Suivi" or "Tâche" or "Solution", ..])) continue;
                    if (citation.IsAdministrativeClosure || citations.Any(item => item.ChunkKey == citation.ChunkKey)) continue;
                    citation.Current = true;
                    citations.Add(citation);
                    accepted++;
                }
            }
            if (!publicOnly)
                ReadCitations(true, """
                    SELECT citation_json FROM ticket_library_chunks WHERE ticket_key=$key AND (
                        json_extract(citation_json,'$.isSolution')=1
                        OR ($history=1 AND (body GLOB 'Type: Suivi*' OR body GLOB 'Type: Tâche*')))
                    ORDER BY json_extract(citation_json,'$.isSolution') DESC,chunk_id
                    """, ("$key", key), ("$history", history.Any));
            var match = fts ?? TicketLibrarySearch.MatchQuery(text);
            if (match.Length > 0)
                ReadCitations(false, "SELECT c.citation_json FROM ticket_library_fts JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid WHERE ticket_library_fts MATCH $match AND c.ticket_key=$key AND json_extract(c.citation_json,'$.sectionKey')<>'index' AND ($publicOnly=0 OR json_extract(c.citation_json,'$.isPublicSolution')=1) ORDER BY bm25(ticket_library_fts),c.chunk_id", ("$key", key), ("$match", match), ("$publicOnly", publicOnly));
            transaction.Commit();
            return new(new()
            {
                Key = owner.Key, Ticket = owner.Seed.Ticket, Installation = owner.Installation,
                Conflicts = owner.Conflicts, Title = publicOnly ? "" : owner.Seed.Title, Status = owner.Seed.Status, StatusCode = owner.Seed.StatusCode,
                Category = owner.Seed.Category, ReadAt = owner.ReadAt, DetailsCurrent = true, DetailComplete = true
            }, citations);
        }, ct);
}
