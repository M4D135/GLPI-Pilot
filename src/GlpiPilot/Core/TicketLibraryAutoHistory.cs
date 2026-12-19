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
    // Keep the original finish line across pauses. Expected remains the last
    // observed native count for all intermediate boundary checks.
    public int? FirstTotal { get; set; }
    public DateOnly? Since { get; set; }
    public DateTimeOffset? LastFull { get; set; }
    public DateTimeOffset? LastScanAt { get; set; }
    public DateTimeOffset? LastCompletedAt { get; set; }
    public DateTimeOffset? Watermark { get; set; }
    public DateTimeOffset? NextAt { get; set; }
    public bool NoDateFilter { get; set; }
    public DateTimeOffset? RetryDateFilterAt { get; set; }
    public string Package { get; set; } = "";
    public long Imported { get; set; }
    public bool ImportComplete { get; set; }
    public bool Due => Cursor != null || NextAt == null || NextAt <= DateTimeOffset.UtcNow;

    public void StartPass(DateTimeOffset now)
    {
        if (Cursor != null) return;
        // A transient form failure or GLPI upgrade must not force daily full
        // inventories for the lifetime of the installation.
        if (NoDateFilter && (RetryDateFilterAt is null || RetryDateFilterAt <= now))
        {
            NoDateFilter = false;
            RetryDateFilterAt = null;
        }
        Since = !NoDateFilter && Watermark is { } mark && LastFull > now.AddDays(-7) && mark <= now
            ? DateOnly.FromDateTime(mark.UtcDateTime).AddDays(-1) : null;
        FirstTotal = null;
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
        -- Avoid scanning up to a million pending entries after every 25 reads.
        -- A pre-existing queue is counted once, at its first status request.
        CREATE TABLE IF NOT EXISTS history_workload(
            run TEXT PRIMARY KEY REFERENCES history_pass(run) ON DELETE CASCADE,
            pending INTEGER NOT NULL, failed INTEGER NOT NULL);
        CREATE TRIGGER IF NOT EXISTS history_queue_add AFTER INSERT ON history_queue WHEN NEW.pending=1 BEGIN
            UPDATE history_workload SET pending=pending+1,failed=failed+(NEW.failures>0) WHERE run=NEW.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_queue_remove AFTER DELETE ON history_queue WHEN OLD.pending=1 BEGIN
            UPDATE history_workload SET pending=pending-1,failed=failed-(OLD.failures>0) WHERE run=OLD.run;
        END;
        CREATE TRIGGER IF NOT EXISTS history_queue_change AFTER UPDATE OF pending,failures ON history_queue
          WHEN OLD.pending<>NEW.pending OR (OLD.failures>0)<>(NEW.failures>0) BEGIN
            UPDATE history_workload SET pending=pending+NEW.pending-OLD.pending,
              failed=failed+(NEW.pending=1 AND NEW.failures>0)-(OLD.pending=1 AND OLD.failures>0)
              WHERE run=NEW.run;
        END;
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
            var titleIndex = ReadSearchIndex(c, tx, existing.Run);
            if (titleIndex.Installation != installation || titleIndex.Scope != scope ||
                titleIndex.SourceKey != HistorySync.IndexKey(source, scope))
                throw new TicketSyncScopeException("L’index des titres ne correspond plus à l’historique.");
            EnsureSearchIndexVectorModel(c, tx, titleIndex);
            ct.ThrowIfCancellationRequested();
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

    internal static string HistoryStamp(TicketLibrarySeed row) => TicketActionService.Hash(TicketLibraryRules.Serialize(new
    {
        row.LastModifiedRaw, row.Status, row.StatusCode, row.Title, row.Category,
        fields = row.LastModifiedRaw.Length == 0 ? row.IndexValues : null
    }));

    // Both queues share the existing ordered index. The magnitude remains the
    // original arrival order. Status chooses a lane, never proof of a solution.
    private static bool HistoryResolved(TicketLibrarySeed seed) =>
        (seed.StatusCode ?? LibraryCollectionScopePlanner.ParseStatusCode(seed.Status)) is 5 or 6;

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
        using var old = Command(c, tx, "SELECT stamp,priority FROM history_queue WHERE run=$r AND ticket_key=$k", ("$r", s.Run), ("$k", key));
        string? previous = null;
        long oldPriority = 0;
        using (var rd = old.ExecuteReader())
            if (rd.Read()) { previous = rd.GetString(0); oldPriority = rd.GetInt64(1); }
        if (previous == stamp)
        {
            // A positive modification filter is meaningful even when the
            // displayed version is blank, relative or otherwise ambiguous.
            // If GLPI supports neither signal, periodically revalidate such
            // tickets on the regular inventory, preserving the queue order.
            if ((delta || s.NoDateFilter) && (seed.LastModifiedRaw.Length == 0 || seed.LastModifiedPrecision == "unknown"))
            {
                var priority = s.Ordinal + 1;
                using var refresh = Command(c, tx, "UPDATE history_queue SET pending=1,priority=$n WHERE run=$r AND ticket_key=$k AND pending=0 AND checked<$cut",
                    ("$r", s.Run), ("$k", key), ("$n", HistoryResolved(seed) ? -priority : priority),
                    ("$cut", (delta ? DateTimeOffset.UtcNow.AddHours(-6) : DateTimeOffset.UtcNow.AddDays(-7)).ToUnixTimeSeconds()));
                if (refresh.ExecuteNonQuery() != 0) s.Ordinal = priority;
            }
            // Previous releases used only positive priorities. Migrate as we
            // encounter each row without rebuilding the entire queue at startup.
            if (oldPriority > 0 && HistoryResolved(seed))
                Execute(c, tx, "UPDATE history_queue SET priority=-priority WHERE run=$r AND ticket_key=$k AND priority>0 AND pending=1",
                    ("$r", s.Run), ("$k", key));
            if (!delta)
                Execute(c, tx, "UPDATE history_queue SET seen=$p WHERE run=$r AND ticket_key=$k",
                    ("$p", pass), ("$r", s.Run), ("$k", key));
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
            INSERT INTO history_queue(run,ticket_key,stamp,seen,priority,pending)
            VALUES($r,$k,$stamp,$pass,$n,1)
            ON CONFLICT(run,ticket_key) DO UPDATE SET stamp=excluded.stamp,seen=excluded.seen,
                priority=excluded.priority,pending=1,failures=0,retry=0,checked=0
            """, ("$r", s.Run), ("$k", key), ("$stamp", stamp), ("$pass", pass), ("$n", HistoryResolved(seed) ? -ordinal : ordinal));
    }

    private static void SaveHistoryTitles(SqliteConnection c, SqliteTransaction tx, HistorySync s)
    {
        var index = EnsureSearchIndexVectorModel(c, tx, ReadSearchIndex(c, tx, s.Run));
        var complete = s.LastFull != null && s.Cursor == null && s.Total == s.Indexed && s.LastFull == s.LastScanAt;
        SaveSearchIndexState(c, tx, index with { Indexed = s.Indexed, Expected = s.Total, TotalObservedAt = s.LastFull,
            State = complete ? "completed" : "running", UpdatedAt = DateTimeOffset.UtcNow });
        SaveHistory(c, tx, s);
    }

    // A long browser request can return after another reader has committed a
    // replacement checkpoint. Never replay that page over a newer receipt.
    private static HistorySync StoredHistory(SqliteConnection c, SqliteTransaction tx, HistorySync state)
    {
        using var cmd = Command(c, tx, "SELECT data FROM history_pass WHERE run=$r", ("$r", state.Run));
        if (cmd.ExecuteScalar() is not string json ||
            JsonSerializer.Deserialize<HistorySync>(json, TicketLibraryRules.Json) is not { } saved ||
            saved.Source != state.Source || saved.Scope != state.Scope || saved.Installation != state.Installation || saved.Run != state.Run)
            throw new TicketSyncScopeException("L’origine de l’historique a changé pendant la lecture.");
        return saved;
    }

    private static bool SameHistoryCheckpoint(HistorySync saved, HistorySync state, bool replaceInterruptedPass = false) =>
        saved.Ordinal == state.Ordinal && saved.Indexed == state.Indexed && saved.LastScanAt == state.LastScanAt &&
        (state.Cursor is { Pages: 0 } ? saved.Cursor == null || replaceInterruptedPass :
            saved.Cursor?.RunId == state.Cursor?.RunId && saved.Cursor?.NextStart == state.Cursor?.NextStart &&
            saved.Cursor?.LastPageHash == state.Cursor?.LastPageHash);

    internal Task AppendHistoryAsync(HistorySync s, TicketSearchIndexPage page, CancellationToken ct) => Run(c =>
    {
        var cursor = s.Cursor ?? throw new InvalidOperationException();
        var delta = s.Since != null;
        if (page.Scope != s.Scope || cursor.Scope != s.Scope || cursor.SourceKey != s.Source || cursor.Installation != s.Installation)
            throw new TicketSyncScopeException("Changement de périmètre pendant la lecture.");
        var extend = !delta && cursor.Pages > 0 && cursor.NextStart == cursor.Expected && cursor.NextStart - cursor.LastStart < cursor.PageSize;
        var committed = extend ? cursor.NextStart - cursor.LastStart : 0;
        if (page.Start < 0 || page.Start != (extend ? cursor.LastStart : cursor.NextStart) || page.Total is < 0 or > CaptureTicketLimit ||
            page.Total < cursor.Expected || committed < 0 ||
            page.PageSize is < 1 or > 1000 || page.Rows.Count != Math.Min(page.Total - page.Start, page.PageSize) ||
            cursor.Pages > 0 && (page.Rows.Count <= committed || page.PageSize != cursor.PageSize) ||
            extend && (page with { Rows = page.Rows.Take(committed).ToArray() }).Hash != cursor.LastPageHash)
            throw new TicketSyncDriftException("La page ne correspond plus au point de reprise.");
        // A delta can overlap its previous page when an older ID has just
        // changed. A full pass must advance strictly even across a restart.
        ulong previous = 0;
        if (!delta && cursor.NextStart > 0 &&
            !ulong.TryParse(cursor.LastTicketId, NumberStyles.None, CultureInfo.InvariantCulture, out previous))
            throw new TicketSyncDriftException("La dernière borne GLPI enregistrée est illisible.");
        var pending = s with { FirstTotal = s.FirstTotal ?? cursor.Expected ?? page.Total };
        using var tx = c.BeginTransaction();
        // A fresh manual inventory may supersede an interrupted automatic one.
        if (!SameHistoryCheckpoint(StoredHistory(c, tx, s), s, replaceInterruptedPass: true))
            throw new TicketSyncDriftException("Une page plus récente de l’historique est déjà enregistrée.");
        foreach (var seed in page.Rows.Skip(committed))
        {
            ct.ThrowIfCancellationRequested();
            if (!ulong.TryParse(seed.Ticket.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var current) || current <= previous)
                throw new TicketSyncDriftException("La page GLPI contient un doublon ou des identifiants hors ordre.");
            previous = current;
            PutHistoryTitle(c, tx, pending, seed, cursor.RunId, delta);
        }
        var next = page.Start + page.Rows.Count;
        // Do not chase an unbounded tail of new IDs. Keep this entire native
        // page and verify its boundaries. Stop early only when every cached
        // title is in this prefix, so no unvisited title can be withdrawn.
        // Never clip a delta: older IDs may have shifted behind its cursor.
        var finishPrefix = !delta && !s.NoDateFilter && next >= pending.FirstTotal && pending.Indexed == next;
        var hash = page.Hash;
        pending.Cursor = cursor with { Indexed = next, NextStart = next, LastStart = page.Start, PageSize = page.PageSize,
            Pages = cursor.Pages + (extend ? 0 : 1), LastPageHash = hash, Expected = finishPrefix ? next : page.Total,
            FirstPageHash = page.Start == 0 ? hash : cursor.FirstPageHash,
            FirstPageRows = page.Start == 0 ? page.Rows.Count : cursor.FirstPageRows,
            LastTicketId = page.Rows.LastOrDefault()?.Ticket.Id ?? cursor.LastTicketId, UpdatedAt = DateTimeOffset.UtcNow };
        if (!delta) pending.Total = page.Total;
        SaveHistoryTitles(c, tx, pending); ct.ThrowIfCancellationRequested(); tx.Commit();
        // An interrupted write leaves both the durable and live cursors at
        // the previous page. A retry in the same process needs no rollback.
        s.Indexed = pending.Indexed; s.Ordinal = pending.Ordinal; s.Total = pending.Total;
        s.Cursor = pending.Cursor; s.FirstTotal = pending.FirstTotal;
        return true;
    }, ct);

    internal Task FinishHistoryScanAsync(HistorySync s, CancellationToken ct, bool catchUp = false, int? observedTotal = null) => Run(c =>
    {
        var pass = s.Cursor ?? throw new InvalidOperationException();
        if (pass.NextStart != pass.Expected || pass.Pages == 0) throw new TicketSyncDriftException("Lecture incomplète.");
        using var tx = c.BeginTransaction();
        if (!SameHistoryCheckpoint(StoredHistory(c, tx, s), s))
            throw new TicketSyncDriftException("La liste vérifiée a été remplacée pendant la lecture de ses bornes.");
        var now = DateTimeOffset.UtcNow;
        var pending = s with { Cursor = null, FirstTotal = null, LastScanAt = now, Watermark = pass.StartedAt };
        if (s.Since == null)
        {
            var observed = observedTotal ?? s.Total ?? pass.NextStart;
            if (observed < pass.NextStart || observed > CaptureTicketLimit)
                throw new TicketSyncDriftException("Le total GLPI n’est plus compatible avec la liste vérifiée.");
            catchUp |= observed > pass.NextStart;
            // Withdraw titles only after both boundaries and the count have been verified.
            if (ScalarLong(c, tx, "SELECT COUNT(*) FROM history_queue WHERE run=$r AND seen=$p", ("$r", s.Run), ("$p", pass.RunId)) != pass.Expected)
                throw new TicketSyncDriftException("Le nombre de tickets distincts a changé.");
            if (s.Indexed != pass.NextStart)
            {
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
            }
            pending.Indexed = pass.NextStart; pending.Total = observed; pending.LastFull = now;
        }
        // Never advance to the *end* of a long scan. A ticket on page 1 can change on page 182.
        // Even a stable count can hide changes to the first pages of a long
        // inventory. Only full scans request immediate catch-up: a slow delta
        // must always yield time to detail reads.
        var catchUpNow = s.Since == null && (catchUp || now - pass.StartedAt >= TimeSpan.FromMinutes(30));
        pending.NextAt = s.NoDateFilter ? now.AddDays(1) : catchUpNow ? now : now.AddMinutes(30);
        SaveHistoryTitles(c, tx, pending); ct.ThrowIfCancellationRequested(); tx.Commit();
        s.Cursor = null; s.FirstTotal = null; s.LastScanAt = now; s.Watermark = pending.Watermark;
        s.Indexed = pending.Indexed; s.Total = pending.Total; s.LastFull = pending.LastFull; s.NextAt = pending.NextAt;
        return true;
    }, ct);

    internal Task<bool> ResetHistoryPassAsync(HistorySync s, bool noFilter, CancellationToken ct) => Run(c =>
    {
        // Reload the committed state: an invalid page may have rolled back after preparing rows.
        using var tx = c.BeginTransaction();
        var saved = StoredHistory(c, tx, s);
        if (!SameHistoryCheckpoint(saved, s)) return false;
        saved.Cursor = null; saved.FirstTotal = null; saved.NextAt = null; saved.NoDateFilter |= noFilter;
        if (noFilter) saved.RetryDateFilterAt = DateTimeOffset.UtcNow.AddDays(7);
        SaveHistory(c, tx, saved); tx.Commit(); return true;
    }, ct);

    // The tickets listed by the current full pass, in the order of GLPI.
    internal Task<string[]> HistoryPassIdsAsync(HistorySync s, CancellationToken ct) => Run(c =>
    {
        using var cmd = Command(c, null, """
            SELECT i.ticket_id FROM history_queue q JOIN ticket_search_index_rows i ON i.run_id=q.run AND i.ticket_key=q.ticket_key
            WHERE q.run=$r AND q.seen=$p ORDER BY CAST(i.ticket_id AS INTEGER)
            """, ("$r", s.Run), ("$p", s.Cursor?.RunId ?? ""));
        using var rd = cmd.ExecuteReader();
        var ids = new List<string>();
        while (rd.Read()) ids.Add(rd.GetString(0));
        ct.ThrowIfCancellationRequested();
        return ids.ToArray();
    }, ct);

    // Resume a full pass after the last page that GLPI still returns unchanged. The titles read
    // further on leave the pass, not the cache: they are listed again, and a ticket that GLPI no
    // longer returns is withdrawn when the pass ends.
    internal Task<bool> RewindHistoryAsync(HistorySync s, TicketSearchIndexPage last, CancellationToken ct) => Run(c =>
    {
        var cursor = s.Cursor ?? throw new InvalidOperationException();
        var next = Math.Min(cursor.NextStart, last.Start + cursor.PageSize);
        var kept = last with { Rows = last.Rows.Take(Math.Max(0, next - last.Start)).ToArray() };
        var edge = kept.Rows.LastOrDefault()?.Ticket.Id ?? "";
        if (s.Since != null || last.Scope != s.Scope || last.PageSize != cursor.PageSize || kept.Rows.Count == 0
            || kept.Rows.Count != next - last.Start || last.Total < next || last.Total > CaptureTicketLimit
            || !long.TryParse(edge, NumberStyles.None, CultureInfo.InvariantCulture, out var limit)) return false;
        using var tx = c.BeginTransaction();
        if (!SameHistoryCheckpoint(StoredHistory(c, tx, s), s)) return false;
        if (next < cursor.NextStart)
            Execute(c, tx, """
                UPDATE history_queue SET seen='' WHERE run=$r AND seen=$p AND ticket_key IN
                    (SELECT ticket_key FROM ticket_search_index_rows WHERE run_id=$r AND CAST(ticket_id AS INTEGER)>$last)
                """, ("$r", s.Run), ("$p", cursor.RunId), ("$last", limit));
        var pending = s with { Total = last.Total, FirstTotal = Math.Min(s.FirstTotal ?? last.Total, last.Total) };
        pending.Cursor = cursor with { Indexed = next, NextStart = next, LastStart = last.Start, Pages = last.Start / cursor.PageSize + 1,
            LastPageHash = kept.Hash, LastTicketId = edge, Expected = last.Total,
            FirstPageHash = last.Start == 0 ? kept.Hash : cursor.FirstPageHash,
            FirstPageRows = last.Start == 0 ? kept.Rows.Count : cursor.FirstPageRows, UpdatedAt = DateTimeOffset.UtcNow };
        SaveHistoryTitles(c, tx, pending); ct.ThrowIfCancellationRequested(); tx.Commit();
        s.Cursor = pending.Cursor; s.Total = pending.Total; s.FirstTotal = pending.FirstTotal;
        return true;
    }, ct);

    internal Task<IReadOnlyList<TicketLibrarySeed>> HistoryBatchAsync(string run, CancellationToken ct)
        => Run<IReadOnlyList<TicketLibrarySeed>>(c =>
    {
        // Reserve capacity for retries, the longest-waiting cases and new
        // unresolved incidents. Prefer recent closed/resolved tickets for all
        // remaining slots. Each lane can fill a whole batch by itself.
        using var cmd = Command(c, null, """
            WITH retries AS (
                SELECT ticket_key,retry FROM history_queue
                WHERE run=$r AND pending=1 AND retry BETWEEN 1 AND $now ORDER BY retry LIMIT 25
            ), old_resolved AS (
                SELECT ticket_key,-priority n FROM history_queue
                WHERE run=$r AND pending=1 AND retry=0 AND priority<0 ORDER BY priority DESC LIMIT 5
            ), old_other AS (
                SELECT ticket_key,priority n FROM history_queue
                WHERE run=$r AND pending=1 AND retry=0 AND priority>=0 ORDER BY priority LIMIT 5
            ), oldest AS (
                SELECT * FROM old_resolved UNION ALL SELECT * FROM old_other ORDER BY n LIMIT 5
            ), resolved AS (
                SELECT ticket_key,priority FROM history_queue
                WHERE run=$r AND pending=1 AND retry=0 AND priority<0 ORDER BY priority LIMIT 25
            ), other AS (
                SELECT ticket_key,-priority priority_order FROM history_queue
                WHERE run=$r AND pending=1 AND retry=0 AND priority>=0 ORDER BY priority DESC LIMIT 25
            ), candidates AS (
                SELECT ticket_key,0 tier,retry n FROM (SELECT * FROM retries ORDER BY retry LIMIT 3)
                UNION ALL SELECT ticket_key,1,n FROM oldest
                UNION ALL SELECT ticket_key,2,priority_order FROM (SELECT * FROM other ORDER BY priority_order LIMIT 5)
                UNION ALL SELECT ticket_key,3,priority FROM resolved
                UNION ALL SELECT ticket_key,4,priority_order FROM other
                UNION ALL SELECT ticket_key,5,retry FROM retries
            ), ranked AS (
                SELECT ticket_key,tier,n,ROW_NUMBER() OVER (PARTITION BY ticket_key ORDER BY tier,n) position
                FROM candidates
            ), chosen AS (
                SELECT ticket_key,tier,n FROM ranked WHERE position=1 ORDER BY tier,n,ticket_key LIMIT 25
            )
            SELECT i.seed_json FROM chosen q JOIN ticket_search_index_rows i ON i.run_id=$r AND i.ticket_key=q.ticket_key
            ORDER BY q.tier,q.n,q.ticket_key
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
            if (confirmed.Contains(key)) continue;
            Execute(c, tx, """
                UPDATE history_queue SET failures=failures+1,retry=$now+MIN(86400,300*(1 << MIN(failures,9)))
                WHERE run=$r AND ticket_key=$k AND stamp=$s AND pending=1
                """, ("$r", s.Run), ("$k", key), ("$s", HistoryStamp(row)), ("$now", now.ToUnixTimeSeconds()));
        }
        if (ScalarLong(c, tx, "SELECT COUNT(*) FROM history_workload WHERE run=$r", ("$r", s.Run)) == 0)
            Execute(c, tx, """
                INSERT INTO history_workload(run,pending,failed)
                SELECT $r,COUNT(*),COUNT(*) FILTER (WHERE failures>0) FROM history_queue WHERE run=$r AND pending=1
                """, ("$r", s.Run));
        using var cmd = Command(c, tx, """
            SELECT pending,failed,(SELECT MIN(retry) FROM history_queue WHERE run=$r AND pending=1 AND retry>0)
            FROM history_workload WHERE run=$r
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
