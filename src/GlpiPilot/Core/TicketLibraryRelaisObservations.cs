using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // A chat read is neither a generation of the global index nor a library capture.
    // Keep it in the local library database, out of the outbox, imports and coverage counts.
    // The full-text index only supplies leads; it never grants access to a ticket body.
    private const string RelaisObservationReader = "glpi-chat-observed-v1";
    private const string RelaisObservationSchemaSql = """
        CREATE TABLE IF NOT EXISTS ticket_library_relais_observed (
          row_id INTEGER PRIMARY KEY, installation TEXT NOT NULL, scope TEXT NOT NULL, ticket_key TEXT NOT NULL,
          ticket_id TEXT NOT NULL, title TEXT NOT NULL, title_at INTEGER NOT NULL, seed_json TEXT NOT NULL,
          text_hash TEXT NOT NULL, document_json TEXT, body TEXT NOT NULL DEFAULT '',
          UNIQUE(installation,scope,ticket_key));
        CREATE INDEX IF NOT EXISTS ticket_library_relais_observed_id ON ticket_library_relais_observed(installation,scope,ticket_id);
        CREATE INDEX IF NOT EXISTS ticket_library_relais_observed_key ON ticket_library_relais_observed(ticket_key);
        CREATE VIRTUAL TABLE IF NOT EXISTS ticket_library_fts_relais_observed USING fts5(title,body,
          content='ticket_library_relais_observed',content_rowid='row_id',tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS ticket_library_relais_observed_ai AFTER INSERT ON ticket_library_relais_observed BEGIN
          INSERT INTO ticket_library_fts_relais_observed(rowid,title,body) VALUES(new.row_id,new.title,new.body); END;
        CREATE TRIGGER IF NOT EXISTS ticket_library_relais_observed_ad AFTER DELETE ON ticket_library_relais_observed BEGIN
          INSERT INTO ticket_library_fts_relais_observed(ticket_library_fts_relais_observed,rowid,title,body)
          VALUES('delete',old.row_id,old.title,old.body); END;
        CREATE TRIGGER IF NOT EXISTS ticket_library_relais_observed_au AFTER UPDATE OF title,body ON ticket_library_relais_observed
          WHEN old.title<>new.title OR old.body<>new.body BEGIN
          INSERT INTO ticket_library_fts_relais_observed(ticket_library_fts_relais_observed,rowid,title,body)
          VALUES('delete',old.row_id,old.title,old.body);
          INSERT INTO ticket_library_fts_relais_observed(rowid,title,body) VALUES(new.row_id,new.title,new.body); END;
        CREATE TRIGGER IF NOT EXISTS ticket_library_relais_forget AFTER DELETE ON ticket_library_tickets BEGIN
          DELETE FROM ticket_library_relais_observed WHERE ticket_key=old.ticket_key AND installation=old.installation; END;
        """;

    private static void CheckObservationScope(string installation, string scope)
    {
        CheckSearchIndexIdentity(scope, "Périmètre des lectures GLPI", 128);
        if (installation != ObjectIdentity.Installation(installation))
            throw new InvalidDataException("L’installation des lectures GLPI n’est pas canonique.");
    }

    private static TicketLibrarySeed ObservedSeed(string installation, RelaisLiveHit hit, DateTimeOffset at)
    {
        var ticket = new TicketReference(hit.Id, hit.Url);
        if (ObjectIdentity.Installation(hit.Url) != installation || hit.Url != installation + "/front/ticket.form.php?id=" + hit.Id)
            throw new InvalidDataException("Le ticket lu ne correspond pas à cette installation GLPI.");
        var reliable = hit.LastModifiedAt.HasValue && !string.IsNullOrWhiteSpace(hit.LastModifiedRaw);
        return TicketLibraryRules.ValidateSeed(new()
        {
            Ticket = ticket, Title = hit.Title, Status = hit.Status, StatusCode = LibraryCollectionScopePlanner.ParseStatusCode(hit.Status),
            ObservedAt = at, LastModifiedRaw = hit.LastModifiedRaw, LastModifiedAt = reliable ? hit.LastModifiedAt : null,
            LastModifiedReliable = reliable, LastModifiedPrecision = reliable ? "seconds" : "unknown"
        });
    }

    private static SqliteCommand ObserveTitleCommand(SqliteConnection c, SqliteTransaction tx, string installation, string scope) =>
        Command(c, tx, """
            INSERT INTO ticket_library_relais_observed(installation,scope,ticket_key,ticket_id,title,title_at,seed_json,text_hash)
            VALUES($installation,$scope,$key,$id,$title,$at,$seed,$hash)
            ON CONFLICT(installation,scope,ticket_key) DO UPDATE SET
                title=excluded.title,title_at=excluded.title_at,seed_json=excluded.seed_json,text_hash=excluded.text_hash
            WHERE excluded.title_at >= ticket_library_relais_observed.title_at
            """, ("$installation", installation), ("$scope", scope), ("$key", ""), ("$id", ""), ("$title", ""),
            ("$at", 0L), ("$seed", ""), ("$hash", ""));

    private static int ObserveTitle(SqliteCommand command, TicketLibrarySeed seed)
    {
        command.Parameters["$key"].Value = TicketLibraryRules.Key(seed.Ticket);
        command.Parameters["$id"].Value = seed.Ticket.Id;
        command.Parameters["$title"].Value = seed.Title;
        command.Parameters["$at"].Value = seed.ObservedAt.UtcTicks;
        command.Parameters["$seed"].Value = TicketLibraryRules.Serialize(seed);
        command.Parameters["$hash"].Value = SearchIndexTextHash(seed);
        return command.ExecuteNonQuery();
    }

    public Task<int> ObserveRelaisTitlesAsync(string installation, string scope, IReadOnlyList<RelaisLiveHit> rows,
        DateTimeOffset observedAt, CancellationToken ct) => Run(c =>
    {
        CheckObservationScope(installation, scope);
        if (rows.Count > BrowserService.RelaisNativePageCap || observedAt == default)
            throw new InvalidDataException("Page d’observations GLPI invalide.");
        using var tx = c.BeginTransaction();
        using var command = ObserveTitleCommand(c, tx, installation, scope);
        var count = 0;
        foreach (var hit in rows.DistinctBy(r => r.Id))
        {
            ct.ThrowIfCancellationRequested();
            count += ObserveTitle(command, ObservedSeed(installation, hit, observedAt));
        }
        ct.ThrowIfCancellationRequested(); tx.Commit(); return count;
    }, ct);

    private static bool PrivateEvent(string[] row) =>
        row.Length > 5 && DashboardService.Normalize(row[5]) is "prive" or "privee" or "private" or "internal" ||
        row.Length > 4 && row[4].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(s => DashboardService.Normalize(s) is "prive" or "privee" or "private" or "internal");

    // Complete means the sections of this reader alone, not a capture of every GLPI tab.
    private static bool ObservedCoverage(TicketDetailResult read) =>
        read.Warnings.Count == 0 && read.Tabs.All(tab => tab.Loaded) &&
        read.Sections.Any(s => s.Kind == "timeline" && s.Data.Rows.Count > 0) &&
        read.Sections.All(s => s.Data.Complete && s.Data.Warnings.Count == 0 &&
            (s.Data.ExpectedTotal is null || s.Data.ExpectedTotal == s.Data.Rows.Count));

    private static TicketLibraryDocument? ObservedDocument(TicketLibrarySeed seed, TicketDetailResult read)
    {
        if (read.Ticket != seed.Ticket || read.ReadAt == default || read.Sections.Count == 0) return null;
        var coverage = new TicketLibraryCoverage
        {
            TabsDiscovered = read.Tabs.Count, TabsLoaded = read.Tabs.Count(t => t.Loaded), Complete = ObservedCoverage(read)
        };
        var document = TicketLibraryRules.FromDetail(seed, read, coverage, RelaisObservationReader);
        var copy = document.Detail!;
        // Remove private events on the isolated copy. Never record a redacted
        // timeline as reusable: it might omit an objection to a proposed solution.
        var redacted = false;
        foreach (var section in copy.Sections)
        {
            section.Data.SourceUrl = seed.Ticket.Url;
            if (section.Kind == "timeline" && section.Data.Rows.RemoveAll(PrivateEvent) > 0)
                redacted = true;
        }
        if (redacted)
        {
            copy.ObservedItems.Clear();
            document.DetailComplete = document.Coverage.Complete = false;
            document.Coverage.Limitations.Add("Des événements privés ne sont pas conservés.");
        }
        if (!copy.Sections.Any(s => s.Data.Rows.Count > 0)) return null;
        if (!document.DetailComplete || !seed.LastModifiedReliable)
        {
            document.ConfirmationId = document.ConfirmedContentHash = "";
            document.DetailsCurrent = false;
        }
        return TicketLibraryRules.Seal(document);
    }

    private static TicketLibraryDocument? ObservedBody(SqliteConnection c, SqliteTransaction? tx, string installation,
        string scope, string key)
    {
        using var command = Command(c, tx, """
            SELECT document_json FROM ticket_library_relais_observed
            WHERE installation=$installation AND scope=$scope AND ticket_key=$key
            """, ("$installation", installation), ("$scope", scope), ("$key", key));
        if (command.ExecuteScalar() is not string json) return null;
        var document = TicketLibraryRules.Deserialize(json);
        if (document.Key != key || document.Installation != installation || document.Detail == null)
            throw new InvalidDataException("La copie GLPI ne correspond pas au ticket sélectionné.");
        return document;
    }

    // Index full cells, not the excerpts used in the model prompt. Include a header
    // only once even on long tables. Ignore DOM selectors and browser diagnostics.
    private static string ObservationText(TicketDetailResult detail, CancellationToken ct)
    {
        var body = new StringBuilder().AppendLine(detail.Title);
        foreach (var section in detail.Sections)
        {
            ct.ThrowIfCancellationRequested();
            body.AppendLine(section.Name).AppendJoin('\n', section.Data.Headers).AppendLine();
            foreach (var row in section.Data.Rows)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var cell in row) if (cell.Length != 0) body.AppendLine(cell);
            }
        }
        foreach (var item in detail.ObservedItems) body.AppendLine(item.Title);
        return body.ToString();
    }

    public Task<bool> ObserveRelaisDetailAsync(string installation, string scope, RelaisLiveHit hit,
        TicketDetailResult detail, CancellationToken ct) => Run(c =>
    {
        CheckObservationScope(installation, scope);
        var seed = ObservedSeed(installation, hit, detail.ReadAt);
        var incoming = ObservedDocument(seed, detail);
        if (incoming is null) return false;
        ct.ThrowIfCancellationRequested();
        using var tx = c.BeginTransaction();
        var current = ObservedBody(c, tx, installation, scope, incoming.Key);
        // Keep the full body through a title refresh, partial reread or version conflict.
        // Unknown/contradictory versions are searchable leads only.
        var merged = TicketLibraryRules.Merge(current, incoming);
        var kept = merged.Document;
        using var title = ObserveTitleCommand(c, tx, installation, scope);
        if (merged.Outcome != "older-source-version") ObserveTitle(title, seed);
        var body = ObservationText(kept.Detail!, ct);
        Execute(c, tx, """
            UPDATE ticket_library_relais_observed SET document_json=$document,body=$body
            WHERE installation=$installation AND scope=$scope AND ticket_key=$key
            """, ("$installation", installation), ("$scope", scope), ("$key", kept.Key),
            ("$document", TicketLibraryRules.Serialize(kept)), ("$body", body));
        ct.ThrowIfCancellationRequested(); tx.Commit();
        return !merged.Conflict && kept.ContentHash == incoming.ContentHash;
    }, ct);

    /// <summary>Call only with a fresh, authorized GLPI hit in the verified scope.</summary>
    public Task<TicketDetailResult?> ReadRelaisObservedAsync(string installation, string scope, RelaisLiveHit hit,
        CancellationToken ct) => Run<TicketDetailResult?>(c =>
    {
        CheckObservationScope(installation, scope);
        var seed = ObservedSeed(installation, hit, DateTimeOffset.UtcNow);
        if (!seed.LastModifiedReliable) return null;
        var cached = ObservedBody(c, null, installation, scope, TicketLibraryRules.Key(seed.Ticket));
        if (cached?.Detail is not { } read || read.Ticket != seed.Ticket || !TicketLibraryRules.SameSeed(seed, cached.Seed) ||
            !TicketLibraryRules.CanSkip(seed, cached, RelaisObservationReader) || !ObservedCoverage(read) ||
            read.Sections.Any(s => s.Kind == "timeline" && s.Data.Rows.Any(PrivateEvent))) return null;
        ct.ThrowIfCancellationRequested();
        return read;
    }, ct);

    public Task<IReadOnlyList<TicketSearchIndexHit>> SearchRelaisObservedAsync(string installation, string scope,
        string text, int limit, CancellationToken ct) => Run<IReadOnlyList<TicketSearchIndexHit>>(c =>
    {
        CheckObservationScope(installation, scope);
        if (limit is < 1 or > TicketLibrarySearch.MaximumPageSize) throw new InvalidDataException("Limite de recherche GLPI invalide.");
        var numeric = TicketLibrarySearch.NumericIdentifier(text);
        var match = TicketLibrarySearch.MatchQuery(text);
        if (match.Length == 0) return [];
        const string select = "SELECT r.ticket_key,r.seed_json,r.text_hash FROM ticket_library_relais_observed r ";
        const string filter = " WHERE r.installation=$installation AND r.scope=$scope AND ";
        var sql = numeric.Length > 0
            ? select + filter + "r.ticket_id=$id LIMIT $limit"
            : select + "JOIN ticket_library_fts_relais_observed ON ticket_library_fts_relais_observed.rowid=r.row_id" + filter +
              "ticket_library_fts_relais_observed MATCH $match ORDER BY bm25(ticket_library_fts_relais_observed,5.0,1.0),r.title_at DESC,r.row_id DESC LIMIT $limit";
        using var command = Command(c, null, sql, ("$installation", installation), ("$scope", scope), ("$id", numeric),
            ("$match", match), ("$limit", limit));
        using var reader = command.ExecuteReader();
        var hits = new List<TicketSearchIndexHit>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var hit = SearchIndexHit(reader);
            if (ObjectIdentity.Installation(hit.Seed.Ticket.Url) == installation && hit.Key == TicketLibraryRules.Key(hit.Seed.Ticket))
                hits.Add(hit);
        }
        return hits;
    }, ct);

    // The automatic history indexes a ticket's public and authorized events separately.
    // The full-text search returns IDs only. Neither a local title nor a matching
    // event can be used as evidence until GLPI authorizes the current detail.
    internal Task<IReadOnlyList<string>> HistoryIncidentLeadsAsync(string installation, string scope,
        string[] terms, IReadOnlySet<string> alreadyRead, CancellationToken ct) => Run<IReadOnlyList<string>>(c =>
    {
        CheckObservationScope(installation, scope);
        var tokens = TicketLibrarySearch.MatchTokens(string.Join(" ", terms));
        if (tokens.Length == 0) return [];
        if (ScalarLong(c, null, "SELECT EXISTS(SELECT 1 FROM ticket_history_owner)") == 0) return [];
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Prefer a complete match in a single event. When necessary, look
        // across the same ticket (e.g. product in title, error code in task).
        var first = TicketLibrarySearch.QuoteTerm(tokens[0]);
        var second = string.Join(" AND ", tokens.Skip(1).Select(TicketLibrarySearch.QuoteTerm));
        Collect(string.Join(" AND ", tokens.Select(TicketLibrarySearch.QuoteTerm)), "");
        if (ids.Count < 12 && tokens.Length > 1)
            Collect(first + " OR (" + second + ")", """
                AND c.ticket_key IN (
                    SELECT a.ticket_key FROM ticket_library_fts JOIN ticket_library_chunks a ON a.chunk_id=ticket_library_fts.rowid
                    WHERE ticket_library_fts MATCH $a
                    INTERSECT
                    SELECT b.ticket_key FROM ticket_library_fts JOIN ticket_library_chunks b ON b.chunk_id=ticket_library_fts.rowid
                    WHERE ticket_library_fts MATCH $b
                )
                """);
        return ids;

        // Stream by FTS rank. A long discussion or many already-read tickets
        // cannot occupy the entire shortlist and hide the next useful match.
        void Collect(string match, string intersection)
        {
            ct.ThrowIfCancellationRequested();
            using var command = Command(c, null, $"""
                SELECT t.ticket_key,t.seed_json FROM ticket_library_fts
                CROSS JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid
                CROSS JOIN ticket_history_owner h ON h.ticket_key=c.ticket_key
                CROSS JOIN ticket_library_tickets t ON t.ticket_key=h.ticket_key
                WHERE ticket_library_fts MATCH $match AND h.scope=$scope AND t.installation=$installation
                  AND t.status_code IN (5,6) AND json_extract(c.citation_json,'$.sectionKey')<>'index'
                  AND t.detail_complete=1 AND t.details_current=1 AND {CaptureConfirmedContentSql}
                  AND h.confirmation=json_extract(t.document_json,'$.confirmationId')
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
                {intersection}
                ORDER BY ticket_library_fts.rank
                """, ("$match", match), ("$scope", scope), ("$installation", installation), ("$a", first), ("$b", second));
            using var reader = command.ExecuteReader();
            while (ids.Count < 12 && reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(reader.GetString(0))) continue;
                var seed = System.Text.Json.JsonSerializer.Deserialize<TicketLibrarySeed>(reader.GetString(1), TicketLibraryRules.Json);
                if (seed is not null && !alreadyRead.Contains(seed.Ticket.Id) && reader.GetString(0) == TicketLibraryRules.Key(seed.Ticket) &&
                    ObjectIdentity.Installation(seed.Ticket.Url) == installation &&
                    TicketReferenceResolver.NormalizeId(seed.Ticket.Id) == seed.Ticket.Id)
                    ids.Add(seed.Ticket.Id);
            }
        }
    }, ct);

    // External-content FTS5 retains obsolete segments after DELETE. Rebuild them
    // transactionally from the surviving scopes, including after a global reset.
    internal static void RebuildRelaisObservedIndex(SqliteConnection c, SqliteTransaction tx) =>
        Execute(c, tx, "INSERT INTO ticket_library_fts_relais_observed(ticket_library_fts_relais_observed) VALUES('rebuild')");

    public Task<int> ForgetRelaisObservedAsync(string installation, string scope, string? ticketId, CancellationToken ct) => Run(c =>
    {
        CheckObservationScope(installation, scope);
        Execute(c, null, "PRAGMA secure_delete=ON");
        using var tx = c.BeginTransaction();
        var count = Execute(c, tx, """
            DELETE FROM ticket_library_relais_observed WHERE installation=$installation AND scope=$scope AND ($id IS NULL OR ticket_id=$id)
            """, ("$installation", installation), ("$scope", scope),
            ("$id", ticketId is null ? null : TicketReferenceResolver.NormalizeId(ticketId)));
        if (count > 0) RebuildRelaisObservedIndex(c, tx);
        ct.ThrowIfCancellationRequested(); tx.Commit(); return count;
    }, ct);
}
