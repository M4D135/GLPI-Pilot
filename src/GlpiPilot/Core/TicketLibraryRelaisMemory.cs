using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    /// <summary>Whether the kept tickets of an installation hold a sentence: a long row of its words in their order, or the whole of it as a
    /// sentence of its own when it is short. For an end user, only what was published to them is looked at.</summary>
    internal Task<bool> RelaisSaysAsync(string installation, IReadOnlyCollection<string> sentences, bool publicOnly, CancellationToken ct) => Run(c =>
    {
        foreach (var sentence in sentences)
        {
            var words = RelaisMemoryRules.Words(sentence);
            if (words.Length < RelaisMemoryThresholds.CopiedWords) continue;
            var whole = string.Join(' ', words);
            var brief = words.Length < RelaisMemoryThresholds.CopiedRow;
            foreach (var part in (brief ? [whole] : RelaisMemoryRules.Rows(words)).Chunk(32))
            {
                using var command = Command(c, null, """
                    SELECT k.body FROM ticket_library_fts f JOIN ticket_library_chunks k ON k.chunk_id=f.rowid JOIN ticket_library_tickets t ON t.ticket_key=k.ticket_key
                    WHERE ticket_library_fts MATCH $query AND t.installation=$installation AND ($publicOnly=0 OR json_extract(k.citation_json,'$.isPublicSolution')=1) LIMIT 60
                    """, ("$query", string.Join(" OR ", part.Select(row => "\"" + row + "\""))), ("$installation", installation), ("$publicOnly", publicOnly));
                if (Interruptible(c, ct, () =>
                {
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                        if (!brief || reader.GetString(0).Split('\n', '.', '!', '?', ';', ':').Append(reader.GetString(0)).Any(line => RelaisMemoryRules.Fold(line) == whole)) return true;
                    return false;
                })) return true;
            }
        }
        return false;
    }, ct);
}
