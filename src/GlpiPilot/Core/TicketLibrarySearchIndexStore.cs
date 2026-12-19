using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    private const string SearchIndexSchemaSql = """
        CREATE TABLE IF NOT EXISTS ticket_search_index_runs (
          run_id TEXT PRIMARY KEY, source_key TEXT NOT NULL, installation TEXT NOT NULL,
          started_at TEXT NOT NULL, updated_at TEXT NOT NULL, state TEXT NOT NULL, state_json TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS ticket_search_index_source ON ticket_search_index_runs(source_key,started_at DESC,run_id);
        CREATE TABLE IF NOT EXISTS ticket_search_index_rows (
          row_id INTEGER PRIMARY KEY, run_id TEXT NOT NULL REFERENCES ticket_search_index_runs(run_id) ON DELETE CASCADE,
          ordinal INTEGER NOT NULL, ticket_key TEXT NOT NULL, ticket_id TEXT NOT NULL, title TEXT NOT NULL, category TEXT NOT NULL, metadata TEXT NOT NULL,
          text_hash TEXT NOT NULL, seed_json TEXT NOT NULL, embedded INTEGER NOT NULL DEFAULT 0, UNIQUE(run_id,ticket_key), UNIQUE(run_id,ordinal));
        CREATE INDEX IF NOT EXISTS ticket_search_index_run ON ticket_search_index_rows(run_id,ordinal);
        CREATE INDEX IF NOT EXISTS ticket_search_index_id ON ticket_search_index_rows(run_id,ticket_id);
        CREATE INDEX IF NOT EXISTS ticket_search_index_missing ON ticket_search_index_rows(run_id,embedded,ordinal);
        CREATE VIRTUAL TABLE IF NOT EXISTS ticket_search_index_fts USING fts5(title,category,metadata,
          content='ticket_search_index_rows',content_rowid='row_id',tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS ticket_search_index_ai AFTER INSERT ON ticket_search_index_rows BEGIN
          INSERT INTO ticket_search_index_fts(rowid,title,category,metadata) VALUES(new.row_id,new.title,new.category,new.metadata); END;
        CREATE TRIGGER IF NOT EXISTS ticket_search_index_ad AFTER DELETE ON ticket_search_index_rows BEGIN
          INSERT INTO ticket_search_index_fts(ticket_search_index_fts,rowid,title,category,metadata) VALUES('delete',old.row_id,old.title,old.category,old.metadata); END;
        CREATE TABLE IF NOT EXISTS ticket_search_index_vectors (
          scope TEXT NOT NULL,ticket_key TEXT NOT NULL,text_hash TEXT NOT NULL,model TEXT NOT NULL,vector BLOB NOT NULL,
          PRIMARY KEY(scope,ticket_key,text_hash,model));
        -- Count the already prepared titles once per legacy run. From then on
        -- the receipt follows the same transaction as the rows, including a
        -- replaced revision, a withdrawal, or a replayed BGE batch.
        CREATE TABLE IF NOT EXISTS ticket_search_index_progress (
          run_id TEXT PRIMARY KEY REFERENCES ticket_search_index_runs(run_id) ON DELETE CASCADE,
          embedded INTEGER NOT NULL CHECK(embedded>=0));
        INSERT INTO ticket_search_index_progress(run_id,embedded)
          SELECT r.run_id,(SELECT COUNT(*) FROM ticket_search_index_rows i WHERE i.run_id=r.run_id AND i.embedded=1)
          FROM ticket_search_index_runs r
          WHERE NOT EXISTS(SELECT 1 FROM ticket_search_index_progress p WHERE p.run_id=r.run_id);
        CREATE TRIGGER IF NOT EXISTS ticket_search_progress_start AFTER INSERT ON ticket_search_index_runs BEGIN
          INSERT INTO ticket_search_index_progress VALUES(NEW.run_id,0);
        END;
        CREATE TRIGGER IF NOT EXISTS ticket_search_progress_add AFTER INSERT ON ticket_search_index_rows WHEN NEW.embedded=1 BEGIN
          UPDATE ticket_search_index_progress SET embedded=embedded+1 WHERE run_id=NEW.run_id;
        END;
        CREATE TRIGGER IF NOT EXISTS ticket_search_progress_drop AFTER DELETE ON ticket_search_index_rows WHEN OLD.embedded=1 BEGIN
          UPDATE ticket_search_index_progress SET embedded=embedded-1 WHERE run_id=OLD.run_id;
        END;
        CREATE TRIGGER IF NOT EXISTS ticket_search_progress_change AFTER UPDATE OF embedded ON ticket_search_index_rows
          WHEN OLD.embedded<>NEW.embedded BEGIN
          UPDATE ticket_search_index_progress SET embedded=embedded+NEW.embedded-OLD.embedded WHERE run_id=NEW.run_id;
        END;
        CREATE TABLE IF NOT EXISTS ticket_search_index_settings (source_key TEXT PRIMARY KEY, settings_json TEXT NOT NULL);
        """;

    private static void CheckSearchIndexIdentity(string value, string label, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || value.Any(char.IsControl))
            throw new InvalidDataException(label + " invalide.");
    }
    private static void CheckSearchIndexRun(string runId)
    {
        if (runId.Length != 32 || !Guid.TryParseExact(runId, "N", out _)) throw new InvalidDataException("Identifiant du passage d’index invalide.");
    }
    private static TicketSearchIndexState ReadSearchIndex(SqliteConnection c, SqliteTransaction? tx, string runId)
    {
        CheckSearchIndexRun(runId);
        using var command = Command(c, tx, """
            SELECT r.state_json,p.embedded FROM ticket_search_index_runs r
            JOIN ticket_search_index_progress p ON p.run_id=r.run_id WHERE r.run_id=$run
            """, ("$run", runId));
        using var row = command.ExecuteReader();
        if (!row.Read()) throw new InvalidDataException("Ce passage d’index n’existe plus.");
        var state = JsonSerializer.Deserialize<TicketSearchIndexState>(row.GetString(0), TicketLibraryRules.Json)
            ?? throw new InvalidDataException("État d’index illisible.");
        // A receipt-only reader must never advertise old-model coverage.
        return state with { Embedded = state.VectorModel == RelaisVectors.Model ? row.GetInt32(1) : 0 };
    }
    private static int SearchIndexEmbedded(SqliteConnection c, SqliteTransaction tx, string runId) =>
        checked((int)ScalarLong(c, tx, "SELECT embedded FROM ticket_search_index_progress WHERE run_id=$run", ("$run", runId)));
    private static void SaveSearchIndexState(SqliteConnection c, SqliteTransaction tx, TicketSearchIndexState state) =>
        Execute(c, tx, "UPDATE ticket_search_index_runs SET state=$state,updated_at=$at,state_json=$json WHERE run_id=$run",
            ("$state", state.State), ("$at", state.UpdatedAt!.Value.ToString("O", CultureInfo.InvariantCulture)),
            ("$json", JsonSerializer.Serialize(state, TicketLibraryRules.Json)), ("$run", state.RunId));

    public Task<TicketSearchIndexState> BeginSearchIndexAsync(string sourceKey, string installation, TicketSearchIndexFilter filter,
        CancellationToken ct = default, string expectedScope = "")
    {
        // Persist the scope of scheduled jobs even if GLPI is interrupted before the first page.
        if (expectedScope.Length > 0) CheckSearchIndexIdentity(expectedScope, "Périmètre GLPI", 128);
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200); installation = ObjectIdentity.Installation(installation); filter = filter.Normalize();
        return Run(c =>
        {
            var now = DateTimeOffset.UtcNow;
            var state = new TicketSearchIndexState { RunId = Guid.NewGuid().ToString("N"), SourceKey = sourceKey, Installation = installation,
                Scope = expectedScope, Filter = filter, State = "running", StartedAt = now, UpdatedAt = now, Message = "Lecture du tableau GLPI ; les détails seront consultés à la demande." };
            using var tx = c.BeginTransaction();
            // Keep the latest completed generation during a refresh, plus the new resumable generation.
            Execute(c, tx, """
                DELETE FROM ticket_search_index_runs WHERE source_key=$source AND run_id NOT IN
                  (SELECT run_id FROM ticket_search_index_runs WHERE source_key=$source AND state='completed' ORDER BY started_at DESC,run_id DESC LIMIT 1)
                """, ("$source", sourceKey));
            Execute(c, tx, "INSERT INTO ticket_search_index_runs VALUES($run,$source,$installation,$at,$at,$state,$json)",
                ("$run", state.RunId), ("$source", sourceKey), ("$installation", installation), ("$at", now.ToString("O", CultureInfo.InvariantCulture)),
                ("$state", state.State), ("$json", JsonSerializer.Serialize(state, TicketLibraryRules.Json)));
            ct.ThrowIfCancellationRequested(); tx.Commit(); return state;
        }, ct);
    }

    private static TicketSearchIndexState LatestSearchIndex(SqliteConnection c, string sourceKey, bool completedOnly = false)
    {
        using var command = Command(c, null, "SELECT run_id FROM ticket_search_index_runs WHERE source_key=$source"
            + (completedOnly ? " AND state='completed'" : "") + " ORDER BY started_at DESC,run_id DESC LIMIT 1", ("$source", sourceKey));
        return command.ExecuteScalar() is string id ? ReadSearchIndex(c, null, id) : new TicketSearchIndexState { SourceKey = sourceKey };
    }

    public Task<TicketSearchIndexState> ReadSearchIndexStateAsync(string sourceKey, CancellationToken ct = default)
    {
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200);
        return Run(c =>
        {
            var state = LatestSearchIndex(c, sourceKey);
            return state.RunId.Length == 0 ? state : EnsureSearchIndexVectorModel(c, state);
        }, ct);
    }

    // The home page only needs the receipt. Do not initialize a vector model or touch
    // title rows. A filtered run can coexist with the preceding completed inventory.
    internal Task<TicketSearchIndexState> ReadTicketTotalIndexAsync(string sourceKey, CancellationToken ct)
    {
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200);
        return Run(c =>
        {
            var latest = LatestSearchIndex(c, sourceKey);
            if (latest.RunId.Length == 0 || latest.Expected is not null && latest.Filter == new TicketSearchIndexFilter()) return latest;
            using var command = Command(c, null, """
                SELECT run_id FROM ticket_search_index_runs WHERE source_key=$source AND state='completed' AND run_id<>$run
                ORDER BY started_at DESC,run_id DESC LIMIT 1
                """, ("$source", sourceKey), ("$run", latest.RunId));
            if (command.ExecuteScalar() is string previousId)
            {
                var previous = ReadSearchIndex(c, null, previousId);
                if (previous.Complete && previous.Filter == new TicketSearchIndexFilter() && previous.Installation == latest.Installation
                    && (latest.Scope.Length == 0 || previous.Scope == latest.Scope)) return previous;
            }
            return latest;
        }, ct);
    }

    /// <summary>Select one generation for a freshly verified GLPI scope. Never merge rows from different filters or runs.</summary>
    public Task<TicketSearchIndexState> ReadSearchableIndexAsync(string sourceKey, string expectedScope, CancellationToken ct = default)
    {
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200);
        CheckSearchIndexIdentity(expectedScope, "Périmètre GLPI", 128);
        return Run(c =>
        {
            var state = LatestSearchIndex(c, sourceKey);
            if (state.RunId.Length == 0 || state.Scope.Length > 0 && state.Scope != expectedScope)
                return new TicketSearchIndexState { SourceKey = sourceKey };
            // A partial refresh must not hide the newest titles. A smaller GLPI total, a changed
            // scope/filter or an invalidated checkpoint rules out the previous generation.
            if (state.State is "running" or "paused")
            {
                var previous = LatestSearchIndex(c, sourceKey, completedOnly: true);
                if (previous.Complete && previous.Scope == expectedScope && previous.Installation == state.Installation
                    && previous.Filter.Normalize() == state.Filter.Normalize() && previous.Indexed > state.Indexed
                    && (state.Expected is null || state.Expected >= previous.Indexed)
                    && (state.Pages == 0 || state.FirstPageRows != previous.FirstPageRows || state.FirstPageHash == previous.FirstPageHash))
                    state = previous;
            }
            return state.Scope == expectedScope ? EnsureSearchIndexVectorModel(c, state) : new TicketSearchIndexState { SourceKey = sourceKey };
        }, ct);
    }

    public Task<TicketSearchIndexState> GetSearchIndexRunAsync(string runId, CancellationToken ct = default) =>
        Run(c => EnsureSearchIndexVectorModel(c, ReadSearchIndex(c, null, runId)), ct);

    private static TicketSearchIndexState EnsureSearchIndexVectorModel(SqliteConnection c, TicketSearchIndexState state)
    {
        if (state.VectorModel == RelaisVectors.Model) return state;
        using var tx = c.BeginTransaction();
        // A page or BGE worker may have committed between the read and the lock.
        state = EnsureSearchIndexVectorModel(c, tx, ReadSearchIndex(c, tx, state.RunId));
        tx.Commit(); return state;
    }

    private static TicketSearchIndexState EnsureSearchIndexVectorModel(SqliteConnection c, SqliteTransaction tx, TicketSearchIndexState state)
    {
        if (state.VectorModel == RelaisVectors.Model) return state;
        // Reuse only scoped vectors of the new model for the exact text. This
        // also handles a pack imported during a model upgrade or rollback.
        Execute(c, tx, """
            UPDATE ticket_search_index_rows AS i SET embedded=EXISTS(
              SELECT 1 FROM ticket_search_index_vectors v WHERE v.scope=$scope AND v.ticket_key=i.ticket_key
                AND v.text_hash=i.text_hash AND v.model=$model)
            WHERE i.run_id=$run
            """, ("$run", state.RunId), ("$scope", state.Scope), ("$model", RelaisVectors.Model));
        state = state with { VectorModel = RelaisVectors.Model, Embedded = SearchIndexEmbedded(c, tx, state.RunId), UpdatedAt = DateTimeOffset.UtcNow };
        SaveSearchIndexState(c, tx, state); return state;
    }

    public Task<TicketSearchIndexState> AppendSearchIndexPageAsync(string runId, TicketSearchIndexPage page, CancellationToken ct = default) => Run(c =>
    {
        CheckSearchIndexRun(runId); CheckSearchIndexIdentity(page.Scope, "Périmètre GLPI", 128);
        if (page.Total is < 0 or > CaptureTicketLimit || page.Start < 0 || page.Start > page.Total || page.PageSize is < 1 or > 1000
            || page.Rows.Count != Math.Min(page.PageSize, page.Total - page.Start))
            throw new InvalidDataException("La page de l’index ne correspond pas au total et à la plage GLPI. La limite de capacité est d’un million de titres ; aucun dépassement n’est présenté comme complet.");
        using var tx = c.BeginTransaction(); var state = EnsureSearchIndexVectorModel(c, tx, ReadSearchIndex(c, tx, runId));
        // GLPI may acquire more tickets while verifying its last, short page. Extend that
        // native page atomically, retaining only an identical prefix of committed tickets.
        var extend = state.Pages > 0 && state.NextStart == state.Expected && state.NextStart - state.LastStart < state.PageSize;
        var committed = extend ? state.NextStart - state.LastStart : 0;
        if (state.State != "running" || page.Start != (extend ? state.LastStart : state.NextStart) || state.Scope.Length > 0 && state.Scope != page.Scope
            || state.Expected is int total && page.Total < total || state.PageSize > 0 && state.PageSize != page.PageSize
            || state.Pages > 0 && page.Rows.Count <= committed || committed < 0
            || extend && (page with { Rows = page.Rows.Take(committed).ToArray() }).Hash != state.LastPageHash)
            throw new InvalidDataException("Le périmètre, le total ou le point de reprise de l’index a changé. Les titres déjà conservés restent disponibles.");
        var previousId = state.LastTicketId.Length > 0 ? ulong.Parse(state.LastTicketId, CultureInfo.InvariantCulture) : 0;
        using var insert = Command(c, tx, """
            INSERT INTO ticket_search_index_rows(run_id,ordinal,ticket_key,ticket_id,title,category,metadata,text_hash,seed_json,embedded)
            VALUES($run,$ordinal,$key,$id,$title,$category,$metadata,$hash,$seed,
              EXISTS(SELECT 1 FROM ticket_search_index_vectors WHERE scope=$scope AND ticket_key=$key AND text_hash=$hash AND model=$model))
            """, ("$run", runId), ("$ordinal", 0), ("$key", ""), ("$id", ""), ("$title", ""), ("$category", ""), ("$metadata", ""), ("$hash", ""), ("$seed", ""),
            ("$scope", page.Scope), ("$model", RelaisVectors.Model));
        var ordinal = state.NextStart;
        foreach (var seed in page.Rows.Skip(committed))
        {
            ct.ThrowIfCancellationRequested(); TicketLibraryRules.ValidateSeed(seed);
            if (ObjectIdentity.Installation(seed.Ticket.Url) != state.Installation
                || !ulong.TryParse(seed.Ticket.Id, out var id) || id <= previousId)
                throw new InvalidDataException("L’index GLPI ne progresse pas par identifiants distincts et croissants dans la même installation.");
            previousId = id;
            var json = JsonSerializer.Serialize(seed, TicketLibraryRules.Json);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 256 * 1024) throw new InvalidDataException("Une ligne du tableau dépasse 256 Kio ; elle n’a pas été tronquée ni comptée comme indexée.");
            insert.Parameters["$ordinal"].Value = ordinal++; insert.Parameters["$key"].Value = TicketLibraryRules.Key(seed.Ticket);
            insert.Parameters["$id"].Value = seed.Ticket.Id; insert.Parameters["$title"].Value = seed.Title; insert.Parameters["$category"].Value = seed.Category;
            insert.Parameters["$metadata"].Value = string.Join(" ", seed.IndexValues.Count > 0 ? seed.IndexValues : seed.Fields.Values);
            insert.Parameters["$hash"].Value = SearchIndexTextHash(seed); insert.Parameters["$seed"].Value = json; insert.ExecuteNonQuery();
        }
        state = state with { Scope = page.Scope, Expected = page.Total, TotalObservedAt = DateTimeOffset.UtcNow, Indexed = ordinal, NextStart = ordinal, LastStart = page.Start,
            PageSize = page.PageSize, LastPageHash = page.Hash, FirstPageHash = page.Start == 0 ? page.Hash : state.FirstPageHash,
            FirstPageRows = page.Start == 0 ? page.Rows.Count : state.FirstPageRows,
            LastTicketId = page.Rows.Count > 0 ? page.Rows[^1].Ticket.Id : state.LastTicketId, Pages = state.Pages + (extend ? 0 : 1),
            Embedded = SearchIndexEmbedded(c, tx, runId),
            UpdatedAt = DateTimeOffset.UtcNow, Message = $"{ordinal:N0} / {page.Total:N0} titres et lignes du tableau conservés ; aucun détail téléchargé." };
        SaveSearchIndexState(c, tx, state); ct.ThrowIfCancellationRequested(); tx.Commit(); return state;
    }, ct);

    public Task<TicketSearchIndexState> SetSearchIndexStateAsync(string runId, string status, string message, CancellationToken ct = default) => Run(c =>
    {
        if (status is not ("running" or "paused" or "stopped" or "attention" or "completed") || message.Length > 2000)
            throw new InvalidDataException("État d’index invalide.");
        using var tx = c.BeginTransaction(); var state = ReadSearchIndex(c, tx, runId);
        if (status == "completed" && (state.Scope.Length == 0 || state.Expected != state.Indexed || state.Pages == 0))
            throw new InvalidDataException("La pagination complète de l’index n’est pas confirmée.");
        var now = DateTimeOffset.UtcNow;
        state = state with { State = status, Message = message, UpdatedAt = now, TotalObservedAt = status == "completed" ? now : state.TotalObservedAt };
        SaveSearchIndexState(c, tx, state); ct.ThrowIfCancellationRequested(); tx.Commit(); return state;
    }, ct);

    public Task<TicketSearchIndexResults> SearchTicketIndexAsync(string runId, string expectedScope, string text, int limit = 30, int offset = 0, CancellationToken ct = default) => Run(c =>
    {
        var state = EnsureSearchIndexVectorModel(c, ReadSearchIndex(c, null, runId));
        if (state.Scope.Length == 0 || expectedScope != state.Scope) throw new InvalidOperationException("L’index de titres appartient à un autre périmètre GLPI.");
        if (limit is < 1 or > 100 || offset is < 0 or > CaptureTicketLimit) throw new InvalidDataException("Page de recherche d’index invalide.");
        var match = TicketLibrarySearch.MatchQuery(text); var numeric = TicketLibrarySearch.NumericIdentifier(text);
        var fts = match.Length > 0 && numeric.Length == 0;
        var from = " FROM ticket_search_index_rows r" + (fts ? " JOIN ticket_search_index_fts ON ticket_search_index_fts.rowid=r.row_id" : "");
        var where = " WHERE r.run_id=$run" + (numeric.Length > 0 ? " AND r.ticket_id=$id" : fts ? " AND ticket_search_index_fts MATCH $match" : "");
        var parameters = new (string Name, object? Value)[] { ("$run", runId), ("$id", numeric), ("$match", match), ("$limit", limit), ("$offset", offset) };
        var total = !fts && numeric.Length == 0 ? state.Indexed : ScalarLong(c, null, "SELECT COUNT(*)" + from + where, parameters);
        using var command = Command(c, null, "SELECT r.ticket_key,r.seed_json,r.text_hash" + from + where + " ORDER BY "
            + (fts ? "bm25(ticket_search_index_fts,5.0,2.0,1.0)," : "") + "r.ordinal DESC LIMIT $limit OFFSET $offset", parameters);
        using var reader = command.ExecuteReader(); var items = new List<TicketSearchIndexHit>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); items.Add(SearchIndexHit(reader)); }
        return new TicketSearchIndexResults(state, total, items);
    }, ct);

    public Task<IReadOnlyList<TicketSearchIndexHit>> MissingSearchIndexVectorsAsync(string runId, int limit = 8, CancellationToken ct = default) => Run<IReadOnlyList<TicketSearchIndexHit>>(c =>
    {
        if (limit is < 1 or > 32) throw new InvalidDataException("Lot BGE de l’index invalide.");
        var state = EnsureSearchIndexVectorModel(c, ReadSearchIndex(c, null, runId));
        using var command = Command(c, null, """
            SELECT r.ticket_key,r.seed_json,r.text_hash FROM ticket_search_index_rows r
            WHERE r.run_id=$run AND r.embedded=0
            ORDER BY r.ordinal LIMIT $limit
            """, ("$run", runId), ("$scope", state.Scope), ("$model", RelaisVectors.Model), ("$limit", limit));
        using var reader = command.ExecuteReader(); var rows = new List<TicketSearchIndexHit>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); rows.Add(SearchIndexHit(reader)); }
        return rows;
    }, ct);

    public Task<bool> SaveSearchIndexVectorAsync(string runId, string key, string textHash, float[] vector, CancellationToken ct = default)
    {
        if (vector.Length != 1024 || vector.Any(value => !float.IsFinite(value)) || vector.All(value => value == 0))
            throw new InvalidDataException("Le vecteur BGE de l’index doit contenir 1 024 valeurs finies non nulles.");
        return SaveSearchIndexVectorAsync(runId, key, textHash, RelaisVectors.Pack(vector), ct);
    }
    public Task<bool> SaveSearchIndexVectorAsync(string runId, string key, string textHash, byte[] vector, CancellationToken ct = default) =>
        SaveIndexVectorsAsync(runId, [(key, textHash, vector)], ct);

    // Publish one model reply in a single transaction. A replacement page or
    // interrupted write must never pair an old embedding with a new title.
    internal Task<bool> SaveIndexVectorsAsync(string runId, IReadOnlyList<(string Key, string TextHash, byte[] Vector)> batch,
        CancellationToken ct) => Run(c =>
    {
        if (batch.Count is < 1 or > 32 || batch.Any(item => item.Vector is not { Length: 1024 } || item.Vector.All(value => value == 0)))
            throw new InvalidDataException("Le lot de vecteurs BGE de l’index est invalide.");
        using var tx = c.BeginTransaction(); var state = EnsureSearchIndexVectorModel(c, tx, ReadSearchIndex(c, tx, runId));
        var added = 0;
        using var save = Command(c, tx, """
            INSERT OR REPLACE INTO ticket_search_index_vectors
            SELECT $scope,ticket_key,text_hash,$model,$vector FROM ticket_search_index_rows
            WHERE run_id=$run AND ticket_key=$key AND text_hash=$hash
            """, ("$scope", state.Scope), ("$run", runId), ("$key", ""), ("$hash", ""),
            ("$model", RelaisVectors.Model), ("$vector", Array.Empty<byte>()));
        using var mark = Command(c, tx, "UPDATE ticket_search_index_rows SET embedded=1 WHERE run_id=$run AND ticket_key=$key AND text_hash=$hash AND embedded=0",
            ("$run", runId), ("$key", ""), ("$hash", ""));
        foreach (var (key, textHash, vector) in batch)
        {
            ct.ThrowIfCancellationRequested();
            save.Parameters["$key"].Value = mark.Parameters["$key"].Value = key;
            save.Parameters["$hash"].Value = mark.Parameters["$hash"].Value = textHash;
            save.Parameters["$vector"].Value = vector;
            if (save.ExecuteNonQuery() != 1) return false;
            added += mark.ExecuteNonQuery();
        }
        if (added != 0) SaveSearchIndexState(c, tx, state with { Embedded = SearchIndexEmbedded(c, tx, runId), UpdatedAt = DateTimeOffset.UtcNow });
        ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
    }, ct);

    public Task<(IReadOnlyList<TicketSearchIndexHit> Items, int Compared)> SearchTicketIndexMeaningAsync(string runId, string expectedScope, float[] query,
        int limit = 30, CancellationToken ct = default)
    {
        if (query.Length != 1024 || query.Any(value => !float.IsFinite(value))) throw new InvalidDataException("Recherche BGE de l’index invalide.");
        return SearchTicketIndexMeaningAsync(runId, expectedScope, RelaisVectors.Pack(query), limit, ct);
    }
    public async Task<(IReadOnlyList<TicketSearchIndexHit> Items, int Compared)> SearchTicketIndexMeaningAsync(string runId, string expectedScope, byte[] query,
        int limit = 30, CancellationToken ct = default)
    {
        if (query.Length != 1024 || query.All(value => value == 0) || limit is < 1 or > 100) throw new InvalidDataException("Recherche BGE de l’index invalide.");
        var last = await Run(c =>
        {
            var state = ReadSearchIndex(c, null, runId);
            if (state.Scope.Length == 0 || state.Scope != expectedScope) throw new InvalidOperationException("L’index BGE appartient à un autre périmètre GLPI.");
            return ScalarLong(c, null, "SELECT COALESCE(MAX(ordinal),-1) FROM ticket_search_index_rows WHERE run_id=$run", ("$run", runId));
        }, ct).ConfigureAwait(false);
        var shares = await InSharesAsync(0, last, 16384, (c, from, to) => ClosestTitles(c, runId, expectedScope, query, limit, from, to, ct), ct).ConfigureAwait(false);
        return (shares.SelectMany(share => share.Items).OrderByDescending(item => item.Score).ThenBy(item => item.Key, StringComparer.Ordinal).Take(limit).ToArray(),
            shares.Sum(share => share.Compared));
    }

    private static (IReadOnlyList<TicketSearchIndexHit> Items, int Compared) ClosestTitles(SqliteConnection c, string runId, string scope, byte[] query,
        int limit, long from, long to, CancellationToken ct)
    {
        using var command = Command(c, null, """
            SELECT r.ticket_key,r.seed_json,r.text_hash,v.vector FROM ticket_search_index_rows r CROSS JOIN ticket_search_index_vectors v
            ON v.scope=$scope AND v.ticket_key=r.ticket_key AND v.text_hash=r.text_hash AND v.model=$model
            WHERE r.run_id=$run AND r.ordinal BETWEEN $from AND $to
            """, ("$scope", scope), ("$model", RelaisVectors.Model), ("$run", runId), ("$from", from), ("$to", to));
        var comparison = new RelaisVectors.IndexQuery(query);
        using var reader = command.ExecuteReader(); var nearest = new PriorityQueue<TicketSearchIndexHit, double>(); var compared = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var score = comparison.Compare(SQLitePCL.raw.sqlite3_column_blob(reader.Handle, 3));
            compared++;
            if (score <= 0 || nearest.Count >= limit && nearest.TryPeek(out _, out var minimum) && score <= minimum) continue;
            nearest.Enqueue(SearchIndexHit(reader) with { Score = score }, score); if (nearest.Count > limit) nearest.Dequeue();
        }
        return (nearest.UnorderedItems.Select(item => item.Element).ToArray(), compared);
    }

    public Task<TicketSearchIndexSchedule> ReadSearchIndexScheduleAsync(string sourceKey, CancellationToken ct = default) => Run(c =>
    {
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200);
        using var command = Command(c, null, "SELECT settings_json FROM ticket_search_index_settings WHERE source_key=$source", ("$source", sourceKey));
        var result = command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<TicketSearchIndexSchedule>(json, TicketLibraryRules.Json) : null;
        result?.Validate(); return result ?? new();
    }, ct);

    public Task<TicketSearchIndexSchedule> SaveSearchIndexScheduleAsync(string sourceKey, TicketSearchIndexSchedule settings, CancellationToken ct = default) => Run(c =>
    {
        CheckSearchIndexIdentity(sourceKey, "Source de l’index", 200); settings.Validate();
        using var tx = c.BeginTransaction();
        Execute(c, tx, "INSERT OR REPLACE INTO ticket_search_index_settings VALUES($source,$json)", ("$source", sourceKey),
            ("$json", JsonSerializer.Serialize(settings, TicketLibraryRules.Json)));
        ct.ThrowIfCancellationRequested(); tx.Commit(); return settings;
    }, ct);

    private static TicketSearchIndexHit SearchIndexHit(SqliteDataReader row) => new(row.GetString(0),
        JsonSerializer.Deserialize<TicketLibrarySeed>(row.GetString(1), TicketLibraryRules.Json) ?? throw new InvalidDataException("Ligne d’index illisible."), row.GetString(2));
    private static string SearchIndexTextHash(TicketLibrarySeed seed) => TicketActionService.Hash(RelaisVectors.Cut(RelaisVectors.Flat(seed.Title + ". " + seed.Category)));
}
