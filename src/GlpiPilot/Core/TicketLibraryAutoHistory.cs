using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

// The published title index is independent of the visible table and the user's manual
// filter. The cursor belongs to a single pass, never to the accumulated index.
internal sealed record HistorySync
{
    internal static string IndexKey(string source, string scope) => "history-" + TicketActionService.Hash(source + "/" + scope);
    public string Run { get; init; } = "";
    public string Source { get; init; } = "";
    public string Scope { get; init; } = "";
    public string Installation { get; init; } = "";
    public int? Total { get; set; }
    public int Indexed { get; set; }
    public long Ordinal { get; set; }
    public TicketSearchIndexState? Cursor { get; set; }
    public DateOnly? Since { get; set; }
    public DateTimeOffset? LastFull { get; set; }
    public DateTimeOffset? LastScanAt { get; set; }
    public DateTimeOffset? LastCompletedAt { get; set; }
    public DateTimeOffset? Watermark { get; set; }
    public DateTimeOffset? NextAt { get; set; }
    public bool NoDateFilter { get; set; }
    public string Package { get; set; } = "";
    public long Imported { get; set; }
    public bool ImportComplete { get; set; }
    public bool Due => Cursor != null || NextAt == null || NextAt <= DateTimeOffset.UtcNow;

    public void StartPass(DateTimeOffset now)
    {
        if (Cursor != null) return;
        Since = !NoDateFilter && Watermark is { } mark && LastFull > now.AddDays(-7) && mark <= now
            ? DateOnly.FromDateTime(mark.UtcDateTime).AddDays(-1) : null;
        Cursor = new() { RunId = Guid.NewGuid().ToString("N"), Scope = Scope, Installation = Installation,
            SourceKey = Source, State = "running", StartedAt = now, UpdatedAt = now };
    }
}

internal sealed record HistoryCoverage(HistorySync State, int Pending, int Failed, DateTimeOffset? RetryAt);

public sealed partial class TicketLibraryStore
{
    private const string HistorySchemaSql = """
        CREATE TABLE IF NOT EXISTS history_switch(source TEXT PRIMARY KEY, paused INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS history_pass(run TEXT PRIMARY KEY REFERENCES ticket_search_index_runs(run_id) ON DELETE CASCADE,
            source TEXT NOT NULL, scope TEXT NOT NULL, data TEXT NOT NULL, UNIQUE(source,scope));
        CREATE TABLE IF NOT EXISTS history_queue(run TEXT NOT NULL REFERENCES history_pass(run) ON DELETE CASCADE,
            ticket_key TEXT NOT NULL, stamp TEXT NOT NULL, seen TEXT NOT NULL, priority INTEGER NOT NULL,
            pending INTEGER NOT NULL, failures INTEGER NOT NULL DEFAULT 0, retry INTEGER NOT NULL DEFAULT 0, checked INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(run,ticket_key));
        CREATE INDEX IF NOT EXISTS history_due ON history_queue(run,pending,retry,priority DESC,failures);
        """;

    internal Task<bool> HistoryEnabledAsync(string source, CancellationToken ct, bool? enabled = null) => Run(c =>
    {
        if (enabled is bool value)
            Execute(c, null, "INSERT OR REPLACE INTO history_switch VALUES($s,$hold)", ("$s", source), ("$hold", !value));
        return ScalarLong(c, null, "SELECT COUNT(*) FROM history_switch WHERE source=$s AND paused=1", ("$s", source)) == 0;
    }, ct);

    private static void SaveHistory(SqliteConnection c, SqliteTransaction tx, HistorySync state) =>
        Execute(c, tx, "INSERT INTO history_pass VALUES($r,$s,$p,$data) ON CONFLICT(run) DO UPDATE SET data=excluded.data",
            ("$r", state.Run), ("$s", state.Source), ("$p", state.Scope), ("$data", TicketLibraryRules.Serialize(state)));

    internal Task<HistorySync> OpenHistoryAsync(string source, string installation, string scope, CancellationToken ct) => Run(c =>
    {
        CheckSearchIndexIdentity(scope, "Périmètre du cache GLPI", 128);
        using var tx = c.BeginTransaction();
        using var cmd = Command(c, tx, "SELECT data FROM history_pass WHERE source=$s AND scope=$p", ("$s", source), ("$p", scope));
        if (cmd.ExecuteScalar() is string json)
        {
            var existing = JsonSerializer.Deserialize<HistorySync>(json, TicketLibraryRules.Json);
            if (existing == null || existing.Installation != installation || existing.Source != source || existing.Scope != scope)
                throw new InvalidDataException("Le cache d’historique ne correspond plus à la source.");
            tx.Commit();
            return existing;
        }
        var now = DateTimeOffset.UtcNow;
        var state = new HistorySync { Source = source, Scope = scope, Installation = installation, Run = Guid.NewGuid().ToString("N") };
        var index = new TicketSearchIndexState { RunId = state.Run, SourceKey = HistorySync.IndexKey(source, scope),
            Scope = scope, Installation = installation, State = "running", StartedAt = now, UpdatedAt = now };
        Execute(c, tx, "INSERT INTO ticket_search_index_runs VALUES($r,$key,$i,$t,$t,'running',$data)",
            ("$r", state.Run), ("$key", index.SourceKey), ("$i", installation), ("$t", now.ToString("O", CultureInfo.InvariantCulture)),
            ("$data", TicketLibraryRules.Serialize(index)));
        SaveHistory(c, tx, state);
        tx.Commit(); return state;
    }, ct);

    private static string HistoryStamp(TicketLibrarySeed row) => TicketActionService.Hash(TicketLibraryRules.Serialize(new
    {
        row.LastModifiedRaw, row.Status, row.StatusCode, row.Title, row.Category,
        fields = row.LastModifiedRaw.Length == 0 ? row.IndexValues : null
    }));

    // Keep an unchanged row (and its vector) in place. DELETE + INSERT intentionally uses
    // both FTS triggers. A changed revision and its work item become visible atomically.
    private static void PutHistoryTitle(SqliteConnection c, SqliteTransaction tx, HistorySync s,
        TicketLibrarySeed seed, string pass, bool delta)
    {
        TicketLibraryRules.ValidateSeed(seed);
        if (ObjectIdentity.Installation(seed.Ticket.Url) != s.Installation)
            throw new TicketSyncScopeException("L’installation d’une ligne a changé.");
        var key = TicketLibraryRules.Key(seed.Ticket);
        var stamp = HistoryStamp(seed);
        using var old = Command(c, tx, "SELECT stamp FROM history_queue WHERE run=$r AND ticket_key=$k", ("$r", s.Run), ("$k", key));
        var previous = old.ExecuteScalar() as string;
        if (previous == stamp)
        {
            // When the list hides date_mod, a positive modification filter is itself a
            // signal. Never refresh the entire backlog just for a missing column.
            if (delta && seed.LastModifiedRaw.Length == 0)
                Execute(c, tx, "UPDATE history_queue SET pending=1,priority=$n WHERE run=$r AND ticket_key=$k AND pending=0 AND checked<$cut",
                    ("$r", s.Run), ("$k", key), ("$n", ++s.Ordinal), ("$cut", DateTimeOffset.UtcNow.AddHours(-6).ToUnixTimeSeconds()));
            if (!delta)
                Execute(c, tx, "UPDATE history_queue SET seen=$p WHERE run=$r AND ticket_key=$k", ("$p", pass), ("$r", s.Run), ("$k", key));
            return;
        }
        if (previous != null)
        {
            RevokeHistoryBody(c, tx, s.Scope, key);
            Execute(c, tx, "DELETE FROM ticket_search_index_rows WHERE run_id=$r AND ticket_key=$k", ("$r", s.Run), ("$k", key));
        }
        else s.Indexed++;
        var json = TicketLibraryRules.Serialize(seed);
        if (Encoding.UTF8.GetByteCount(json) > TicketLibraryRules.MaximumDocumentBytes) throw new InvalidDataException("Une ligne dépasse la capacité de l’index.");
        var ordinal = ++s.Ordinal;
        Execute(c, tx, """
            INSERT INTO ticket_search_index_rows(run_id,ordinal,ticket_key,ticket_id,title,category,metadata,text_hash,seed_json,embedded)
            VALUES($r,$n,$k,$id,$t,$cat,$m,$h,$json,EXISTS(SELECT 1 FROM ticket_search_index_vectors
                    WHERE scope=$scope AND ticket_key=$k AND text_hash=$h AND model=$model))
            """, ("$r", s.Run), ("$n", ordinal), ("$k", key), ("$id", seed.Ticket.Id), ("$t", seed.Title), ("$cat", seed.Category),
            ("$m", string.Join(" ", seed.IndexValues.Count > 0 ? seed.IndexValues : seed.Fields.Values)), ("$h", SearchIndexTextHash(seed)),
            ("$json", json), ("$scope", s.Scope), ("$model", RelaisVectors.Model));
        Execute(c, tx, """
            INSERT OR REPLACE INTO history_queue(run,ticket_key,stamp,seen,priority,pending)
            VALUES($r,$k,$stamp,$pass,$n,1)
            """, ("$r", s.Run), ("$k", key), ("$stamp", stamp), ("$pass", pass), ("$n", ordinal));
    }

    private static void SaveHistoryTitles(SqliteConnection c, SqliteTransaction tx, HistorySync s)
    {
        var index = ReadSearchIndex(c, tx, s.Run);
        var complete = s.LastFull != null && s.Cursor == null && s.Total == s.Indexed && s.LastFull == s.LastScanAt;
        SaveSearchIndexState(c, tx, index with { Indexed = s.Indexed, Expected = s.Total, TotalObservedAt = s.LastFull,
            Embedded = (int)ScalarLong(c, tx, "SELECT COUNT(*) FROM ticket_search_index_rows WHERE run_id=$r AND embedded=1", ("$r", s.Run)),
            State = complete ? "completed" : "running", UpdatedAt = DateTimeOffset.UtcNow });
        SaveHistory(c, tx, s);
    }

    internal Task AppendHistoryAsync(HistorySync s, TicketSearchIndexPage page, CancellationToken ct) => Run(c =>
    {
        var cursor = s.Cursor ?? throw new InvalidOperationException();
        var delta = s.Since != null;
        if (page.Scope != s.Scope) throw new TicketSyncScopeException("Changement de périmètre pendant la lecture.");
        var extend = !delta && cursor.Pages > 0 && cursor.NextStart == cursor.Expected && cursor.NextStart - cursor.LastStart < cursor.PageSize;
        var committed = extend ? cursor.NextStart - cursor.LastStart : 0;
        if (page.Start != (extend ? cursor.LastStart : cursor.NextStart) || page.Total is < 0 or > CaptureTicketLimit ||
            page.PageSize is < 1 or > 1000 || page.Rows.Count != Math.Min(page.Total - page.Start, page.PageSize) ||
            cursor.Pages > 0 && (page.Rows.Count <= committed || page.PageSize != cursor.PageSize) ||
            extend && (page with { Rows = page.Rows.Take(committed).ToArray() }).Hash != cursor.LastPageHash)
            throw new TicketSyncDriftException("La page ne correspond plus au point de reprise.");
        using var tx = c.BeginTransaction();
        foreach (var seed in page.Rows.Skip(committed))
        {
            ct.ThrowIfCancellationRequested();
            PutHistoryTitle(c, tx, s, seed, cursor.RunId, delta);
        }
        var next = page.Start + page.Rows.Count;
        s.Cursor = cursor with { Indexed = next, NextStart = next, LastStart = page.Start, PageSize = page.PageSize,
            Pages = cursor.Pages + (extend ? 0 : 1), LastPageHash = page.Hash, Expected = page.Total,
            FirstPageHash = page.Start == 0 ? page.Hash : cursor.FirstPageHash,
            FirstPageRows = page.Start == 0 ? page.Rows.Count : cursor.FirstPageRows,
            LastTicketId = page.Rows.LastOrDefault()?.Ticket.Id ?? cursor.LastTicketId, UpdatedAt = DateTimeOffset.UtcNow };
        if (!delta) s.Total = page.Total;
        SaveHistoryTitles(c, tx, s); ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
    }, ct);

    internal Task FinishHistoryScanAsync(HistorySync s, CancellationToken ct, bool catchUp = false) => Run(c =>
    {
        var pass = s.Cursor ?? throw new InvalidOperationException();
        if (pass.NextStart != pass.Expected || pass.Pages == 0) throw new TicketSyncDriftException("Lecture incomplète.");
        using var tx = c.BeginTransaction();
        var now = DateTimeOffset.UtcNow;
        if (s.Since == null)
        {
            // Withdraw titles only after both boundaries and the count have been verified.
            if (ScalarLong(c, tx, "SELECT COUNT(*) FROM history_queue WHERE run=$r AND seen=$p", ("$r", s.Run), ("$p", pass.RunId)) != pass.Expected)
                throw new TicketSyncDriftException("Le nombre de tickets distincts a changé.");
            using (var removed = Command(c, tx, "SELECT ticket_key FROM history_queue WHERE run=$r AND seen<>$p", ("$r", s.Run), ("$p", pass.RunId)))
            using (var rows = removed.ExecuteReader())
                while (rows.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    RevokeHistoryBody(c, tx, s.Scope, rows.GetString(0));
                }
            Execute(c, tx, """
                DELETE FROM ticket_search_index_rows WHERE run_id=$r AND ticket_key IN
                    (SELECT ticket_key FROM history_queue WHERE run=$r AND seen<>$p)
                """, ("$r", s.Run), ("$p", pass.RunId));
            Execute(c, tx, "DELETE FROM history_queue WHERE run=$r AND seen<>$p", ("$r", s.Run), ("$p", pass.RunId));
            s.Indexed = pass.NextStart; s.Total = pass.Expected; s.LastFull = now;
        }
        s.Cursor = null; s.LastScanAt = now;
        // Never advance to the *end* of a long scan. A ticket on page 1 can change on page 182.
        s.Watermark = pass.StartedAt;
        s.NextAt = s.NoDateFilter ? now.AddDays(1) : catchUp ? now : now.AddMinutes(30);
        SaveHistoryTitles(c, tx, s); ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
    }, ct);

    internal Task ResetHistoryPassAsync(HistorySync s, bool noFilter, CancellationToken ct) => Run(c =>
    {
        // Reload the committed state: an invalid page may have rolled back after preparing rows.
        using var tx = c.BeginTransaction();
        using var cmd = Command(c, tx, "SELECT data FROM history_pass WHERE run=$r", ("$r", s.Run));
        var saved = JsonSerializer.Deserialize<HistorySync>((string)cmd.ExecuteScalar()!, TicketLibraryRules.Json)!;
        saved.Cursor = null; saved.NextAt = null; saved.NoDateFilter |= noFilter;
        SaveHistory(c, tx, saved); tx.Commit(); return true;
    }, ct);

    internal Task<IReadOnlyList<TicketLibrarySeed>> HistoryBatchAsync(string run, CancellationToken ct)
        => Run<IReadOnlyList<TicketLibrarySeed>>(c =>
    {
        using var cmd = Command(c, null, """
            WITH retries AS (
                SELECT ticket_key FROM history_queue WHERE run=$r AND pending=1 AND retry BETWEEN 1 AND $now ORDER BY retry LIMIT 3
            ), oldest AS (
                SELECT ticket_key FROM history_queue WHERE run=$r AND pending=1 AND retry=0 ORDER BY priority LIMIT 5
            ), fresh AS (
                SELECT ticket_key FROM history_queue WHERE run=$r AND pending=1 AND retry=0 ORDER BY priority DESC LIMIT 25
            ), candidates AS (
                SELECT ticket_key,0 tier FROM retries UNION ALL SELECT ticket_key,1 FROM oldest
                UNION ALL SELECT ticket_key,2 FROM fresh
            )
            SELECT i.seed_json FROM candidates q JOIN ticket_search_index_rows i ON i.run_id=$r AND i.ticket_key=q.ticket_key
            GROUP BY q.ticket_key ORDER BY MIN(q.tier),i.ordinal DESC LIMIT 25
            """, ("$r", run), ("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        using var rd = cmd.ExecuteReader();
        var rows = new List<TicketLibrarySeed>();
        while (rd.Read()) rows.Add(JsonSerializer.Deserialize<TicketLibrarySeed>(rd.GetString(0), TicketLibraryRules.Json)!);
        return rows;
    }, ct);

    internal Task<HistoryCoverage> RecordHistoryBatchAsync(HistorySync s, IReadOnlyList<TicketLibrarySeed> batch,
        HashSet<string> confirmed, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        var now = DateTimeOffset.UtcNow;
        foreach (var row in batch)
        {
            var key = TicketLibraryRules.Key(row.Ticket);
            Execute(c, tx, confirmed.Contains(key)
                ? "UPDATE history_queue SET pending=0,failures=0,retry=0,checked=$now WHERE run=$r AND ticket_key=$k AND stamp=$s"
                : """
                  UPDATE history_queue SET failures=failures+1,retry=$now+MIN(86400,300*(1 << MIN(failures,9)))
                    WHERE run=$r AND ticket_key=$k AND stamp=$s
                  """, ("$r", s.Run), ("$k", key), ("$s", HistoryStamp(row)), ("$now", now.ToUnixTimeSeconds()));
        }
        using var cmd = Command(c, tx, """
            SELECT COUNT(*),COUNT(*) FILTER (WHERE failures>0),MIN(retry) FROM history_queue WHERE run=$r AND pending=1
            """, ("$r", s.Run));
        int pending, failed; long? retry;
        using (var rd = cmd.ExecuteReader())
        {
            rd.Read(); pending = rd.GetInt32(0); failed = rd.GetInt32(1); retry = rd.IsDBNull(2) ? null : rd.GetInt64(2);
        }
        if (pending == 0 && s.Cursor == null && s.LastScanAt != null && (s.LastCompletedAt == null || s.LastCompletedAt < s.LastScanAt))
        {
            s.LastCompletedAt = now; SaveHistory(c, tx, s);
        }
        ct.ThrowIfCancellationRequested(); tx.Commit();
        return new HistoryCoverage(s, pending, failed, retry > 0 ? DateTimeOffset.FromUnixTimeSeconds(retry.Value) : null);
    }, ct);
}
