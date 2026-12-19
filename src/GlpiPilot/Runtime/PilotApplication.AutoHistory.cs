using GlpiPilot.Core;
using System.IO;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record HistoryStatus(string Source, string Phase, string Message, DateTimeOffset? Wake,
        int? Total = null, int Indexed = 0, int Pending = 0, int Failed = 0, DateTimeOffset? LastScanAt = null,
        DateTimeOffset? LastCompletedAt = null);
    private volatile HistoryStatus? _history;
    private static bool HistoryNeedsExclusiveAccess(string operation) =>
        operation.StartsWith("collect.", StringComparison.Ordinal) || operation.StartsWith("records.", StringComparison.Ordinal)
        || operation.StartsWith("sources.", StringComparison.Ordinal) || operation.StartsWith("tickets.", StringComparison.Ordinal)
        || operation is "cache.restore" or "history.open" or "library.capture" or "library.settings.save" or "library.collection.preview"
            or "library.collection.resumePreview" or "library.index.start" or "library.index.embed"
            or "library.index.settings" or "library.index.resume" or "library.index.pause"
            or "relais.agent.master" or "profile.select" or "profile.configure" or "app.demo"
            or "deployment.apply" or "settings.save" or "library.loadRecords";

    private bool HistoryLive() => !_disposed && !IsSimulationInstance && !IsTestMode && !ConversationOnly && !SessionLocked
        && !IsFileSource && !IsCachedSource && !IsHistorical && (TargetUrlPolicy.IsPortalRoot(Settings.PortalUrl) || TargetUrlPolicy.IsTicketList(Settings.PortalUrl, Settings.PortalUrl))
        && Browser.HasMatchingBrowserContext(Settings);

    private bool HistoryRunning(string source)
    {
        lock (_ticketSearchIndexGate) return _ticketSearchIndexJob is { History: true } job
            && job.Checkpoint.SourceKey == source && !job.Completion.IsCompleted;
    }

    private async Task StopHistoryAsync()
    {
        TicketSearchIndexJob? job;
        lock (_ticketSearchIndexGate) job = _ticketSearchIndexJob;
        if (job is not { History: true } || job.Completion.IsCompleted) return;
        CancelDocumentStep(job.Cancellation);
        await job.Completion.ConfigureAwait(false);
    }

    private void RegisterHistoryOperations()
    {
        Register("library.history.package", DecideHistoryPackageAsync);
        Register("library.history.get", (_, ct) => HistoryStatusAsync(ct));
        Register("library.history.pause", async (_, ct) =>
        {
            RequireTicketSearchIndex();
            var source = TicketSearchIndexSourceKey();
            await TicketLibrary.HistoryEnabledAsync(source, ct, false);
            await StopHistoryAsync();
            SetHistoryStatus(source, "paused", "Synchronisation suspendue. La progression est conservée.");
            return await HistoryStatusAsync(ct);
        });
        Register("library.history.resume", async (_, ct) =>
        {
            RequireTicketSearchIndex();
            await TicketLibrary.HistoryEnabledAsync(TicketSearchIndexSourceKey(), ct, true);
            await StartHistoryIfDueAsync(true, ct);
            return await HistoryStatusAsync(ct);
        });
    }

    private async Task<object?> HistoryStatusAsync(CancellationToken ct)
    {
        if (SessionLocked || IsTestMode || IsSimulationInstance || IsHistorical || ConversationOnly || IsFileSource || IsCachedSource
            || !Uri.TryCreate(Settings.PortalUrl, UriKind.Absolute, out _)) return new { available = false };
        var source = TicketSearchIndexSourceKey();
        var store = TicketLibrary;
        var enabled = await store.HistoryEnabledAsync(source, ct);
        if (SessionLocked || ConversationOnly || IsTestMode || !ReferenceEquals(store, TicketLibrary) || source != TicketSearchIndexSourceKey())
            return new { available = false };
        var status = _history;
        if (status?.Source != source) status = new(source, "waiting", "Démarrage automatique dès que la session GLPI est ouverte.", null);
        var bge = _historyBge;
        if (bge?.Source != source) bge = null;
        var counts = bge?.Counts;
        var suspended = Volatile.Read(ref _ticketSearchIndexPauses) > 0;
        var bgeState = RelaisSleeping ? "disabled"
            : !enabled || !HistoryLive() || suspended ? "waiting" : bge?.State ?? "waiting";
        return new { available = true, enabled, suspended, running = HistoryRunning(source),
            embedded = bge?.Embedded,
            contentBge = new
            {
                state = bgeState, tickets = counts?.Tickets, readyTickets = counts?.ReadyTickets,
                passages = counts?.Passages, readyPassages = counts?.ReadyPassages,
                solutions = counts?.Solutions, readySolutions = counts?.ReadySolutions,
                queued = counts?.Queued, skipped = counts?.Skipped, reviewed = counts?.Reviewed,
                reason = RelaisSleeping ? "Les moteurs sont déchargés. Réactivez-les pour reprendre." :
                    bgeState is "disabled" or "retry" ? bge?.Reason : null
            },
            phase = enabled ? status.Phase : "paused",
            message = enabled ? status.Message : "Synchronisation suspendue sur ce poste. Les données déjà lues sont conservées.",
            status.Total, status.Indexed, details = status.Indexed - status.Pending, status.Pending, status.Failed,
            status.LastCompletedAt, status.LastScanAt, nextAt = enabled ? status.Wake : null };
    }

    private void SetHistoryStatus(string source, string phase, string message, DateTimeOffset? wake = null, HistoryCoverage? coverage = null)
    {
        var old = _history;
        if (old?.Source != source) old = new(source, phase, message, wake);
        _history = coverage is null ? old with { Phase = phase, Message = message, Wake = wake }
            : new(source, phase, message, wake, coverage.State.Total, coverage.State.Indexed, coverage.Pending, coverage.Failed,
                coverage.State.LastScanAt, coverage.State.LastCompletedAt);
        if (!_disposed) Publish("library.history.progress", new { });
    }

    private void HistoryProgress(TicketSearchIndexJob job, string phase, string message, HistoryCoverage? coverage = null,
        DateTimeOffset? wake = null)
    {
        job.Phase = phase;
        SetHistoryStatus(job.Checkpoint.SourceKey, phase, message, wake, coverage);
    }

    // Desktop's existing idle tick drives admission. No daemon, parallel browser session
    // or network access on the offline, user-only, simulation or locked paths.
    private async Task StartHistoryIfDueAsync(bool force, CancellationToken ct)
    {
        if (!HistoryLive() || TicketSearchIndexWorking || EditorOpen || AutomaticRestorationPending() || !_networkAvailable()) return;
        lock (_collectionGate) if (_collectionCancellation != null) return;
        var source = TicketSearchIndexSourceKey();
        if (!force && _history is { } status && status.Source == source && status.Wake > DateTimeOffset.UtcNow) return;
        var store = TicketLibrary;
        if (!await store.HistoryEnabledAsync(source, ct)) return;
        lock (_ticketSearchIndexGate)
        {
            if (_disposed || TicketSearchIndexWorking || !HistoryLive() || _ticketSearchIndexPauses > 0
                || !ReferenceEquals(store, TicketLibrary) || source != TicketSearchIndexSourceKey()) return;
            var settings = Settings.Copy();
            TicketLibraryAcquisition.SetFullInventoryCapacity(settings); settings.ExpectedTotal = null;
            var checkpoint = new TicketSearchIndexState { SourceKey = source, Installation = ObjectIdentity.Installation(settings.PortalUrl) };
            var job = new TicketSearchIndexJob(_lifetime.Token, store, settings, LibrarySettings.Copy(), checkpoint, false) { History = true };
            _ticketSearchIndexJob = job;
            job.Completion = Task.Run(() => RunHistoryAsync(job, force));
        }
    }

    private async Task RunHistoryAsync(TicketSearchIndexJob job, bool force)
    {
        var store = job.Store;
        var source = job.Checkpoint.SourceKey;
        var ct = job.Cancellation.Token;
        HistorySync? state = null;
        try
        {
            // A pause can land between the idle tick's database read and job
            // registration. Recheck once before opening any browser page.
            if (!await store.HistoryEnabledAsync(source, ct)) return;
            HistoryProgress(job, "waiting", "Vérification de la session et des entités GLPI.");
            var scope = await TicketSearchIndexStepAsync(job, step => HistoryScopeAsync(job, step));
            state = await store.OpenHistoryAsync(source, job.Checkpoint.Installation, scope, ct);
            if (_historyBge?.Run != state.Run) _historyBge = null;
            else if (force && _historyBge is { State: "retry" } old) _historyBge = old with { State = "waiting", RetryAt = null };
            var stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
            HistoryProgress(job, "waiting", "Reprise du dernier point enregistré.", stats);
            try
            {
                if (!await RestoreHistoryPackAsync(job, state, ct)) return;
            }
            // A local base that is busy or full says nothing against the pack: its import goes on later from the last committed lot.
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException
                or Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: not (5 or 6 or 13) })
            {
                ct.ThrowIfCancellationRequested();
                state = await store.OpenHistoryAsync(source, job.Checkpoint.Installation, scope, ct);
                state.Watermark = null; state.LastFull = null; state.NextAt = null;
                await store.RememberHistoryPackageAsync(state, "", false, ct);
                Log("Historique de l’Assistant · cache fourni illisible ou incomplet. Vérification de la liste auprès de GLPI.");
            }
            // One pause boundary for the two activities. A chat or session lock
            // cancels them together and waits until both have released their work.
            var resume = false;
            await TicketSearchIndexStepAsync(job, async step =>
            {
                if (resume)
                {
                    if (await HistoryScopeAsync(job, step) != scope)
                        throw new TicketSyncScopeException("Le périmètre a changé pendant la pause.");
                    // A cancelled transaction may have modified its in-memory cursor.
                    state = await store.OpenHistoryAsync(source, job.Checkpoint.Installation, scope, step);
                }
                resume = true;
                if (force) { state.NextAt = null; force = false; }
                await RunHistoryWorkAsync(job, state, step);
                return true;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { HistoryProgress(job, "waiting", "Progression conservée. Reprise au prochain créneau disponible."); }
        catch (Exception ex)
        {
            if (state != null && ex is TicketSyncDriftException or TicketSyncFilterException)
            {
                try { await store.ResetHistoryPassAsync(state, ex is TicketSyncFilterException, ct); }
                catch (Exception) { /* The previous checkpoint remains authoritative. */ }
            }
            if (ex is TicketSyncScopeException) { _history = null; _historyBge = null; }
            // Another local writer had the base: GLPI did not fail, and nothing has to wait five minutes.
            var occupied = ex is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 };
            HistoryProgress(job, "attention", HistoryFailure(ex) + " Reprise automatique.", wake: DateTimeOffset.UtcNow.AddSeconds(occupied ? 20 : 300));
        }
        finally
        {
            job.Cancellation.Dispose();
            if (!_disposed) Publish("library.history.progress", new { });
        }
    }

    private static string HistoryFailure(Exception error) => error switch
    {
        TicketSyncScopeException => "Compte ou entités modifiés. Le périmètre sera vérifié de nouveau.",
        TicketSyncFilterException => "Filtre de modification indisponible. La liste sera comparée aux versions locales.",
        TicketSyncDriftException => "La pagination a changé. Nouvelle vérification de la liste sans effacer les fiches.",
        LibraryCollectorLeaseException => "Un autre poste utilise la collecte partagée.",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 } => "Le cache local est occupé.",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } => "Le disque du cache local est plein. Libérez de l’espace.",
        IOException or Microsoft.Data.Sqlite.SqliteException => "Vérifiez le cache local, l’espace disque et le pack.",
        _ => "Vérifiez la session GLPI, la connexion et les droits de lecture."
    };

    // Bound a shared collector lease to one GLPI page or detail batch. Never hold it
    // while waiting for chat, reading the private distribution or embedding locally.
    private Task<string> HistoryScopeAsync(TicketSearchIndexJob job, CancellationToken ct) =>
        HistoryReadAsync(job, step => Browser.ReadTicketSearchIndexScopeAsync(job.Settings, step, history: true), ct);

    private async Task<T> HistoryReadAsync<T>(TicketSearchIndexJob job, Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        await WaitForHistorySlotAsync(job, ct);
        await using var lease = await LibraryCollectorLease.AcquireAsync(job.Preferences, job.Checkpoint.Installation,
            job.Preferences.PostgresEnabled ? LibraryConnectionPassword(job.Preferences) : "", ct);
        using var pacing = LibraryCollectionPacer.Enter(HistoryPacing(),
            (requests, _) => job.Requests = requests, lease.VerifyAsync);
        return await read(ct);
    }

    // One second between GLPI requests and a pause after each lot on a real portal.
    // A rehearsal against a simulated portal may shorten the delay, only inside the
    // isolated test profile: a workstation never reads this variable.
    private static LibraryCollectionOptions HistoryPacing()
    {
        var options = new LibraryCollectionOptions { DelayMilliseconds = 1000 };
        if (AppPaths.TestDataRoot is null || !int.TryParse(Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_HISTORY_DELAY_MS"), out var delay)) return options;
        options.LargeInventory = true;
        options.DelayMilliseconds = Math.Clamp(delay, 100, 1000);
        options.BatchPauseSeconds = 0;
        return options;
    }

    private async Task WaitForHistorySlotAsync(TicketSearchIndexJob job, CancellationToken ct)
    {
        while (IsBusy) await Task.Delay(200, ct);
        ct.ThrowIfCancellationRequested();
        if (!HistoryLive() || TicketSearchIndexSourceKey() != job.Checkpoint.SourceKey || !ReferenceEquals(job.Store, TicketLibrary))
            throw new TicketSyncScopeException("La source GLPI ou le dossier de l’index a changé.");
    }

    private async Task ScanHistoryAsync(TicketSearchIndexJob job, HistorySync state, Action changed, CancellationToken ct)
    {
        state.StartPass(DateTimeOffset.UtcNow);
        var moved = 0;
        while (state.Cursor is { } cursor)
        {
            var delta = state.Since.HasValue;
            var verify = cursor.Pages != 0 && cursor.Expected == cursor.NextStart;
            var stats = await job.Store.RecordHistoryBatchAsync(state, [], [], ct);
            var action = delta ? "Modifications GLPI" : "Tous les statuts GLPI";
            HistoryProgress(job, delta ? "delta" : "index", verify ? action + " · vérification des limites de la liste."
                : $"{action} · page {cursor.Pages + 1:N0} · {cursor.NextStart:N0} lignes lues." + (delta ? "" : " Les fiches suivent."), stats);
            try
            {
                if (!verify)
                {
                    var page = await Read(false);
                    foreach (var seed in page.Rows) NormalizeLibraryDate(seed, job.Preferences);
                    await job.Store.AppendHistoryAsync(state, page, ct);
                    moved = 0;
                    changed();
                    continue;
                }
                // The native verifier checked the committed prefix of both boundaries.
                // New IDs can keep arriving indefinitely. Freeze this verified prefix
                // and pick up additions immediately in an overlapping modification pass.
                var observed = delta ? cursor.NextStart : (await Read(true)).Total;
                if (observed < cursor.NextStart) throw new TicketSyncDriftException("La liste a diminué.");
                await job.Store.FinishHistoryScanAsync(state, ct, observed > cursor.NextStart, delta ? null : observed);
                if (!delta) RememberTicketTotal(cursor with { Expected = observed, TotalObservedAt = DateTimeOffset.UtcNow });
                break;
            }
            catch (TicketSyncDriftException) when (!delta && cursor.Pages > 0 && moved < 3)
            {
                moved++;
                if (!await RealignHistoryAsync(job, state, ct)) throw;
            }
            Task<TicketSearchIndexPage> Read(bool verifyOnly) => HistoryReadAsync(job, step =>
                Browser.ReadTicketSyncPageAsync(job.Settings, cursor, state.Since, verifyOnly, step, job.Preferences.SourceDateOrder), ct);
        }
    }

    // A ticket deleted or restored in GLPI moves every later row, and the total with it. Look for the last page still
    // identical to the titles already read, most often the very last one, instead of listing 180,000 tickets again.
    private async Task<bool> RealignHistoryAsync(TicketSearchIndexJob job, HistorySync state, CancellationToken ct)
    {
        if (state.Cursor is not { PageSize: > 0 } cursor) return false;
        var ids = await job.Store.HistoryPassIdsAsync(state, ct);
        if (ids.Length != cursor.NextStart) return false;
        TicketSearchIndexPage? last = null;
        int low = -1, high = (ids.Length + cursor.PageSize - 1) / cursor.PageSize;
        for (var probe = high - 1; low + 1 < high; probe = (low + high) / 2)
        {
            var known = ids.Skip(probe * cursor.PageSize).Take(cursor.PageSize).ToArray();
            var start = cursor with { Pages = 0, NextStart = probe * cursor.PageSize, LastStart = probe * cursor.PageSize, Expected = null, LastTicketId = "" };
            TicketSearchIndexPage? page = null;
            try { page = await HistoryReadAsync(job, step => Browser.ReadTicketSyncPageAsync(job.Settings, start, null, false, step, job.Preferences.SourceDateOrder), ct); }
            catch (TicketSyncDriftException) { /* The list now ends before this page. */ }
            if (page is not null && page.PageSize != cursor.PageSize) return false;
            if (page is not null && page.Rows.Take(known.Length).Select(row => row.Ticket.Id).SequenceEqual(known)) { low = probe; last = page; }
            else high = probe;
        }
        return last is not null && await job.Store.RewindHistoryAsync(state, last, ct);
    }

    private async Task SeedHistoryFromManualAsync(AppSettings settings, string scope, IReadOnlyList<TicketLibrarySeed> rows,
        DateTimeOffset started, CancellationToken ct)
    {
        var source = TicketSearchIndexSourceKey(); var store = TicketLibrary;
        if (!await store.HistoryEnabledAsync(source, ct) || !HistoryLive()) return;
        var state = await store.OpenHistoryAsync(source, ObjectIdentity.Installation(settings.PortalUrl), scope, ct);
        state.Cursor = null; state.Watermark = null; state.ImportComplete = true;
        state.StartPass(started);
        for (int offset = 0; offset < Math.Max(1, rows.Count); offset += 1000)
        {
            var chunk = rows.Skip(offset).Take(1000).ToArray();
            await store.AppendHistoryAsync(state, new(scope, rows.Count, offset, 1000, chunk), ct);
        }
        await store.FinishHistoryScanAsync(state, ct);
        SetHistoryStatus(source, "details", "Titres récupérés depuis l’historique complet. Préparation des fiches.",
            coverage: await store.RecordHistoryBatchAsync(state, [], [], ct));
    }
}
