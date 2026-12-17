using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private readonly object _ticketSearchIndexGate = new();
    private TicketSearchIndexJob? _ticketSearchIndexJob;
    private CancellationTokenSource? _ticketSearchIndexStep;
    private TaskCompletionSource? _ticketSearchIndexStepFinished;
    private int _ticketSearchIndexPauses;
    private Func<AppSettings, TicketSearchIndexState, bool, CancellationToken, Task<TicketSearchIndexPage>>? TicketSearchIndexTestPage { get; set; }
    private bool TicketSearchIndexWorking { get { lock (_ticketSearchIndexGate) return _ticketSearchIndexJob is { } job && !job.Completion.IsCompleted; } }

    private sealed class TicketSearchIndexJob(CancellationToken lifetime, TicketLibraryStore store, AppSettings settings,
        LibraryPreferences preferences, TicketSearchIndexState state, bool vectorsOnly)
    {
        internal CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal Task Completion = Task.CompletedTask;
        internal TicketLibraryStore Store { get; } = store;
        internal AppSettings Settings { get; } = settings;
        internal LibraryPreferences Preferences { get; } = preferences;
        internal TicketSearchIndexState Checkpoint = state;
        internal bool VectorsOnly { get; } = vectorsOnly;
        internal string WorkState = "working", Phase = vectorsOnly ? "embedding" : "index", Message = "Préparation de l’index de recherche.";
        internal int Requests;
        internal bool History;
    }

    private void RegisterTicketSearchIndexOperations()
    {
        RegisterHistoryOperations();
        Register("library.tickets.total", TicketTotalAsync);
        Register("library.index.get", async (_, ct) =>
        {
            RequireTicketSearchIndex(live: false);
            if (IsCachedSource || IsFileSource) return new { available = false, message = "Sélectionnez une source GLPI pour préparer son index de recherche." };
            var source = TicketSearchIndexSourceKey();
            // Admission serializes get/start. Observe completion before the
            // database reads so a stopped worker always has its final state;
            // a worker finishing during the reads remains conservatively busy.
            var activity = TicketSearchIndexActivity(source);
            var state = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
            var schedule = await TicketLibrary.ReadSearchIndexScheduleAsync(source, ct);
            return new { available = true, state, schedule, activity, applicationMustRemainOpen = true,
                meaningAvailable = RelaisTestVectors is not null || RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory) is { Installed: true, EngineInstalled: true } };
        });
        Register("library.index.start", async (args, ct) =>
        {
            RequireTicketSearchIndex(); EnsureNoTicketSearchIndex();
            var filter = Read<TicketSearchIndexFilter>(args.GetProperty("filter")).Normalize();
            var source = TicketSearchIndexSourceKey();
            var old = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
            if (old.RunId.Length > 0 && !Flag(args, "replace")) throw new InvalidOperationException("Confirmez le nouveau passage avec les filtres choisis. Le point de reprise précédent sera remplacé.");
            var state = await TicketLibrary.BeginSearchIndexAsync(source, ObjectIdentity.Installation(Settings.PortalUrl), filter, ct);
            await ReleaseSearchIndexHoldAsync(source, ct);
            StartTicketSearchIndex(state); return new { started = true, state };
        });
        Register("library.index.resume", async (_, ct) =>
        {
            RequireTicketSearchIndex(); EnsureNoTicketSearchIndex();
            var source = TicketSearchIndexSourceKey(); var state = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
            if (state.RunId.Length == 0) throw new InvalidOperationException("Choisissez les filtres et lancez d’abord un index.");
            if (state.Complete) throw new InvalidOperationException("Le tableau de cet index est déjà complet. Lancez une actualisation ou reprenez seulement BGE.");
            state = await TicketLibrary.SetSearchIndexStateAsync(state.RunId, "running", "Vérification du point de reprise dans GLPI.", ct);
            await ReleaseSearchIndexHoldAsync(source, ct);
            StartTicketSearchIndex(state); return new { started = true, state };
        });
        Register("library.index.pause", async (_, ct) =>
        {
            RequireTicketSearchIndex(live: false); await StopTicketSearchIndexAsync();
            var source = TicketSearchIndexSourceKey(); var state = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
            if (state.RunId.Length > 0 && !state.Complete)
                state = await TicketLibrary.SetSearchIndexStateAsync(state.RunId, "paused", "Index en pause. Les pages terminées sont conservées ; reprise disponible.", ct);
            var schedule = await TicketLibrary.ReadSearchIndexScheduleAsync(source, ct);
            await TicketLibrary.SaveSearchIndexScheduleAsync(source, schedule with { Held = true, NextAt = null }, ct);
            Publish("library.index.progress", new { sourceKey = source }); return new { paused = true, state };
        });
        Register("library.index.embed", async (_, ct) =>
        {
            RequireTicketSearchIndex(); EnsureNoTicketSearchIndex();
            var state = await TicketLibrary.ReadSearchIndexStateAsync(TicketSearchIndexSourceKey(), ct);
            if (state.Indexed == 0) throw new InvalidOperationException("L’index ne contient pas encore de titre à préparer avec BGE.");
            StartTicketSearchIndex(state, vectorsOnly: true); return new { started = true };
        });
        Register("library.index.settings", async (args, ct) =>
        {
            RequireTicketSearchIndex(); EnsureNoTicketSearchIndex();
            var source = TicketSearchIndexSourceKey(); var input = Read<TicketSearchIndexSchedule>(args.GetProperty("schedule")); input.Validate();
            var state = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
            if (input.Automatic && state.RunId.Length == 0) throw new InvalidOperationException("Lancez un premier index avec ses filtres avant de programmer les suivants.");
            var schedule = input with { Held = false, NextAt = input.Automatic ? DateTimeOffset.UtcNow.AddMinutes(input.IntervalMinutes) : null };
            await TicketLibrary.SaveSearchIndexScheduleAsync(source, schedule, ct); return new { schedule };
        });
        Register("library.index.search", async (args, ct) =>
        {
            RequireTicketSearchIndex();
            return await SearchCurrentTicketIndexAsync(Text(args, "text", 2000), Number(args, "limit", 30, 1, 100),
                Number(args, "offset", 0, 0, TicketLibraryStore.CaptureTicketLimit), ct);
        });
        Register("library.index.open", async (args, ct) =>
        {
            RequireTicketSearchIndex();
            var found = await SearchCurrentTicketIndexAsync(TicketReferenceResolver.NormalizeId(Text(args, "id", 20)), 1, 0, ct);
            if (found.Items.Count != 1) throw new InvalidOperationException("Ce ticket ne figure plus dans l’index de ce périmètre.");
            await Host.OpenExternalAsync(found.Items[0].Seed.Ticket.Url); return new { opened = true };
        });
    }

    private async Task<TicketSearchIndexResults> SearchCurrentTicketIndexAsync(string text, int limit, int offset, CancellationToken ct)
    {
        using var paused = await PauseTicketSearchIndexAsync(ct);
        var source = TicketSearchIndexSourceKey();
        var store = TicketLibrary;
        var current = await store.ReadSearchIndexStateAsync(source, ct);
        if (current.RunId.Length == 0) return new(current, 0, []);
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(Settings.Copy(), ct);
        var index = await store.ReadSearchableIndexAsync(source, scope, ct);
        RequireTicketSearchIndex();
        if (index.RunId.Length == 0 && current.Scope.Length == 0) return new(current, 0, []);
        if (index.Scope != scope || index.Installation != ObjectIdentity.Installation(Settings.PortalUrl))
            throw new InvalidOperationException("L’index des titres ne correspond pas au compte, au profil ou aux entités GLPI de cette session.");
        var result = await store.SearchTicketIndexAsync(index.RunId, scope, text, limit, offset, ct);
        RequireTicketSearchIndex();
        if (source != TicketSearchIndexSourceKey() || !ReferenceEquals(store, TicketLibrary))
            throw new InvalidOperationException("La source GLPI ou le dossier de l’index a changé. Relancez la recherche.");
        return result;
    }

    private string TicketSearchIndexSourceKey() => LibraryCaptureContext(Settings, LibrarySettings).Fingerprint;
    private void RequireTicketSearchIndex(bool live = true)
    {
        if (ConversationOnly) throw new InvalidOperationException("L’index des titres du poste nécessite le profil Technicien ou Administrateur.");
        if (SessionLocked || IsTestMode) throw new InvalidOperationException("Déverrouillez le poste et fermez la démonstration pour gérer l’index GLPI.");
        if (live && (IsCachedSource || IsFileSource)) throw new InvalidOperationException("L’index nécessite une source GLPI et sa session active.");
    }
    private void EnsureNoTicketSearchIndex()
    {
        if (TicketSearchIndexWorking) throw new InvalidOperationException("L’index est déjà en cours. Mettez-le en pause avant de changer ses filtres ou son rythme.");
        lock (_collectionGate) if (_collectionCancellation is not null) throw new InvalidOperationException("Une collecte de fiches est en cours. Terminez-la ou mettez-la en pause avant de démarrer l’index de titres.");
    }
    private async Task ReleaseSearchIndexHoldAsync(string source, CancellationToken ct)
    {
        var schedule = await TicketLibrary.ReadSearchIndexScheduleAsync(source, ct);
        await TicketLibrary.SaveSearchIndexScheduleAsync(source, schedule with { Held = false, NextAt = null }, ct);
    }
    private object TicketSearchIndexActivity(string source)
    {
        lock (_ticketSearchIndexGate)
        {
            var job = _ticketSearchIndexJob;
            return job is null || job.History || job.Checkpoint.SourceKey != source ? new { running = false, state = "idle", phase = "", message = "", requests = 0 }
                : new { running = !job.Completion.IsCompleted, state = job.WorkState, phase = job.Phase, message = job.Message, requests = job.Requests };
        }
    }
    private void SearchIndexProgress(TicketSearchIndexJob job, string state, string phase, string message)
    {
        lock (_ticketSearchIndexGate) (job.WorkState, job.Phase, job.Message) = (state, phase, message);
        if (job.History) { HistoryProgress(job, phase, message); return; }
        Publish("library.index.progress", new { sourceKey = job.Checkpoint.SourceKey, state, phase, message });
    }
    private void StartTicketSearchIndex(TicketSearchIndexState state, bool vectorsOnly = false)
    {
        lock (_ticketSearchIndexGate)
        {
            EnsureNoTicketSearchIndex();
            var job = new TicketSearchIndexJob(_lifetime.Token, TicketLibrary, Settings.Copy(), LibrarySettings.Copy(), state, vectorsOnly);
            _ticketSearchIndexJob = job;
            job.Completion = Task.Run(() => RunTicketSearchIndexAsync(job));
        }
        Publish("library.index.progress", new { sourceKey = state.SourceKey });
    }

    private async Task RunTicketSearchIndexAsync(TicketSearchIndexJob job)
    {
        var ct = job.Cancellation.Token;
        try
        {
            var schedule = await job.Store.ReadSearchIndexScheduleAsync(job.Checkpoint.SourceKey, ct);
            if (!job.VectorsOnly)
            {
                await using var lease = await LibraryCollectorLease.AcquireAsync(job.Preferences, job.Checkpoint.Installation,
                    job.Preferences.PostgresEnabled ? LibraryConnectionPassword(job.Preferences) : "", ct);
                using var pacing = LibraryCollectionPacer.Enter(new LibraryCollectionOptions { DelayMilliseconds = schedule.DelayMilliseconds },
                    (requests, _) => { lock (_ticketSearchIndexGate) job.Requests = requests; }, lease.VerifyAsync);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var state = job.Checkpoint;
                    if (state.Pages > 0 && state.NextStart == state.Expected)
                    {
                        SearchIndexProgress(job, "working", "verify", "Vérification des limites de la liste avant de confirmer l’index complet.");
                        var total = await TicketSearchIndexStepAsync(job, async step => TicketSearchIndexTestPage is { } scripted
                            ? (await scripted(job.Settings, state, true, step)).Total
                            : await Browser.VerifyTicketSearchIndexAsync(job.Settings, state, step, job.Preferences.SourceDateOrder));
                        if (total == state.Indexed)
                        {
                            job.Checkpoint = await job.Store.SetSearchIndexStateAsync(state.RunId, "completed",
                                $"Index complet du filtre vérifié : {state.Indexed:N0} titres et lignes. Les détails sont lus à la demande ; les droits GLPI sont revérifiés dans la conversation.", ct);
                            RememberTicketTotal(job.Checkpoint);
                            break;
                        }
                    }
                    SearchIndexProgress(job, "working", "index", $"Lecture du tableau à partir de la ligne {state.NextStart + 1:N0}. Les pages terminées sont conservées.");
                    var page = await TicketSearchIndexStepAsync(job, step => TicketSearchIndexTestPage is { } scripted
                        ? scripted(job.Settings, state, false, step)
                        : Browser.ReadTicketSearchIndexPageAsync(job.Settings, state, step, job.Preferences.SourceDateOrder));
                    job.Checkpoint = await job.Store.AppendSearchIndexPageAsync(state.RunId, page, ct);
                    if (state.Expected != page.Total) RememberTicketTotal(job.Checkpoint);
                    SearchIndexProgress(job, "working", "index", job.Checkpoint.Message);
                }
                var latest = await job.Store.ReadSearchIndexScheduleAsync(job.Checkpoint.SourceKey, ct);
                await job.Store.SaveSearchIndexScheduleAsync(job.Checkpoint.SourceKey, latest with
                { NextAt = latest.Automatic && !latest.Held ? DateTimeOffset.UtcNow.AddMinutes(latest.IntervalMinutes) : null }, ct);
            }
            await PrepareTicketSearchIndexVectorsAsync(job);
            SearchIndexProgress(job, "completed", "", job.Checkpoint.Complete ? job.Checkpoint.Message : "BGE a terminé les titres disponibles. La liste GLPI reste partielle jusqu’à sa reprise.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await FinishTicketSearchIndexAsync(job, "paused", "Index en pause. Les lots terminés sont conservés ; la reprise vérifiera le périmètre et la pagination GLPI.");
        }
        catch (Exception error)
        {
            var message = error is InvalidOperationException or InvalidDataException or TimeoutException
                ? AppPaths.SafeError(error) : "La lecture ou l’enregistrement de l’index a échoué. Les pages terminées sont conservées ; vérifiez la session GLPI et le stockage avant de reprendre.";
            await FinishTicketSearchIndexAsync(job, "attention", message);
        }
        finally { job.Cancellation.Dispose(); }
    }

    private async Task PrepareTicketSearchIndexVectorsAsync(TicketSearchIndexJob job)
    {
        if (RelaisTestVectors is null && RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory) is not { Installed: true, EngineInstalled: true })
        { SearchIndexProgress(job, "completed", "embedding", "L’index de mots est disponible. Installez BGE puis choisissez « Préparer BGE » pour ajouter la recherche par le sens."); return; }
        var ct = job.Cancellation.Token;
        while (true)
        {
            var batch = await job.Store.MissingSearchIndexVectorsAsync(job.Checkpoint.RunId, 8, ct);
            if (batch.Count == 0) break;
            SearchIndexProgress(job, "working", "embedding", $"BGE prépare les titres : {job.Checkpoint.Embedded:N0} / {job.Checkpoint.Indexed:N0}. La recherche par les mots est déjà disponible.");
            var vectors = await TicketSearchIndexStepAsync(job, step => RelaisTestVectors is { } scripted
                ? scripted(batch.Select(row => row.EmbeddingText).ToArray(), step)
                : RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, batch.Select(row => row.EmbeddingText).ToArray(), step, background: true, historyBatch: true));
            if (vectors is null || vectors.Length != batch.Count || vectors.Any(vector => vector.Length != 1024 || vector.All(value => value == 0)))
                throw new InvalidDataException("BGE n’a pas rendu des vecteurs de titres exploitables. Les titres et la recherche par les mots restent disponibles ; reprenez BGE après réparation du modèle.");
            if (!await job.Store.SaveIndexVectorsAsync(job.Checkpoint.RunId,
                batch.Select((row, i) => (row.Key, row.TextHash, vectors[i])).ToArray(), ct))
                throw new InvalidDataException("Un titre a changé pendant le calcul. Reprenez la préparation des titres restants.");
            job.Checkpoint = await job.Store.GetSearchIndexRunAsync(job.Checkpoint.RunId, ct);
        }
    }

    private async Task FinishTicketSearchIndexAsync(TicketSearchIndexJob job, string status, string message)
    {
        try
        {
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (!job.Checkpoint.Complete) job.Checkpoint = await job.Store.SetSearchIndexStateAsync(job.Checkpoint.RunId, status, message, finish.Token);
            var schedule = await job.Store.ReadSearchIndexScheduleAsync(job.Checkpoint.SourceKey, finish.Token);
            await job.Store.SaveSearchIndexScheduleAsync(job.Checkpoint.SourceKey, schedule with { Held = true, NextAt = null }, finish.Token);
        }
        catch (Exception) { }
        SearchIndexProgress(job, status, job.Phase, message);
    }

    private async Task<T> TicketSearchIndexStepAsync<T>(TicketSearchIndexJob job, Func<CancellationToken, Task<T>> work)
    {
        var ct = job.Cancellation.Token;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (job.History && !HistoryLive() || IsCachedSource || IsFileSource || TicketSearchIndexSourceKey() != job.Checkpoint.SourceKey || LibrarySettings.DatabasePath != job.Store.DatabasePath)
                throw new InvalidOperationException("La source GLPI ou le dossier de l’index a changé. La reprise reste rattachée à sa source d’origine.");
            CancellationTokenSource? step = null; TaskCompletionSource? finished = null;
            lock (_ticketSearchIndexGate)
                if (_ticketSearchIndexPauses == 0 && !SessionLocked && !ConversationOnly && !IsTestMode && !IsBusy)
                {
                    _ticketSearchIndexStep = step = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _ticketSearchIndexStepFinished = finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            if (step is null)
            {
                if (job.WorkState != "paused") SearchIndexProgress(job, "paused", job.Phase, "Préparation de l’index en pause pendant la conversation ou l’activité du poste ; reprise automatique ensuite.");
                await Task.Delay(200, ct); continue;
            }
            if (job.WorkState == "paused") SearchIndexProgress(job, "working", job.Phase, "Reprise de la préparation de l’index.");
            try { return await work(step.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && step.IsCancellationRequested) { }
            finally
            {
                lock (_ticketSearchIndexGate)
                {
                    if (ReferenceEquals(_ticketSearchIndexStep, step)) { _ticketSearchIndexStep = null; _ticketSearchIndexStepFinished = null; }
                }
                step.Dispose(); finished!.TrySetResult();
            }
        }
    }

    private async Task<IDisposable> PauseTicketSearchIndexAsync(CancellationToken ct)
    {
        CancellationTokenSource? step; Task completion;
        lock (_ticketSearchIndexGate) { _ticketSearchIndexPauses++; step = _ticketSearchIndexStep; completion = _ticketSearchIndexStepFinished?.Task ?? Task.CompletedTask; }
        CancelDocumentStep(step);
        var pause = new RelaisDocumentPause(() => { lock (_ticketSearchIndexGate) _ticketSearchIndexPauses = Math.Max(0, _ticketSearchIndexPauses - 1); });
        try { await completion.WaitAsync(ct); return pause; } catch { pause.Dispose(); throw; }
    }
    private void ReconsiderTicketSearchIndexWork()
    {
        CancellationTokenSource? step; lock (_ticketSearchIndexGate) step = _ticketSearchIndexStep;
        if (SessionLocked || ConversationOnly || IsTestMode || IsCachedSource || IsFileSource) CancelDocumentStep(step);
    }
    private async Task StopTicketSearchIndexAsync()
    {
        TicketSearchIndexJob? job; lock (_ticketSearchIndexGate) job = _ticketSearchIndexJob;
        if (job is null || job.Completion.IsCompleted) return;
        CancelDocumentStep(job.Cancellation); await job.Completion.ConfigureAwait(false);
    }
    private async Task AutomaticTicketSearchIndexAsync(CancellationToken ct)
    {
        if (_disposed || TicketSearchIndexWorking || ConversationOnly || SessionLocked || IsTestMode || IsCachedSource || IsFileSource || EditorOpen) return;
        lock (_collectionGate) if (_collectionCancellation is not null) return;
        var source = TicketSearchIndexSourceKey(); var schedule = await TicketLibrary.ReadSearchIndexScheduleAsync(source, ct);
        if (!schedule.Automatic || schedule.Held || schedule.NextAt is null || schedule.NextAt > DateTimeOffset.UtcNow) return;
        var old = await TicketLibrary.ReadSearchIndexStateAsync(source, ct);
        if (!old.Complete || old.Scope.Length == 0) return;
        var state = await TicketLibrary.BeginSearchIndexAsync(source, old.Installation, old.Filter, ct, expectedScope: old.Scope);
        await ReleaseSearchIndexHoldAsync(source, ct); StartTicketSearchIndex(state);
    }
}
