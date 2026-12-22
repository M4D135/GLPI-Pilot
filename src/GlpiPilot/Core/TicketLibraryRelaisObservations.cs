using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    // A chat read is neither a generation of the global index nor a library capture.
    // Keep it in the local library database, out of the outbox, imports and coverage counts.
    // The full-text index only supplies leads; it never grants access to a ticket body.
    // v2 recognizes more private and ambiguous follow-ups. A body stored by an earlier reader
    // carries no such marker: it is neither reused nor searched, and is read again in GLPI.
    private const string RelaisObservationReader = "glpi-chat-observed-v2";
    private const string RelaisObservationSchemaSql = """
        CREATE TABLE IF NOT EXISTS ticket_library_relais_reader(singleton INTEGER PRIMARY KEY CHECK(singleton=1),reader TEXT NOT NULL);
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
            LastModifiedReliable = reliable, LastModifiedPrecision = !reliable ? "unknown" : hit.LastModifiedRaw.Count(letter => letter == ':') > 1 ? "seconds" : "minutes"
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
            if (section.Kind == "timeline" && section.Data.Rows.RemoveAll(TicketLibrarySearch.IsWithheld) > 0)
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

    /// <summary>A ticket just read in GLPI, in the form of the kept ones, without the events that GLPI keeps private. It serves the question in
    /// progress and is not stored: what GLPI shows now is its present state, whether or not the list said when it last changed, and whatever another
    /// tab failed to give. Only a treatment that was cut short proves nothing.</summary>
    internal static TicketLibraryDocument? ObservedTicket(string installation, RelaisLiveHit hit, TicketDetailResult read)
    {
        if (ObservedDocument(ObservedSeed(installation, hit, read.ReadAt), read) is not { Detail: { } detail } document) return null;
        detail.Sections.RemoveAll(section => !section.Data.Complete);
        detail.Tabs.RemoveAll(tab => !tab.Loaded);
        if (detail.Sections.Count == 0) return null;
        document.Coverage = new() { TabsDiscovered = detail.Tabs.Count, TabsLoaded = detail.Tabs.Count, Complete = true };
        document.ConfirmationId = document.ConfirmedContentHash = "";
        document.DetailComplete = document.DetailsCurrent = true;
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
        return document.ReaderSignature == RelaisObservationReader ? document : null;
    }

    // Once per reader. Titles stay; a body that may hold an unrecognized private follow-up goes.
    private static void InitializeRelaisObservations(SqliteConnection c, SqliteTransaction tx)
    {
        Execute(c, tx, RelaisObservationSchemaSql);
        using (var version = Command(c, tx, "SELECT reader FROM ticket_library_relais_reader WHERE singleton=1"))
            if (version.ExecuteScalar() as string == RelaisObservationReader) return;
        // The bodies removed must not survive in the free pages of the database.
        Execute(c, tx, "PRAGMA secure_delete=ON");
        if (Execute(c, tx, "UPDATE ticket_library_relais_observed SET document_json=NULL,body='' WHERE document_json IS NOT NULL OR body<>''") > 0)
            RebuildRelaisObservedIndex(c, tx);
        Execute(c, tx, "INSERT OR REPLACE INTO ticket_library_relais_reader VALUES(1,$reader)", ("$reader", RelaisObservationReader));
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
        if (RelaisExamVeil.Hides(hit.Id)) return null;
        var seed = ObservedSeed(installation, hit, DateTimeOffset.UtcNow);
        if (!seed.LastModifiedReliable) return null;
        var cached = ObservedBody(c, null, installation, scope, TicketLibraryRules.Key(seed.Ticket));
        if (cached?.Detail is not { } read || read.Ticket != seed.Ticket || !TicketLibraryRules.SameSeed(seed, cached.Seed) ||
            !TicketLibraryRules.CanSkip(seed, cached, RelaisObservationReader) || !ObservedCoverage(read) ||
            read.Sections.Any(s => s.Kind == "timeline" && s.Data.Rows.Any(TicketLibrarySearch.IsWithheld))) return null;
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
        var filter = " WHERE r.installation=$installation AND r.scope=$scope" + RelaisExamVeil.Filter("r.ticket_key") + " AND ";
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
