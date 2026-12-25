using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>A solved ticket the search by meaning should know. Published tells the vector kept for an audience limited to published
/// solutions, made of those alone; Current, that the vector matches the ticket as it is now.</summary>
internal sealed record RelaisVectorWanted(string Key, string Installation, bool Published, bool Current);

/// <summary>The vector of one text: a ticket, or a sheet of the application.</summary>
internal sealed record RelaisVectorRow(string Source, bool Published, string ContentHash, byte[] Vector);

/// <summary>A ticket not settled yet, its number in GLPI, and the vector of what it describes.</summary>
internal sealed record RelaisOpenVector(string Key, long Number, byte[] Vector);

public sealed partial class TicketLibraryStore
{
    // Made from the tickets and made again when lost: neither exported nor synchronized. A sheet of the application has its row too.
    private const string RelaisVectorSchemaSql = """
        CREATE TABLE IF NOT EXISTS ticket_library_relais_vectors (
          source TEXT NOT NULL,published INTEGER NOT NULL,content_hash TEXT NOT NULL,model TEXT NOT NULL,vector BLOB NOT NULL,
          PRIMARY KEY(source,published));
        CREATE INDEX IF NOT EXISTS ticket_library_relais_vectors_model
          ON ticket_library_relais_vectors(model,published,source,content_hash);
        CREATE TRIGGER IF NOT EXISTS ticket_library_relais_vectors_ad AFTER DELETE ON ticket_library_tickets BEGIN
          DELETE FROM ticket_library_relais_vectors WHERE source=old.ticket_key; END;
        """;

    internal static void InitializeRelaisVectors(SqliteConnection connection, SqliteTransaction transaction) => Execute(connection, transaction, RelaisVectorSchemaSql);

    /// <summary>Every solved ticket that records a solution, the most recent first, and again for those whose solution is published.</summary>
    internal Task<List<RelaisVectorWanted>> RelaisVectorsWantedAsync(string model, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, """
            WITH solved AS MATERIALIZED (
              SELECT t.ticket_key,t.installation,t.content_hash,t.rowid AS position,
                 MAX(CASE WHEN json_extract(c.citation_json,'$.isSolution')=1 THEN COALESCE(json_extract(c.citation_json,'$.isPublicSolution'),0) ELSE 0 END) AS published
              FROM ticket_library_tickets t JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key
              WHERE t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
                AND (json_extract(c.citation_json,'$.isSolution')=1 OR json_extract(c.citation_json,'$.resolutionOrigin') IN ('Suivi','Tâche'))
              GROUP BY t.ticket_key
            ), wanted AS (
              SELECT ticket_key,installation,content_hash,position,0 AS audience FROM solved
              UNION ALL SELECT ticket_key,installation,content_hash,position,1 FROM solved WHERE published=1
            )
            SELECT w.ticket_key,w.installation,w.audience,v.source IS NOT NULL
            FROM wanted w LEFT JOIN ticket_library_relais_vectors v
              ON v.source=w.ticket_key AND v.published=w.audience AND v.content_hash=w.content_hash AND v.model=$model
            ORDER BY w.audience,w.position DESC
            """, ("$model", model));
        return Interruptible(c, ct, () =>
        {
            var wanted = new List<RelaisVectorWanted>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); wanted.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) == 1, reader.GetInt64(3) == 1)); }
            return wanted;
        });
    }, ct);

    /// <summary>Keeps vectors. One whose ticket has changed meanwhile is dropped: it will be made again from the new content.</summary>
    internal Task RelaisSaveVectorsAsync(string model, IReadOnlyList<RelaisVectorRow> rows, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            Execute(c, tx, """
                INSERT INTO ticket_library_relais_vectors(source,published,content_hash,model,vector)
                SELECT $source,$published,$hash,$model,$vector
                WHERE $source LIKE 'fiche:%' OR EXISTS (SELECT 1 FROM ticket_library_tickets WHERE ticket_key=$source AND content_hash=$hash)
                ON CONFLICT(source,published) DO UPDATE SET content_hash=excluded.content_hash,model=excluded.model,vector=excluded.vector
                """, ("$source", row.Source), ("$published", row.Published ? 1 : 0), ("$hash", row.ContentHash), ("$model", model), ("$vector", row.Vector));
        }
        tx.Commit();
        return true;
    }, ct);

    /// <summary>The solved tickets whose vector is current, the closest to the question first.</summary>
    internal Task<List<(string Key, double Closeness)>> RelaisClosestAsync(string installation, string model, byte[] question, CancellationToken ct, bool publicOnly = false) => Run(c =>
    {
        var ready = WordsReady(c);
        using var command = Command(c, null, $"""
            SELECT t.ticket_key,v.vector FROM ticket_library_relais_vectors v {(ready ? "NOT INDEXED CROSS JOIN relais_words_ticket" : "JOIN ticket_library_tickets")} t ON t.ticket_key=v.source
            WHERE v.model=$model AND v.published=$published AND v.content_hash=t.content_hash AND t.installation=$installation
              AND t.status_code IN (5,6){(ready ? "" : " AND t.details_current=1 AND t.detail_complete=1")}
              AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
            """, ("$model", model), ("$published", publicOnly ? 1 : 0), ("$installation", installation));
        return Interruptible(c, ct, () =>
        {
            var closest = new List<(string Key, double Closeness)>();
            var comparison = question.Length == 1024 ? new RelaisVectors.IndexQuery(question) : null;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var key = reader.GetString(0);
                if (RelaisExamVeil.HidesKey(key)) continue;
                var bytes = SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 1);
                var score = comparison?.Compare(bytes) ?? RelaisVectors.Cosine(question, bytes);
                closest.Add((key, score));
            }
            reader.Close();
            if (!publicOnly) MergeOfflinePassages(c, installation, model, question, SolvedStatuses, RelaisThresholds.Depth, closest, ct);
            return closest.OrderByDescending(x => x.Closeness).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        });
    }, ct);

    // What a ticket describes, solved or not, has a row of its own: the search for a solution never reads it.
    private const int DescriptionAudience = 2;
    private const string Described = "t.details_current=1 AND t.detail_complete=1 AND json_extract(t.document_json,'$.confirmedContentHash')=t.content_hash " +
        "AND length(json_extract(t.document_json,'$.confirmationId'))=32";
    internal const string RelaisClosestDescriptionsSql = "SELECT t.ticket_key,v.vector FROM ticket_library_relais_vectors v JOIN ticket_library_tickets t ON t.ticket_key=v.source " +
        "WHERE v.model=$model AND v.published=$audience AND v.content_hash=t.content_hash AND t.installation=$installation AND " + Described +
        InStatuses;
    private const string InStatuses = " AND ($statuses=0 OR ($statuses & (1 << t.status_code)) != 0)";
    // Solved tickets alone: the narrow table already holds those that are confirmed, without opening a single document.
    // Almost every vector is read: following their table on the disk costs less than following an index that points everywhere in it.
    private const int SolvedStatuses = 1 << 5 | 1 << 6;
    private const string ClosestSolvedSql = "SELECT t.ticket_key,v.vector FROM ticket_library_relais_vectors v NOT INDEXED CROSS JOIN relais_words_ticket t ON t.ticket_key=v.source " +
        "WHERE v.model=$model AND v.published=$audience AND v.content_hash=t.content_hash AND t.installation=$installation" + InStatuses;

    /// <summary>Every confirmed ticket whose description has no current vector, the most recent first.</summary>
    internal Task<List<string>> RelaisDescriptionsWantedAsync(string model, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT t.ticket_key FROM ticket_library_tickets t WHERE " + Described +
            " AND NOT EXISTS (SELECT 1 FROM ticket_library_relais_vectors v WHERE v.source=t.ticket_key AND v.published=$audience AND v.content_hash=t.content_hash AND v.model=$model)" +
            " ORDER BY t.rowid DESC", ("$audience", DescriptionAudience), ("$model", model));
        return Interruptible(c, ct, () =>
        {
            var wanted = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); wanted.Add(reader.GetString(0)); }
            return wanted;
        });
    }, ct);

    internal Task RelaisSaveDescriptionsAsync(string model, IReadOnlyList<RelaisVectorRow> rows, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        foreach (var row in rows)
            Execute(c, tx, """
                INSERT INTO ticket_library_relais_vectors(source,published,content_hash,model,vector)
                SELECT $source,$audience,$hash,$model,$vector
                WHERE EXISTS (SELECT 1 FROM ticket_library_tickets WHERE ticket_key=$source AND content_hash=$hash)
                ON CONFLICT(source,published) DO UPDATE SET content_hash=excluded.content_hash,model=excluded.model,vector=excluded.vector
                """, ("$source", row.Source), ("$audience", DescriptionAudience), ("$hash", row.ContentHash), ("$model", model), ("$vector", row.Vector));
        tx.Commit();
        return true;
    }, ct);

    /// <summary>The tickets of these states, or of any, whose description is the closest to the request, the closest first.</summary>
    internal Task<List<string>> RelaisClosestDescriptionsAsync(string installation, string model, byte[] request, IReadOnlyList<int> statuses, int limit, CancellationToken ct) => Run(c =>
    {
        var asked = statuses.Aggregate(0, (mask, code) => mask | 1 << code);
        using var command = Command(c, null, asked != 0 && (asked & ~SolvedStatuses) == 0 && WordsReady(c) ? ClosestSolvedSql : RelaisClosestDescriptionsSql,
            ("$model", model), ("$audience", DescriptionAudience), ("$installation", installation), ("$statuses", asked));
        return Interruptible(c, ct, () =>
        {
            if (limit <= 0) return new List<string>();
            var comparison = request.Length == 1024 ? new RelaisVectors.IndexQuery(request) : null;
            // Only the top descriptions can survive the merge with passage hits.
            // Keep the original ordinal tie breaker even at the cut.
            var nearest = new SortedSet<(string Key, double Closeness)>(
                Comparer<(string Key, double Closeness)>.Create((a, b) =>
                {
                    var order = b.Closeness.CompareTo(a.Closeness);
                    return order != 0 ? order : string.CompareOrdinal(a.Key, b.Key);
                }));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var bytes = SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 1);
                var score = comparison?.Compare(bytes) ?? RelaisVectors.Cosine(request, bytes);
                if (nearest.Count == limit && score < nearest.Max.Closeness || RelaisExamVeil.HidesKey(reader.GetString(0))) continue;
                nearest.Add((reader.GetString(0), score));
                if (nearest.Count > limit) nearest.Remove(nearest.Max);
            }
            reader.Close();
            var closest = nearest.ToList();
            MergeOfflinePassages(c, installation, model, request, asked, limit, closest, ct);
            return closest.OrderByDescending(x => x.Closeness).ThenBy(x => x.Key, StringComparer.Ordinal).Take(limit).Select(x => x.Key).ToList();
        });
    }, ct);

    // The site and the state come first: the few open tickets are read, and not every vector of the library.
    private const string OpenTicketsSql = "SELECT t.ticket_key,t.title,v.vector FROM ticket_library_tickets t LEFT JOIN ticket_library_relais_vectors v " +
        "ON v.source=t.ticket_key AND v.published=$audience AND v.model=$model AND v.content_hash=t.content_hash " +
        "WHERE t.installation=$installation AND t.status_code IN (1,2,3,4) AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)";

    /// <summary>The tickets not settled yet, as this computer keeps them, each with its closeness to the question when its description has a vector.</summary>
    internal Task<List<(string Key, string Title, double? Closeness)>> RelaisOpenTicketsAsync(string installation, string model, byte[]? question, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, OpenTicketsSql + RelaisExamVeil.Filter("t.ticket_key"), ("$audience", DescriptionAudience), ("$model", model), ("$installation", installation));
        return Interruptible(c, ct, () =>
        {
            var comparison = question is { Length: 1024 } ? new RelaisVectors.IndexQuery(question) : null;
            var open = new List<(string, string, double?)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                double? closeness = null;
                if (question is not null && !reader.IsDBNull(2))
                {
                    var bytes = SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 2);
                    closeness = comparison?.Compare(bytes) ?? RelaisVectors.Cosine(question, bytes);
                }
                open.Add((reader.GetString(0), reader.GetString(1), closeness));
            }
            return open;
        });
    }, ct);

    /// <summary>The last tickets that GLPI numbered, among those this computer keeps, that are not settled and whose description has a vector. With them, the
    /// highest number known here, settled or not.</summary>
    internal Task<(long Highest, List<RelaisOpenVector> Open)> RelaisLatestOpenAsync(string installation, string model, int numbers, CancellationToken ct) => Run(c =>
    {
        // A key ends with the number of its ticket. The index of the states holds the keys: no document is opened.
        var from = TicketPrefix(installation).Length + 1;
        using var last = Command(c, null, "SELECT MAX(CAST(substr(ticket_key,$from) AS INTEGER)) FROM ticket_library_tickets WHERE installation=$installation", ("$from", from), ("$installation", installation));
        using var command = Command(c, null, "SELECT t.ticket_key,CAST(substr(t.ticket_key,$from) AS INTEGER) number,v.vector FROM ticket_library_tickets t JOIN ticket_library_relais_vectors v " +
            "ON v.source=t.ticket_key AND v.published=$audience AND v.model=$model AND v.content_hash=t.content_hash " +
            "WHERE t.installation=$installation AND t.status_code IN (1,2,3,4) AND number>$after AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)",
            ("$from", from), ("$audience", DescriptionAudience), ("$model", model), ("$installation", installation));
        return Interruptible(c, ct, () =>
        {
            var highest = last.ExecuteScalar() is long number ? number : 0;
            command.Parameters.AddWithValue("$after", highest - numbers);
            var open = new List<RelaisOpenVector>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); open.Add(new(reader.GetString(0), reader.GetInt64(1), (byte[])reader[2])); }
            return (highest, open);
        });
    }, ct);

    /// <summary>Of the tickets that GLPI numbered just before this one, settled or not, how many have a vector here, and how many of those are as close to it.</summary>
    internal Task<(int Known, int Same)> RelaisUsualAsync(string installation, string model, long before, int numbers, byte[] told, double close, CancellationToken ct) => Run(c =>
    {
        if (before <= 1) return (0, 0);
        // Each number is a key of the table: the library is not read from end to end.
        using var command = Command(c, null, "WITH RECURSIVE past(number) AS (SELECT $last UNION ALL SELECT number-1 FROM past WHERE number>$first) " +
            "SELECT v.vector FROM past CROSS JOIN ticket_library_relais_vectors v ON v.source=$prefix||past.number AND v.published=$audience WHERE v.model=$model",
            ("$last", before - 1), ("$first", Math.Max(1, before - numbers)), ("$prefix", TicketPrefix(installation)), ("$audience", DescriptionAudience), ("$model", model));
        return Interruptible(c, ct, () =>
        {
            var (known, same) = (0, 0);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested(); known++;
                if (RelaisVectors.Cosine(told, SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 0)) >= close) same++;
            }
            return (known, same);
        });
    }, ct);
    private static string TicketPrefix(string installation) => ObjectIdentity.Key(installation, "Ticket", "1")[..^1];

    /// <summary>The vectors of the sheets of the application, by their key.</summary>
    internal Task<Dictionary<string, RelaisVectorRow>> RelaisSheetVectorsAsync(string model, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT source,content_hash,vector FROM ticket_library_relais_vectors WHERE model=$model AND source LIKE 'fiche:%'", ("$model", model));
        var rows = new Dictionary<string, RelaisVectorRow>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read()) rows[reader.GetString(0)] = new(reader.GetString(0), false, reader.GetString(1), reader.GetFieldValue<byte[]>(2));
        return rows;
    }, ct);
}
