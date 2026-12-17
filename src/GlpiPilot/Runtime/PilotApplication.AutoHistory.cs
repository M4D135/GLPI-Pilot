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
        return new { available = true, enabled, running = HistoryRunning(source),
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
        DateTimeOffset? wake = null) => SetHistoryStatus(job.Checkpoint.SourceKey, phase, message, wake, coverage);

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
            var scope = await HistoryReadAsync(job, step => Browser.ReadTicketSearchIndexScopeAsync(job.Settings, step, history: true));
            state = await store.OpenHistoryAsync(source, job.Checkpoint.Installation, scope, ct);
            var stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
            HistoryProgress(job, "waiting", "Reprise du dernier point enregistré.", stats);
            try
            {
                if (!await RestoreHistoryPackAsync(job, state, ct)) return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                ct.ThrowIfCancellationRequested();
                state = await store.OpenHistoryAsync(source, job.Checkpoint.Installation, scope, ct);
                state.Watermark = null; state.LastFull = null; state.NextAt = null;
                await store.RememberHistoryPackageAsync(state, "", false, ct);
                Log("Historique de l’Assistant · cache fourni illisible ou incomplet. Vérification de la liste auprès de GLPI.");
            }
            if (force) state.NextAt = null;
            static bool CanEmbed() => RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory)
                is { Installed: true, EngineInstalled: true };
            var embedding = !RelaisSleeping && CanEmbed();
            bool vectorWarning = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (state.Due)
                {
                    await ScanHistoryAsync(job, state, ct);
                    stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
                    if (state.Due) continue;
                    // A previous pass may have exhausted the vector queue.
                    // Re-enable BGE for titles inserted or updated by this one.
                    embedding = !RelaisSleeping && CanEmbed();
                    vectorWarning = false;
                }
                var batch = await store.HistoryBatchAsync(state.Run, ct);
                if (batch.Count > 0)
                {
                    HistoryProgress(job, "details", $"Lecture des historiques et solutions par lots de {batch.Count} fiches.", stats);
                    var confirmed = await HistoryReadAsync(job, step =>
                        SyncHistoryDetailsAsync(store, job.Settings, batch, state, step));
                    stats = await store.RecordHistoryBatchAsync(state, batch, confirmed, ct);
                }
                if (embedding && !RelaisSleeping)
                {
                    if (batch.Count == 0 && job.Phase != "embedding")
                    {
                        job.Phase = "embedding";
                        HistoryProgress(job, "embedding", "Préparation des titres avec BGE. La recherche par mots est disponible.", stats);
                    }
                    try
                    {
                        if (await EmbedHistoryBatchAsync(job, state, ct)) continue;
                        embedding = false;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not TicketSyncScopeException)
                    {
                        // Text search and GLPI collection must survive an unavailable optional vector model.
                        embedding = false; vectorWarning = true;
                    }
                }
                if (batch.Count != 0 || state.Due) continue;
                var wake = stats.RetryAt is { } retry && retry < state.NextAt ? retry : state.NextAt;
                var note = state.NoDateFilter ? " Le filtre de modification est indisponible. Contrôle quotidien de la liste." : "";
                if (vectorWarning) note += " Recherche par mots disponible. BGE sera repris au prochain passage.";
                HistoryProgress(job, stats.Pending > 0 ? "retry" : "current", (stats.Pending > 0
                    ? "Certaines fiches restent à vérifier. Prochaine tentative automatique."
                    : "Fiches de la liste vérifiée enregistrées. Suivi des changements en arrière-plan.") + note, stats, wake);
                return;
            }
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
            if (ex is TicketSyncScopeException) _history = null;
            var reason = ex switch
            {
                TicketSyncScopeException => "Compte ou entités modifiés. Le périmètre sera vérifié de nouveau.",
                TicketSyncFilterException => "Filtre de modification indisponible. La liste sera comparée aux versions locales.",
                TicketSyncDriftException => "La pagination a changé. Nouvelle vérification de la liste sans effacer les fiches.",
                LibraryCollectorLeaseException => "Un autre poste utilise la collecte partagée.",
                IOException or Microsoft.Data.Sqlite.SqliteException => "Vérifiez le cache local, l’espace disque et le pack.",
                _ => "Vérifiez la session GLPI, la connexion et les droits de lecture."
            };
            HistoryProgress(job, "attention", reason + " Reprise automatique.", wake: DateTimeOffset.UtcNow.AddMinutes(5));
        }
        finally
        {
            job.Cancellation.Dispose();
            if (!_disposed) Publish("library.history.progress", new { });
        }
    }

    // Bound a shared collector lease to one GLPI page or detail batch. Never hold it
    // while waiting for chat, reading the private distribution or embedding locally.
    private Task<T> HistoryReadAsync<T>(TicketSearchIndexJob job, Func<CancellationToken, Task<T>> read) =>
        TicketSearchIndexStepAsync(job, async step =>
        {
            await using var lease = await LibraryCollectorLease.AcquireAsync(job.Preferences, job.Checkpoint.Installation,
                job.Preferences.PostgresEnabled ? LibraryConnectionPassword(job.Preferences) : "", step);
            using var pacing = LibraryCollectionPacer.Enter(new LibraryCollectionOptions { DelayMilliseconds = 1000 },
                (requests, _) => job.Requests = requests, lease.VerifyAsync);
            return await read(step);
        });

    private async Task ScanHistoryAsync(TicketSearchIndexJob job, HistorySync state, CancellationToken ct)
    {
        state.StartPass(DateTimeOffset.UtcNow);
        while (state.Cursor is { } cursor)
        {
            var delta = state.Since.HasValue;
            var verify = cursor.Pages != 0 && cursor.Expected == cursor.NextStart;
            var stats = await job.Store.RecordHistoryBatchAsync(state, [], [], ct);
            var action = delta ? "Modifications GLPI" : "Tous les statuts GLPI";
            HistoryProgress(job, delta ? "delta" : "index", verify ? action + " · vérification des limites de la liste."
                : $"{action} · page {cursor.Pages + 1:N0} · {cursor.NextStart:N0} lignes lues.", stats);
            if (verify)
            {
                // The native verifier checked the committed prefix of both boundaries.
                // New IDs can keep arriving indefinitely. Freeze this verified prefix
                // and pick up additions immediately in an overlapping modification pass.
                var observed = delta ? cursor.NextStart : (await Read(true)).Total;
                if (observed < cursor.NextStart) throw new TicketSyncDriftException("La liste a diminué.");
                await job.Store.FinishHistoryScanAsync(state, ct, observed > cursor.NextStart);
                if (!delta) RememberTicketTotal(cursor with { Expected = observed, TotalObservedAt = DateTimeOffset.UtcNow });
                break;
            }
            var page = await Read(false);
            foreach (var seed in page.Rows) NormalizeLibraryDate(seed, job.Preferences);
            await job.Store.AppendHistoryAsync(state, page, ct);
            Task<TicketSearchIndexPage> Read(bool verifyOnly) => HistoryReadAsync(job, step =>
                Browser.ReadTicketSyncPageAsync(job.Settings, cursor, state.Since, verifyOnly, step, job.Preferences.SourceDateOrder));
        }
    }

    private async Task<bool> EmbedHistoryBatchAsync(TicketSearchIndexJob job, HistorySync state, CancellationToken ct)
    {
        var batch = await job.Store.MissingSearchIndexVectorsAsync(state.Run, 8, ct);
        if (batch.Count == 0) return false;
        var texts = batch.Select(row => row.EmbeddingText).ToArray();
        var vectors = await TicketSearchIndexStepAsync(job, step =>
            RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, step, background: true));
        if (vectors == null || vectors.Length != batch.Count) throw new InvalidDataException("BGE indisponible.");
        return await job.Store.SaveIndexVectorsAsync(state.Run,
            batch.Select((row, i) => (row.Key, row.TextHash, vectors[i])).ToArray(), ct);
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
