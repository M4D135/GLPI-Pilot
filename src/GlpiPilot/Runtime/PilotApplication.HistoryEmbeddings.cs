using GlpiPilot.Core;
using System.IO;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // One immutable receipt for the UI, never a prompt or ticket text.
    private sealed record HistoryBgeStatus(string Source, string Run, string State, int? Embedded,
        HistoryPassageProgress? Counts, DateTimeOffset? RetryAt = null, string? Reason = null);
    private volatile HistoryBgeStatus? _historyBge;

    private async Task RunHistoryWorkAsync(TicketSearchIndexJob job, HistorySync state, CancellationToken ct)
    {
        var store = job.Store;
        var stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
        // Only this loop starts a BGE task. Wake it after a committed page or
        // detail batch. If a change arrives during the final empty query, the
        // next iteration probes both queues again before going idle.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var work = Task.CompletedTask;
        var changed = 1;
        // One page that GLPI cannot return must not hold back the tickets already listed.
        (DateTimeOffset Until, string Reason)? held = null;
        var moved = 0;
        bool TakeChange() => Interlocked.Exchange(ref changed, 0) != 0;
        void StartIfNeeded()
        {
            if (!work.IsCompletedSuccessfully) return;
            if (_historyBge is { State: "retry", RetryAt: { } retry })
            {
                if (retry > DateTimeOffset.UtcNow) return;
                Interlocked.Exchange(ref changed, 1);
            }
            if (!TakeChange()) return;
            // Keep mutable GLPI cursors exclusively on the browser side.
            work = RunHistoryBgeAsync(job, state with { }, TakeChange, lifetime.Token);
        }
        void Changed()
        {
            Interlocked.Exchange(ref changed, 1);
            StartIfNeeded();
        }

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                StartIfNeeded();
                if (state.Due && !(held?.Until > DateTimeOffset.UtcNow))
                {
                    held = null;
                    try
                    {
                        await ScanHistoryAsync(job, state, Changed, ct);
                        moved = 0;
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested && HistoryListFailure(error))
                    {
                        state = await KeepHistoryListAsync(job, state, error, ct);
                        // GLPI answers, only its list has moved: it is read again at once. One that keeps moving waits like a page that fails.
                        if (error is not TicketSyncDriftException || ++moved > 2)
                        {
                            held = (DateTimeOffset.UtcNow.AddMinutes(5), HistoryFailure(error));
                            moved = 0;
                        }
                    }
                    stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
                    Changed();
                    if (state.Due && held is null) continue;
                }
                var batch = await store.HistoryBatchAsync(state.Run, ct);
                if (batch.Count > 0)
                {
                    HistoryProgress(job, "details", $"Lecture des historiques et solutions par lots de {batch.Count} fiches."
                        + (held is { } list ? $" {list.Reason} La liste reprend vers {list.Until.ToLocalTime():HH:mm}." : ""), stats);
                    var confirmed = await HistoryReadAsync(job, step =>
                        SyncHistoryDetailsAsync(store, job.Settings, batch, state, step), ct);
                    stats = await store.RecordHistoryBatchAsync(state, batch, confirmed, ct);
                    Changed();
                    continue;
                }

                if (stats.RetryAt <= DateTimeOffset.UtcNow)
                    stats = await store.RecordHistoryBatchAsync(state, [], [], ct);
                var wake = held is { } paused && state.Due ? paused.Until : state.NextAt;
                if (stats.RetryAt is { } retry && (wake is null || retry < wake)) wake = retry;
                if (wake <= DateTimeOffset.UtcNow) continue;
                if (!work.IsCompleted)
                {
                    HistoryProgress(job, "embedding", "BGE prépare les titres, les historiques et les solutions. La recherche par mots reste disponible.", stats);
                    // The next GLPI sweep takes priority, even with hours of BGE
                    // work left. Waiting here does not cancel the model.
                    var wait = wake - DateTimeOffset.UtcNow;
                    if (wait <= TimeSpan.Zero) continue;
                    try { await work.WaitAsync(wait ?? TimeSpan.FromMinutes(30), ct); }
                    catch (TimeoutException) { }
                    continue;
                }
                await work;
                if (Volatile.Read(ref changed) != 0 && _historyBge?.State != "retry") continue;
                var note = state.NoDateFilter ? " Le filtre de modification est indisponible. Contrôle quotidien de la liste." : "";
                if (_historyBge?.RetryAt is { } bgeRetry)
                {
                    if (wake is null || bgeRetry < wake) wake = bgeRetry;
                    note += " Recherche par mots disponible. Nouvelle tentative BGE automatique.";
                }
                if (held is { } failed && state.Due)
                {
                    HistoryProgress(job, "attention", failed.Reason + " Reprise automatique." + note, stats, wake);
                    return;
                }
                HistoryProgress(job, stats.Pending > 0 ? "retry" : "current", (stats.Pending > 0
                    ? "Certaines fiches restent à vérifier. Prochaine tentative automatique."
                    : "Fiches de la liste vérifiée enregistrées. Suivi des changements en arrière-plan.") + note, stats, wake);
                return;
            }
        }
        finally
        {
            lifetime.Cancel();
            try { await work; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            if (_historyBge is { State: "running" } previous)
                _historyBge = previous with { State = "waiting" };
        }
    }

    // The account, the shared lease and the local cache concern every read: those failures still end the pass.
    private static bool HistoryListFailure(Exception error) => error is not (TicketSyncScopeException or LibraryCollectorLeaseException
        or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or OutOfMemoryException);

    // Forms are read on only if GLPI still answers for the same account and entities. Otherwise the first failure is the one to report.
    private async Task<HistorySync> KeepHistoryListAsync(TicketSearchIndexJob job, HistorySync state, Exception error, CancellationToken ct)
    {
        if (error is TicketSyncDriftException or TicketSyncFilterException
            && !await job.Store.ResetHistoryPassAsync(state, error is TicketSyncFilterException, ct)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        string scope;
        try { scope = await HistoryScopeAsync(job, ct); }
        catch (Exception later) when (!ct.IsCancellationRequested && HistoryListFailure(later))
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error); throw; }
        if (scope != state.Scope) throw new TicketSyncScopeException("Le périmètre a changé pendant la lecture de la liste.");
        return await job.Store.OpenHistoryAsync(state.Source, state.Installation, state.Scope, ct);
    }

    private async Task RunHistoryBgeAsync(TicketSearchIndexJob job, HistorySync state, Func<bool> takeChange,
        CancellationToken ct)
    {
        await PrepareHistoryBgeAsync(job, state, takeChange, ct);
        if (_historyBge?.State != "retry") return;
        // Give the resident model one local retry before asking the scheduler
        // to wake up again. No additional GLPI page or shared lease is needed.
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        await PrepareHistoryBgeAsync(job, state, takeChange, ct);
    }

    private async Task PrepareHistoryBgeAsync(TicketSearchIndexJob job, HistorySync state,
        Func<bool> takeChange, CancellationToken ct)
    {
        // One background inference at a time. Alternate the queues so neither
        // 180,000 titles nor one unusually long timeline can starve the other.
        var store = job.Store;
        var previous = _historyBge;
        var receipt = previous?.Run == state.Run ? previous : new HistoryBgeStatus(state.Source, state.Run, "waiting", null, null);
        var refresh = DateTimeOffset.MinValue;
        void Report(string phase, DateTimeOffset? retry = null, string? reason = null)
        {
            receipt = receipt with { State = phase, RetryAt = retry, Reason = reason };
            if (_historyBge == receipt) return;
            _historyBge = receipt;
            if (!_disposed) Publish("library.history.progress", new { });
        }
        string ContentState() => receipt.Counts is { Tickets: > 0, Queued: 0, Skipped: 0, Reviewing: false } progress && progress.Tickets == progress.ReadyTickets
            && progress.Passages == progress.ReadyPassages && progress.Solutions == progress.ReadySolutions ? "ready" : "waiting";
        async Task ReadProgress()
        {
            var counts = await store.HistoryPassageProgressAsync(state, ct);
            var titles = await store.ReadTicketTotalIndexAsync(HistorySync.IndexKey(state.Source, state.Scope), ct);
            ct.ThrowIfCancellationRequested();
            receipt = receipt with { Counts = counts, Embedded = titles.RunId == state.Run && titles.Scope == state.Scope ? titles.Embedded : null };
            refresh = DateTimeOffset.UtcNow.AddSeconds(4);
        }
        try
        {
            await WaitForHistorySlotAsync(job, ct);
            await ReadProgress();
            if (RelaisSleeping || RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory)
                is not { Installed: true, EngineInstalled: true })
            {
                Report("disabled", reason: "Vérifiez le modèle BGE et son moteur dans Réglages › Assistant.");
                return;
            }
            bool titles = true, content = true;
            bool retryingContent = false;
            while (titles || content)
            {
                await WaitForHistorySlotAsync(job, ct);
                if (RelaisSleeping) { Report("disabled"); return; }
                if (content)
                {
                    var batch = await store.NextHistoryPassagesAsync(state, 6, ct);
                    content = batch.More || batch.Items.Count != 0;
                    if (content) Report("running");
                    if (batch.Items.Count != 0)
                    {
                        var vectors = await HistoryVectorsAsync(batch.Items.Select(item => item.Text).ToArray(), ct);
                        // Reselect once when a concurrent GLPI update invalidates a
                        // full batch. Keep processing titles between the two attempts.
                        var saved = await store.SaveHistoryPassagesAsync(state, batch.Items, vectors, ct);
                        if (!saved && retryingContent)
                            throw new InvalidDataException("Le contenu a changé avant l’enregistrement des passages.");
                        retryingContent = !saved;
                    }
                    else retryingContent = false;
                }
                if (titles)
                {
                    var batch = await store.MissingSearchIndexVectorsAsync(state.Run, 8, ct);
                    titles = batch.Count != 0;
                    if (titles)
                    {
                        Report("running");
                        var vectors = await HistoryVectorsAsync(batch.Select(item => item.EmbeddingText).ToArray(), ct);
                        if (!await store.SaveIndexVectorsAsync(state.Run,
                            batch.Select((row, i) => (row.Key, row.TextHash, vectors[i])).ToArray(), ct))
                            throw new InvalidDataException("Un titre a changé pendant sa préparation.");
                    }
                }
                // Reactivate the other queue even if one of them will take
                // hours to finish. A newly verified solution need not wait for
                // the last historical title to receive its vector.
                if (takeChange()) titles = content = true;
                if (!content && !titles) break;
                if (DateTimeOffset.UtcNow >= refresh)
                {
                    await ReadProgress();
                    Report("running");
                }
                // Yield CPU and the resident engine between small batches.
                await Task.Delay(150, ct);
            }
            await ReadProgress();
            Report(ContentState());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not (OutOfMemoryException or TicketSyncScopeException))
        {
            ct.ThrowIfCancellationRequested();
            // The browser continues to collect and publish searchable text.
            // A transient model failure never invalidates a GLPI checkpoint.
            var reason = ex switch
            {
                Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 } => "Le cache local est occupé.",
                Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } => "Le disque du cache local est plein. Libérez de l’espace.",
                Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException => "Vérifiez l’accès au cache et l’espace disque disponible.",
                InvalidDataException => "Le lot de vecteurs n’a pas pu être validé. Les lots précédents restent disponibles.",
                _ => "Le calcul BGE a été interrompu. Les lots précédents restent disponibles."
            };
            Report("retry", DateTimeOffset.UtcNow.AddMinutes(2), reason + " Reprise automatique prévue.");
        }
    }

    private async Task<byte[][]> HistoryVectorsAsync(string[] texts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (RelaisSleeping) throw new InvalidOperationException("Moteurs déchargés.");
        var vectors = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, ct, background: true, historyBatch: true);
        if (vectors is null || vectors.Length != texts.Length
            || vectors.Any(vector => vector is not { Length: 1024 } || vector.All(value => value == 0)))
            throw new InvalidDataException("Le lot BGE reçu est incomplet.");
        return vectors;
    }
}
