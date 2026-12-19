using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>Retrieve lexical families across the index, then check what their own descriptions actually say.</summary>
internal static class RelaisIncidentDescriptions
{
    // Verbs and their nominal forms often differ between the operator's question and a reported symptom.
    // Prefixes are literals used only for the listed families. Other terms keep the shared GLPI vocabulary.
    private static readonly string[][] Families = [
        ["redemarr", "relanc", "reboot"], ["reinitialis", "reset"], ["reconnect", "reconnexion"], ["install"],
        ["deconnect", "deconnexion", "coupur", "coup"], ["recev", "recep", "recoi", "recu"]
    ];

    private static string[]? Family(string key) => Families.FirstOrDefault(group => group.Any(prefix =>
        prefix == "coup" ? key is "coup" or "coupe" or "coupent" : key.StartsWith(prefix, StringComparison.Ordinal)));

    internal static bool IsEvent(string term) => Family(term) is not null;
    private static readonly string[] Recent = ["recent", "nouvel", "nouveau", "modern"];
    private static readonly string[] Previous = ["ancien", "precedent", "anterieur"];
    private static string[]? Forms(string key) => Family(key) ?? (Recent.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)) ? Recent : Previous.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)) ? Previous : null);
    internal static string Key(string term) => Forms(term)?[0] ?? term;
    internal static string Match(TicketLibraryResolutionService.RelaisTerm term) => string.Join(" OR ", JoinedWords(term).Select(TicketLibrarySearch.QuoteTerm)
        .Prepend(Forms(term.Key) is { } family ? string.Join(" OR ", family.Select(p => TicketLibrarySearch.QuoteTerm(p) + "*"))
            : TicketLibraryResolutionService.RelaisFts(term.Text)).Where(part => part.Length > 0));

    private static string[] JoinedWords(TicketLibraryResolutionService.RelaisTerm term) => term.Joined.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>What a ticket that writes two words of the request as one holds of it.</summary>
    internal static ILookup<string, string> Joined(IEnumerable<TicketLibraryResolutionService.RelaisTerm> terms) => terms
        .SelectMany(term => JoinedWords(term).Select(word => (Word: word, Key: Key(term.Key))))
        .ToLookup(x => x.Word, x => x.Key, StringComparer.Ordinal);

    internal sealed record Extract(string Text, IReadOnlySet<string> Keys)
    {
        internal int Start { get; init; }
    }

    // Shared positions expose starts only; recover each complete surface form before clipping.
    private static readonly Regex Surface = new(@"\G(?:\bmots?\s+de\s+passe\b|[\p{L}\p{N}]+(?:[-_][\p{L}\p{N}]+)*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The start of a description that shares no word with the request, as it is written.</summary>
    internal static string Start(string text)
    {
        text = text.Trim();
        if (text.Length <= 320) return text;
        var end = text.LastIndexOfAny([' ', '\n'], 320);
        return text[..(end > 160 ? end : char.IsHighSurrogate(text[319]) ? 319 : 320)].TrimEnd();
    }

    // Keep an exact, bounded span in which the incident words occur together. The same span is shown and scored.
    internal static Extract Best(string text, IReadOnlySet<string> requested, ILookup<string, string>? joined = null)
    {
        const int limit = 320;
        var hits = TicketLibraryResolutionService.RelaisWordPositions(text)
            .SelectMany(p => (joined?[p.Word] ?? []).Append(Key(p.Key)).Distinct().Select(key => (p.Start, Key: key)))
            .Where(p => requested.Contains(p.Key))
            .Select(p => (p.Start, End: p.Start + Surface.Match(text, p.Start).Length, p.Key)).ToList();
        var best = new Extract("", new HashSet<string>());
        var bestWidth = int.MaxValue;
        for (var i = 0; i < hits.Count; i++)
        {
            var first = hits[i].Start;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var last = first;
            var requiredEnd = first;
            for (var j = i; j < hits.Count && hits[j].Start < first + limit; j++)
                if (hits[j].End <= first + limit && keys.Add(hits[j].Key))
                {
                    last = hits[j].Start;
                    requiredEnd = Math.Max(requiredEnd, hits[j].End);
                }
            if (keys.Count == 0 || keys.Count < best.Keys.Count || keys.Count == best.Keys.Count && last - first >= bestWidth) continue;
            // Reserve the complete occurrences before spending the remaining room on context.
            var start = first;
            var context = Math.Min(72, limit - (requiredEnd - first));
            while (start > 0 && first - start < context && text[start - 1] is not ('\n' or '.' or '!' or '?')) start--;
            if (start > 0 && !char.IsWhiteSpace(text[start - 1]) && !char.IsWhiteSpace(text[start]))
                while (start < first && !char.IsWhiteSpace(text[start])) start++;
            var end = Math.Min(text.Length, start + limit);
            var cut = end;
            while (cut < text.Length && cut > requiredEnd && !char.IsWhiteSpace(text[cut]) && !char.IsWhiteSpace(text[cut - 1])) cut--;
            if (cut == text.Length || char.IsWhiteSpace(text[cut]) || char.IsWhiteSpace(text[cut - 1])) end = cut;
            if (end < text.Length && end > requiredEnd && char.IsHighSurrogate(text[end - 1])) end--;
            // End at a sentence boundary after the last useful word when one is available.
            var boundary = text.IndexOfAny(['\n', '.', '!', '?'], requiredEnd, end - requiredEnd);
            if (boundary >= requiredEnd && (boundary + 1 == text.Length || char.IsWhiteSpace(text[boundary + 1]))) end = boundary + 1;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            best = new Extract(text[start..end], keys) { Start = start };
            bestWidth = last - first;
        }
        return best;
    }
}

public sealed partial class TicketLibraryStore
{
    private const string Confirmed = "t.installation=$site AND t.details_current=1 AND t.detail_complete=1 AND " + ConfirmedSql;

    // Open tickets are a few hundred among all those solved. Their passages are listed first: a common word is then looked for there, instead of
    // reading the text of every ticket that ever held it.
    private const string OpenPassages = "WITH open AS MATERIALIZED (SELECT c.chunk_id AS chunk,t.ticket_key FROM " + StateSql +
        " CROSS JOIN ticket_library_chunks c INDEXED BY ticket_library_chunk_key ON c.ticket_key=t.ticket_key WHERE " + Confirmed +
        " AND ($statuses & (1 << t.status_code)) != 0)";
    private const string InOpenPassages = " FROM ticket_library_fts CROSS JOIN open o ON o.chunk=ticket_library_fts.rowid WHERE ticket_library_fts MATCH ";

    private static bool OnlyOpen(IReadOnlyList<int> statuses) => statuses.Count > 0 && statuses.All(code => code is >= 1 and <= 4);

    internal Task<List<string>> IncidentCandidateKeysAsync(string installation, IReadOnlyList<string> patterns,
        IReadOnlyList<int> statuses, CancellationToken ct) => Run(connection =>
    {
        if (patterns.Count == 0) return new List<string>();
        var open = OnlyOpen(statuses);
        var parameters = new List<(string, object?)> { ("$site", installation), ("$statuses", statuses.Aggregate(0, (mask, code) => mask | 1 << code)) };
        var sets = new List<string>();
        // Each family contributes at most one hit per document, regardless of how often the word is repeated.
        for (var i = 0; i < patterns.Count; i++)
        {
            var name = "$term" + i;
            sets.Add((open ? "SELECT DISTINCT o.ticket_key" + InOpenPassages
                : "SELECT DISTINCT c.ticket_key FROM ticket_library_fts JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid WHERE ticket_library_fts MATCH ") + name);
            parameters.Add((name, patterns[i]));
        }
        var hits = "hits AS (" + string.Join(" UNION ALL ", sets) + ") ";
        var sql = open ? OpenPassages + "," + hits + "SELECT ticket_key FROM hits GROUP BY ticket_key ORDER BY COUNT(*) DESC,ticket_key LIMIT 100"
            : "WITH " + hits + "SELECT h.ticket_key FROM hits h CROSS JOIN " + StateSql + " ON t.ticket_key=h.ticket_key WHERE " + Confirmed +
            " AND ($statuses=0 OR ($statuses & (1 << t.status_code)) != 0) GROUP BY h.ticket_key ORDER BY COUNT(*) DESC,h.ticket_key LIMIT 100";
        using var cmd = Command(connection, null, sql, parameters.ToArray());
        return Interruptible(connection, ct, () => Keys(cmd, ct));
    }, ct);

    /// <summary>The tickets of these states that best hold the very words of the request, in the order of the search of the library.</summary>
    internal async Task<List<string>> IncidentLiteralKeysAsync(string installation, string text, IReadOnlyList<int> statuses, int limit, CancellationToken ct)
    {
        if (!OnlyOpen(statuses) || TicketLibrarySearch.NumericIdentifier(text).Length > 0)
            return (await SearchAsync(new() { Installation = installation, Text = text, Limit = limit }, ct).ConfigureAwait(false)).Rows.Select(row => row.Key).ToList();
        var tokens = TicketLibrarySearch.MatchTokens(text);
        if (tokens.Length == 0) return [];
        var literals = tokens.Select(TicketLibrarySearch.QuoteTerm).ToArray();
        var all = literals.Length > 1 ? string.Join(" AND ", literals) : "";
        var related = TicketLibraryResolutionService.RelatedPassageQuery(tokens);
        var sql = OpenPassages + ",scored AS MATERIALIZED (SELECT o.ticket_key,bm25(ticket_library_fts) AS score" + InOpenPassages + "$match)" +
            ",best AS MATERIALIZED (SELECT ticket_key,MIN(score) AS score FROM scored GROUP BY ticket_key)" +
            (all.Length > 0 ? ",whole AS MATERIALIZED (SELECT DISTINCT o.ticket_key" + InOpenPassages + "$all)" : "") +
            (related.Length > 0 ? ",kin AS MATERIALIZED (SELECT DISTINCT o.ticket_key" + InOpenPassages + "$related)" : "") +
            " SELECT b.ticket_key FROM best b CROSS JOIN ticket_library_tickets t ON t.ticket_key=b.ticket_key ORDER BY " +
            (all.Length > 0 ? "b.ticket_key IN (SELECT ticket_key FROM whole) DESC," : "") +
            (related.Length > 0 ? "b.ticket_key IN (SELECT ticket_key FROM kin) DESC," : "") +
            "b.score,t.title COLLATE NOCASE,b.ticket_key LIMIT $limit";
        return await Run(connection =>
        {
            using var cmd = Command(connection, null, sql, ("$site", installation), ("$statuses", statuses.Aggregate(0, (mask, code) => mask | 1 << code)),
                ("$match", string.Join(" OR ", literals)), ("$all", all), ("$related", related), ("$limit", limit));
            return Interruptible(connection, ct, () => Keys(cmd, ct));
        }, ct).ConfigureAwait(false);
    }

    private static List<string> Keys(SqliteCommand command, CancellationToken ct)
    {
        using var reader = command.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); keys.Add(reader.GetString(0)); }
        return keys;
    }

    /// <summary>How many confirmed tickets of the installation contain each pattern, and how many confirmed tickets it holds. Whoever only asks
    /// whether a word is rare says from how many tickets on it is common: the count stops just after.</summary>
    internal Task<(int Total, List<int> Counts)> IncidentTermCountsAsync(string installation, IReadOnlyList<string> patterns, CancellationToken ct,
        Func<int, int>? common = null) => Run(connection => Interruptible(connection, ct, () =>
    {
        using var all = Command(connection, null, "SELECT COUNT(*) FROM " + StateSql + " WHERE " + Confirmed, ("$site", installation));
        var total = Convert.ToInt32(all.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        var enough = common is null ? -1 : common(total) + 1;
        var counts = new List<int>();
        foreach (var pattern in patterns)
        {
            ct.ThrowIfCancellationRequested();
            using var cmd = Command(connection, null, "SELECT COUNT(*) FROM (SELECT DISTINCT c.ticket_key FROM ticket_library_fts " +
                "CROSS JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid CROSS JOIN " + StateSql + " ON t.ticket_key=c.ticket_key " +
                "WHERE ticket_library_fts MATCH $term AND " + Confirmed + " LIMIT $enough)", ("$site", installation), ("$term", pattern), ("$enough", enough));
            counts.Add(Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        }
        return (total, counts);
    }), ct);
}
