using System.IO;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;
using Npgsql;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private readonly object _collectionGate = new();
    private CancellationTokenSource? _collectionCancellation;
    private string _collectionIntent = "";
    private CollectionActivity _collectionActivity = new();
    // A collection paused by the sleep of the computer, to resume once when it wakes. In memory only: a restarted application resumes
    // nothing by itself.
    private sealed record SleepPause(string Context, string Session, bool Automatic)
    {
        public string RunId { get; init; } = "";
        public bool Woken { get; init; }
    }
    private SleepPause? _sleepPause;
    private bool _collectionAutomatic;
    private const string SleepPaused = "Mise en veille du poste : collecte en pause ; elle reprendra d’elle-même au réveil, sur le même journal.";
    private sealed record CollectionActivity
    {
        public string SessionId { get; init; } = "";
        public string RunId { get; init; } = "";
        public string State { get; init; } = "idle";
        public string Phase { get; init; } = "";
        public string PhaseCode { get; init; } = "";
        public string Message { get; init; } = "";
        public string ErrorCode { get; init; } = "";
        public int Requests { get; init; }
        public int Processed { get; init; }
        public int Total { get; init; }
        public int Reused { get; init; }
        public LibraryCollectionCoverage? Coverage { get; init; }
        public LibraryCollectionPreflight? Preflight { get; init; }
        public TicketLibraryCaptureReadiness? Readiness { get; init; }
        public DateTimeOffset? CoverageVerifiedAt { get; init; }
        public double WaitSeconds { get; init; }
        public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    }

    private void RegisterLibraryCollectionOperations()
    {
        Register("library.collection.status", (_, _) => Task.FromResult<object?>(ReadCollectionActivity()));
        Register("library.collection.reception", async (args, ct) =>
        {
            CheckRevision(args);
            if (IsTestMode || IsHistorical || IsFileSource || IsCachedSource || Result is null)
                return new { revision = Revision, unavailable = true };
            var context = LibraryCaptureContext(Settings, LibrarySettings);
            var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
            if (state.RunId.Length == 0) return new { revision = Revision, unavailable = true };
            var report = await TicketLibrary.GetCaptureAsync(state.RunId, ct).ConfigureAwait(false);
            var readiness = await TicketLibrary.CaptureKnowledgeReadinessAsync(state.RunId, ct, countSolutions: true).ConfigureAwait(false);
            CheckRevision(args);
            return new { revision = Revision, report.Read, report.StartedAt, readiness.IndexedSolutions, readiness.WithIndexedSolution };
        });
        Register("library.collection.events", ReadCollectionEventsAsync);
        Register("library.collection.control", (a, _) => Task.FromResult<object?>(ControlLibraryCollection(a)));
        Register("library.collection.get", async (args, ct) =>
        {
            if (IsCachedSource) return await ReadOfflineCollectionAsync(ct).ConfigureAwait(false);
            var context = LibraryCaptureContext(Settings, LibrarySettings);
            var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
            var report = state.RunId.Length == 0 ? null : await TicketLibrary.GetCaptureAsync(state.RunId, ct).ConfigureAwait(false);
            var availability = state.RunId.Length == 0 ? null : await TicketLibrary.CaptureAvailabilityAsync(state.RunId, ct).ConfigureAwait(false);
            var readiness = state.RunId.Length == 0 ? null : await TicketLibrary.CaptureKnowledgeReadinessAsync(state.RunId, ct, countSolutions: true).ConfigureAwait(false);
            var selection = await CollectionScopeModelAsync(state, context, args, ct).ConfigureAwait(false);
            var restorationPending = AutomaticRestorationPending();
            return new { state, report, availability, readiness, preflight = selection.Preflight, installation = context.Installation, activity = ReadCollectionActivity(), applicationMustRemainOpen = true,
                windowSize = Math.Clamp(state.Options.LargeInventory ? TicketLibraryStore.CollectionWindowSize : Settings.MaxRows, 1, TicketLibraryStore.CollectionWindowSize),
                maxRows = Settings.MaxRows,
                selection.Scope, selection.Catalog, selection.Coverage, selection.Inventory, selection.Available, selection.Message, selection.Warnings, selection.Teams,
                automaticBlocked = state.Options.Automatic && (!state.Scope.Enabled || restorationPending),
                automaticBlockReason = restorationPending ? AutomaticRestorationMessage : "" };
        });
        Register("library.collection.settings", async (a, ct) =>
        {
            if (IsTestMode) throw new InvalidOperationException("La programmation réelle ne peut pas être activée depuis la simulation.");
            var options = Read<LibraryCollectionOptions>(a.GetProperty("options")); options.Validate();
            if (options.Automatic && !Flag(a, "confirmedCollector")) throw new InvalidOperationException("Confirmez que ce poste est chargé de la collecte automatique pour ce périmètre.");
            var context = LibraryCaptureContext(Settings, LibrarySettings);
            var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
            var expected = a.GetProperty("revision").GetInt64();
            if (state.Revision != expected) throw new InvalidOperationException("Les réglages ont changé. Actualisez le menu de collecte.");
            if (state.State == "running") throw new InvalidOperationException("Mettez la collecte en pause avant de modifier son rythme.");
            if (options.Automatic && (!state.Scope.Enabled || state.RunId.Length == 0))
                throw new InvalidOperationException("Lancer une première collecte ciblée pour enregistrer son périmètre avant de programmer les suivantes.");
            state.Options = options; state.NextAt = options.Automatic && !state.Held ? DateTimeOffset.UtcNow.AddMinutes(options.IntervalMinutes) : null;
            return await TicketLibrary.SaveCollectionStateAsync(context.Fingerprint, state, expected, ct).ConfigureAwait(false);
        });
        RegisterLibraryCollectionScopeOperations();
        RegisterLibraryBootstrapOperations();
    }

    // Controls and the bounded read-only journal bypass the operation semaphore. They never start a browser read.
    private bool TryCollectionControl(string operation, JsonElement args, CancellationToken ct, out Task<object?> result)
    {
        result = null!;
        if (operation is not ("library.collection.control" or "library.collection.status" or "library.collection.events")) return false;
        if (_simulation is not null || IsSimulationInstance) { result = Task.FromResult<object?>(new { supported = false, state = "simulation" }); return true; }
        ct.ThrowIfCancellationRequested();
        if (operation == "library.collection.events") { result = ReadCollectionEventsAsync(args.Clone(), ct); return true; }
        result = Task.FromResult<object?>(operation == "library.collection.status" ? ReadCollectionActivity() : ControlLibraryCollection(args));
        return true;
    }
    private CollectionActivity ReadCollectionActivity()
    {
        if (IsCachedSource) return new();
        var context = CurrentCollectionContext();
        lock (_collectionGate) return context?.Fingerprint == _collectionContextFingerprint
            || context is null && _collectionSourceIdentity == CollectionSourceIdentity() && _collectionJournal is { RunId.Length: 0 }
            ? _collectionActivity : new();
    }
    private object ControlLibraryCollection(JsonElement args)
    {
        var action = Text(args, "action", 20); var session = Text(args, "sessionId", 32);
        if (action is not ("pause" or "stop")) throw new InvalidDataException("Commande de collecte inconnue.");
        CancellationTokenSource cancellation;
        lock (_collectionGate)
        {
            if (_collectionCancellation is null || session.Length == 0 || session != _collectionActivity.SessionId)
                return new { requested = false, reason = "La collecte ciblée n’est plus active." };
            if (_collectionIntent != "stop") _collectionIntent = action;
            _collectionActivity = _collectionActivity with { State = _collectionIntent == "stop" ? "stopping" : "pausing", UpdatedAt = DateTimeOffset.UtcNow };
            cancellation = _collectionCancellation;
        }
        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        Publish("library.collection.progress", ReadCollectionActivity());
        return new { requested = true, message = "Arrêt des nouvelles lectures ; conservation du point de reprise en cours." };
    }

    /// <summary>Called by the desktop when Windows announces that the computer goes to sleep. The collection in progress pauses after
    /// the read in progress, as with Pause, to be resumed once when the computer wakes; a pause or a stop already asked for stays as it
    /// is. Returns at once: the computer does not wait.</summary>
    public bool PauseLibraryCollectionForSleep()
    {
        CancellationTokenSource cancellation;
        lock (_collectionGate)
        {
            if (_collectionCancellation is null || _collectionIntent is "pause" or "stop") return false;
            _collectionIntent = "sleep";
            _sleepPause = new(_collectionContextFingerprint, _collectionActivity.SessionId, _collectionAutomatic);
            _collectionActivity = _collectionActivity with
            {
                State = "pausing", Message = "Mise en veille du poste : pause de la collecte après la lecture en cours.", UpdatedAt = DateTimeOffset.UtcNow
            };
            cancellation = _collectionCancellation;
        }
        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        Publish("library.collection.progress", ReadCollectionActivity());
        return true;
    }

    /// <summary>Called by the desktop when the computer wakes. A collection paused by its sleep is resumed by the next pass of the
    /// schedule, which already waits for an unlocked session and the network.</summary>
    public void ResumeLibraryCollectionAfterSleep()
    {
        lock (_collectionGate)
            if (_sleepPause is { } pause) _sleepPause = pause with { Woken = true };
    }
    private string CollectionIntent() { lock (_collectionGate) return _collectionIntent; }
    private void CollectionProgress(Func<CollectionActivity, CollectionActivity> change)
    {
        object snapshot;
        lock (_collectionGate) { _collectionActivity = change(_collectionActivity) with { UpdatedAt = DateTimeOffset.UtcNow }; snapshot = _collectionActivity; }
        Publish("library.collection.progress", snapshot);
    }

    private async Task<object?> CollectLibraryControlledAsync(JsonElement args, CancellationToken requestCancellation)
    {
        if (TicketSearchIndexWorking) throw new InvalidOperationException("L’index des titres est en cours. Mettez-le en pause avant de lancer une collecte des fiches.");
        var mode = Text(args, "mode", 30, "incremental");
        if (mode is not ("incremental" or "all" or "retry" or "resume")) throw new InvalidDataException("Mode de collecte inconnu.");
        var settings = Settings.Copy(); _ = TargetUrlPolicy.Validate(settings.PortalUrl);
        LibraryPreferences preferences; TicketLibraryStore local; TicketLibraryCaptureContext context; LibraryCollectionState state;
        try
        {
            preferences = LibrarySettings.Copy(); context = LibraryCaptureContext(settings, preferences); local = TicketLibrary;
            state = await local.CollectionStateAsync(context.Fingerprint, requestCancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            throw new CollectionPreparationException(error switch
            {
                SqliteException sql => $"La bibliothèque locale n’a pas pu être ouverte (SQLite {sql.SqliteErrorCode}/{sql.SqliteExtendedErrorCode}). Vérifiez le fichier et l’espace disponible.",
                UnauthorizedAccessException => "L’accès aux réglages ou à la bibliothèque locale a été refusé. Vérifiez les droits du dossier.",
                InvalidDataException or JsonException => "Les réglages, le chemin ou le format de la bibliothèque locale ne sont pas reconnus. Les données existantes sont conservées.",
                _ => "Les réglages ou le dossier de la bibliothèque locale ne sont pas accessibles. Vérifiez le disque et les fichiers verrouillés."
            });
        }
        if (state.State == "running") throw new InvalidOperationException("Une collecte utilise déjà cette bibliothèque locale.");
        if (state.Held && mode == "incremental" && !Flag(args, "confirmedNewCycle"))
            throw new InvalidOperationException("Une collecte est suspendue. Reprenez-la ou confirmez explicitement un nouveau cycle ; les contenus restent conservés.");
        var resumeId = mode == "resume" ? Text(args, "runId", 32, state.RunId) : "";
        if (mode == "resume" && resumeId.Length == 0) throw new InvalidOperationException("Aucune collecte enregistrée à reprendre.");
        var parent = mode == "retry" ? Text(args, "runId", 32) : "";
        var missingOnly = Flag(args, "missingOnly");
        if (missingOnly && mode != "retry") throw new InvalidDataException("Le complément des contenus manquants nécessite le journal de la collecte précédente.");
        var targets = mode == "retry" ? await local.CaptureRetryTargetsAsync(parent, context, requestCancellation, missingOnly: missingOnly).ConfigureAwait(false) : null;
        if (targets is { Count: 0 }) throw new InvalidOperationException(missingOnly
            ? "Aucun contenu manquant à lire dans ce passage. Les fiches déjà conservées restent disponibles, même si leur version est à confirmer."
            : "Aucune fiche à reprendre dans cet essai.");
        var plan = await ResolveCollectionPlanAsync(args, mode, resumeId, parent, state, context, targets, requestCancellation).ConfigureAwait(false);
        var allTabs = plan is null && (mode is "resume" or "retry"
            ? await local.CaptureReadsAllTabsAsync(mode == "resume" ? resumeId : parent, context, requestCancellation).ConfigureAwait(false)
            : state.Options.AllTicketTabs);
        if (allTabs) context = context with { ReaderSignature = TicketLibraryAcquisition.AllTabsReader };
        if (plan is null || state.Options.LargeInventory)
        {
            TicketLibraryAcquisition.SetFullInventoryCapacity(settings);
        }
        if (plan is { Selected: 0 }) throw new InvalidOperationException("Aucun ticket ne correspond à ce périmètre. Modifier les filtres puis prévisualiser la sélection.");
        state.Options.Validate();
        if (plan is not null && mode == "resume")
        {
            var previous = await local.GetCaptureAsync(resumeId, requestCancellation).ConfigureAwait(false);
            if (previous.Status == "completed")
                throw new InvalidOperationException("Ce passage ciblé est déjà terminé. Utilisez « Reprendre les erreurs » pour les fiches à vérifier, ou prévisualisez un nouveau passage. Les lots terminés ne sont pas revalidés en rouvrant leur ancien journal.");
        }
        using var controlled = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation);
        var budgetClock = System.Diagnostics.Stopwatch.StartNew();
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(state.Options.MaximumMinutes));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(controlled.Token, budget.Token);
        var ct = linked.Token; var session = Guid.NewGuid().ToString("N");
        string runId = "", outcome = "attention"; var limits = new List<string>(); var finished = false; var checkpointStarted = false; var ownsJournal = false;
        LibraryCollectionJournalSession journal;
        lock (_collectionGate)
        {
            if (_collectionCancellation is not null) throw new InvalidOperationException("Une collecte est déjà active sur ce poste.");
            _collectionCancellation = controlled; _collectionIntent = ""; _collectionAutomatic = Flag(args, "automatic");
            _collectionActivity = new() { SessionId = session, State = "running", Phase = "Préparation du journal", PhaseCode = "prepare" };
            _collectionContextFingerprint = context.Fingerprint;
            _collectionSourceIdentity = CollectionSourceIdentity();
            _collectionJournal = journal = new(local, context, () => Log("BIBLIOTHÈQUE · journal disponible dans cette session ; sauvegarde locale des événements interrompue."));
        }
        try
        {
            CollectionDiagnostic(journal, "lease", "Vérification du poste collecteur", "collection-start", "Démarrage du passage ; vérification du droit de collecte et du point de reprise.");
            await using var lease = await LibraryCollectorLease.AcquireAsync(preferences, context.Installation, preferences.PostgresEnabled ? LibraryConnectionPassword(preferences) : "", ct).ConfigureAwait(false);
            using var pacing = LibraryCollectionPacer.Enter(state.Options,
                (requests, delay) => CollectionProgress(s => s with { Requests = requests, WaitSeconds = Math.Max(0, delay.TotalSeconds) }),
                async token =>
                {
                    if (Flag(args, "automatic") && !state.Options.Allows(DateTimeOffset.UtcNow))
                    { budget.Cancel(); token.ThrowIfCancellationRequested(); }
                    await lease.VerifyAsync(token).ConfigureAwait(false);
                });
            void SaveTiming(TicketLibraryCaptureReport report)
            {
                var requests = ReadCollectionActivity().Requests;
                if (mode != "incremental" || !report.IsSuccessful || requests < 1 || report.Targeted < 1) return;
                state.Timings ??= new();
                state.Timings.Add(new(plan != null, allTabs, report.Targeted, report.Read, requests, pacing.WorkSeconds));
                state.Timings = state.Timings.TakeLast(12).ToList();
            }
            if (mode == "resume")
            {
                runId = resumeId;
                missingOnly = await local.ResumeCaptureAsync(runId, context, ct).ConfigureAwait(false);
            }
            else runId = await local.BeginCaptureAsync(context, mode, parent, ct, retryTargets: targets, missingOnly: missingOnly).ConfigureAwait(false);
            journal.Bind(runId);
            ownsJournal = true;
            if (plan is not null && mode != "resume") await local.SaveCollectionPlanAsync(runId, context, plan, ct).ConfigureAwait(false);
            state.Scope = plan?.Scope ?? new();
            if (plan is not null && mode is not ("retry" or "resume"))
                state.ScopeRunId = Flag(args, "automatic") && state.ScopeRunId.Length > 0 ? state.ScopeRunId : runId;
            else if (plan is not null && (state.ScopeRunId.Length == 0
                || (mode == "retry" ? parent : resumeId) != state.RunId))
                state.ScopeRunId = mode == "retry" ? parent : runId;
            else if (plan is null) state.ScopeRunId = "";
            state.RunId = runId; state.State = "running"; state.NextAt = null;
            state = await local.SaveCollectionStateAsync(context.Fingerprint, state, state.Revision, ct).ConfigureAwait(false); checkpointStarted = true;
            if (plan is not null)
            {
                await CollectLibraryWindowsAsync(local, context, settings, preferences, state, runId, mode, plan, journal, limits, ct).ConfigureAwait(false);
                await local.FinishCaptureAsync(runId, "completed", limits, ct).ConfigureAwait(false); finished = true; outcome = "completed";
                var completedReport = await local.GetCaptureAsync(runId, ct).ConfigureAwait(false);
                var readiness = await local.CaptureKnowledgeReadinessAsync(runId, ct).ConfigureAwait(false);
                var fullyCovered = ReadCollectionActivity().Coverage is { Selected: > 0, ToRead: 0 };
                var successful = completedReport.IsSuccessful && fullyCovered && readiness.IsReady;
                outcome = successful ? "completed" : "attention";
                if (successful) { state.LastSuccess = DateTimeOffset.UtcNow; SaveTiming(completedReport); }
                var completionMessage = completedReport.Message + " · Périmètre ciblé vérifié par lots."
                    + " " + readiness.Message;
                CollectionDiagnostic(journal, "completed", "Passage terminé", "collection-completed", completionMessage,
                    successful ? "info" : "warning");
                CollectionProgress(s => s with { Message = completionMessage, Readiness = readiness, ErrorCode = successful ? "" : "collection-incomplete" });
            }
            else
            {
                CollectionProgress(s => s with { RunId = runId, Phase = mode == "resume" ? "Revalidation de l’index, contenus conservés" : "Lecture de l’index accessible" });
                CollectionDiagnostic(journal, "index", "Lecture de l’index accessible", mode == "resume" ? "collection-resume" : "index-start",
                    mode == "resume" ? "Reprise du même journal ; les contenus déjà enregistrés sont conservés." : "Journal ouvert ; lecture des tickets de tous les statuts dans les entités accessibles.");
                LibraryProgress("Lecture de l’index de tous les statuts dans les entités accessibles…");
                // The index can span many GLPI pages before the first ticket is examined: show its progress instead of a frozen zero.
                var indexPhase = mode == "resume" ? "Revalidation de l’index" : "Lecture de l’index accessible";
                var warned = false;
                void CheckIndexBudget(LibraryIndexProgress p, bool finalPass)
                {
                    if (warned || p.RemainingMinutes is not double estimate) return;
                    var remaining = Math.Max(0, state.Options.MaximumMinutes - budgetClock.Elapsed.TotalMinutes);
                    if (estimate <= remaining) return;
                    warned = true;
                    var advice = state.Options.MaximumMinutes < 1440
                        ? "Le mode « Grand volume » propose jusqu’à 1 440 min par passage."
                        : "Les contenus déjà enregistrés restent disponibles.";
                    CollectionDiagnostic(journal, finalPass ? "verification" : "index", finalPass ? "Confirmation finale" : indexPhase,
                        "index-budget", $"À ce rythme, environ {Math.Ceiling(estimate):N0} min restent pour cette lecture de l’index. " +
                        $"Le budget restant est de {Math.Ceiling(remaining):N0} min. {advice} Une reprise relit l’index depuis la première page.",
                        "warning", changePhase: false);
                }
                var indexProgress = new InlineProgress<ExtractionProgress>(p =>
                {
                    // Preserve the actual page, total, elapsed wait and ETA supplied by the native reader.
                    var message = p.Message.Length > 0 ? indexPhase + " · " + p.Message : indexPhase;
                    CollectionProgress(s => s with { Phase = message, PhaseCode = "index" });
                });
                void IndexDiagnostic(LibraryIndexProgress p)
                {
                    if (p.Category == "page-read")
                    {
                        CollectionDiagnostic(journal, "index", indexPhase, "index-page", p.Message, changePhase: false);
                        CheckIndexBudget(p, finalPass: false);
                    }
                    else
                        CollectionDiagnostic(journal, p.Phase, p.PhaseLabel, p.Category, p.Message,
                            p.Category == "restore-unconfirmed" ? "warning" : "info", changePhase: p.Phase != "page");
                }
                var index = await Browser.ReadTicketLibraryIndexAsync(settings, indexProgress, ct, preferences.SourceDateOrder, IndexDiagnostic).ConfigureAwait(false);
                index.RequireFullInventory();
                RememberTicketTotal(context, index);
                foreach (var seed in index.Tickets) NormalizeLibraryDate(seed, preferences);
                IReadOnlyCollection<string>? resumedKeys = null;
                if (mode == "resume") resumedKeys = await local.ReconcileCaptureIndexAsync(runId, index, ct).ConfigureAwait(false);
                else await local.SetCaptureIndexAsync(runId, index, targets, ct).ConfigureAwait(false);
                limits.AddRange(index.Limitations);
                CollectionDiagnostic(journal, "index", "Index enregistré", index.Complete ? "index-saved" : "index-partial",
                    (index.ExpectedTotal is int total ? $"GLPI annonce {total:N0} tickets tous statuts hors corbeille. " : "") +
                    $"{index.Tickets.Count:N0} tickets distincts enregistrés dans le point de reprise. " + (index.Complete ? "Pagination confirmée." : "Index partiel : les limites sont conservées."), index.Complete ? "info" : "warning");
                var selected = resumedKeys?.ToHashSet(StringComparer.Ordinal) ?? targets?.Select(t => t.TicketKey).ToHashSet(StringComparer.Ordinal);
                var tickets = index.Tickets.Where(s => selected is null || selected.Contains(TicketLibraryRules.Key(s.Ticket))).ToList();
                var delays = await local.CollectionDeferralsAsync(context, ct).ConfigureAwait(false);
                tickets = await OrderCollectionAsync(local, tickets, settings.Dashboard, delays, ct).ConfigureAwait(false);
                CheckCollectionDates(tickets, preferences, journal, limits);
                var requiredReads = mode == "resume" ? await local.RequiredCollectionReadKeysAsync(runId, ct).ConfigureAwait(false) : null;
                // The live index, not elapsed time since reading, decides whether a
                // confirmed complete body must be fetched. A forced pass is explicit.
                var policy = new TicketLibraryCachePolicy();
                var processed = 0; var reused = 0; var failures = 0; TicketReference? lastRead = null;
                CollectionProgress(s => s with { Total = tickets.Count, Phase = "Lecture des contenus nouveaux, incomplets ou modifiés" });
                CollectionDiagnostic(journal, "details", "Lecture des fiches", "details-start", $"{tickets.Count:N0} tickets à examiner ; réutilisation des contenus encore valides et lecture des autres.");
                foreach (var seed in tickets)
                {
                    ct.ThrowIfCancellationRequested(); var key = TicketLibraryRules.Key(seed.Ticket);
                    try
                    {
                        if (!missingOnly || !await local.PreserveCaptureContentAsync(runId, key, ct).ConfigureAwait(false))
                        {
                            // A saved but unconfirmed body is checked against the refreshed index before any re-download.
                            // The store checks the exact revision/hash/proof and never confirms a competing version.
                            if (mode == "resume" && index.Complete) await local.ConfirmCaptureTicketAsync(runId, seed, true, ct).ConfigureAwait(false);
                            var observed = await local.ObserveCaptureSeedAsync(runId, seed, ct).ConfigureAwait(false); policy.Now = DateTimeOffset.UtcNow;
                            policy.ForceRefresh = mode == "all" || requiredReads?.Contains(key) == true;
                            if (TicketLibraryStore.CanSkip(seed, observed.Document, context.ReaderSignature, policy))
                            {
                                var awaiting = !TicketLibraryRules.IsContentConfirmed(observed.Document);
                                if (mode == "resume") await local.RecordCollectionResumeReuseAsync(runId, key, ct, awaiting).ConfigureAwait(false);
                                else await local.RecordCollectionReuseAsync(runId, key, ct, awaiting).ConfigureAwait(false);
                                reused++;
                            }
                            else
                            {
                                await local.RecordCaptureReadingAsync(runId, key, ct).ConfigureAwait(false);
                                var detail = await LibraryCollectionPacer.ReadDetailAsync(() => Browser.ReadTicketLibraryDetailsAsync(
                                    seed.Ticket, settings, Progress(), ct, allTabs || observed.Document.ReaderSignature == TicketLibraryAcquisition.AllTabsReader)).ConfigureAwait(false);
                                await local.SaveCaptureDetailAsync(runId, seed, detail, observed.Document.LocalRevision, ct).ConfigureAwait(false);
                                lastRead = seed.Ticket;
                            }
                        }
                        failures = 0;
                    }
                    catch (Exception error) when (IsLibraryCaptureFailure(error))
                    {
                        if (error is SqliteException or IOException or UnauthorizedAccessException or NpgsqlException or LibraryCollectorLeaseException) throw;
                        await local.RecordCaptureFailureAsync(runId, key, LibraryCaptureFailureCategory(error), ct).ConfigureAwait(false);
                        CollectionDiagnostic(journal, "details", "Lecture d’une fiche", LibraryCaptureFailureCategory(error),
                            LibraryCaptureFailureMessage(error), "error", seed.Ticket.Id, changePhase: false);
                        failures++;
                        if (failures >= state.Options.ConsecutiveErrorLimit)
                            throw new CollectionStoppedException("Plusieurs lectures n’ont pas abouti. Les causes par ticket sont conservées dans le journal ; vérifiez la connexion et la session avant une reprise explicite.");
                    }
                    processed++; CollectionProgress(s => s with { Processed = processed, Reused = reused });
                    if (processed == 1 || processed % 25 == 0 || processed == tickets.Count)
                        CollectionDiagnostic(journal, "details", "Contenus enregistrés", "details-progress", $"{processed:N0} / {tickets.Count:N0} tickets examinés ; {reused:N0} contenus réutilisés.", changePhase: false);
                    LibraryProgress($"Bibliothèque · {processed}/{tickets.Count} tickets · {reused} contenus conservés sans nouvelle lecture");
                }
                // A convenience only: the collection result does not depend on it.
                if (lastRead is not null)
                    try { await Browser.RememberTicketFormTabAsync(lastRead, settings, ct).ConfigureAwait(false); }
                    catch (Exception error) when (error is PlaywrightException or TimeoutException or InvalidOperationException) { }
                var finalVerified = false; var finalRead = false;
                try
                {
                    CollectionProgress(s => s with { Phase = "Confirmation finale des dates et du périmètre" });
                    CollectionDiagnostic(journal, "verification", "Confirmation finale", "verification-start", "Relecture de l’index pour confirmer les dates, les contenus et le périmètre.");
                    warned = false;
                    var verificationProgress = Progress();
                    var finalProgress = new InlineProgress<ExtractionProgress>(p =>
                    {
                        verificationProgress.Report(p);
                        CollectionProgress(s => s with { Phase = "Confirmation finale · " + p.Message, PhaseCode = "verification" });
                    });
                    var final = await Browser.ReadTicketLibraryIndexAsync(settings, finalProgress, ct, preferences.SourceDateOrder, p =>
                    {
                        CollectionDiagnostic(journal, "verification-" + p.Phase, "Confirmation finale · " + p.PhaseLabel, p.Category, p.Message,
                            p.Category == "restore-unconfirmed" ? "warning" : "info", changePhase: p.Phase != "page");
                        CheckIndexBudget(p, finalPass: true);
                    }).ConfigureAwait(false);
                    final.RequireFullInventory();
                    if (ObjectIdentity.Installation(final.SourceUrl) != context.Installation || final.ScopeFingerprint != index.ScopeFingerprint)
                        throw new GlpiLibraryIndexException("all-status", "index-scope", "Le profil ou le périmètre d’entités a changé lors de la confirmation finale. Les contenus reçus restent conservés.");
                    finalVerified = final.ConfirmsGlobalInventory(index);
                    RememberTicketTotal(context, final);
                    // The store only confirms an initial member with its exact version and body proof.
                    // Another ticket arriving during a long passage changes inventory coverage,
                    // but does not invalidate two observations of this ticket in the same scope.
                    foreach (var batch in final.Tickets.Where(seed => selected is null || selected.Contains(TicketLibraryRules.Key(seed.Ticket))).Chunk(256))
                    {
                        foreach (var seed in batch) NormalizeLibraryDate(seed, preferences);
                        await local.ConfirmCaptureBatchAsync(runId, batch, scopeVerified: true, ct).ConfigureAwait(false);
                    }
                    finalRead = true; limits.AddRange(final.Limitations);
                    if (!finalVerified)
                    {
                        const string message = "La liste des identifiants a changé pendant le passage. Les fiches retrouvées avec la même version ont été contrôlées individuellement. Relancer « Mettre à jour » pour collecter les arrivées.";
                        limits.Add(message);
                        CollectionDiagnostic(journal, "verification", "Confirmation finale", "index-unconfirmed", message, "warning");
                    }
                }
                catch (Exception error) when (IsLibraryCaptureFailure(error) && error is not (SqliteException or IOException or UnauthorizedAccessException or NpgsqlException or LibraryCollectorLeaseException))
                {
                    limits.Add("La confirmation finale n’a pas abouti. Les contenus reçus restent consultables et reprenables.");
                    CollectionDiagnostic(journal, "verification", "Confirmation finale", LibraryCaptureFailureCategory(error), LibraryCaptureFailureMessage(error), "warning");
                }
                await local.FinishCaptureVerificationAsync(runId, finalRead, finalVerified, ct).ConfigureAwait(false);
                limits.Add("Les fichiers joints ne sont pas téléchargés automatiquement : seules leurs références disponibles sont conservées.");
                await local.FinishCaptureAsync(runId, "completed", limits, ct).ConfigureAwait(false); finished = true; outcome = "completed";
                var completedReport = await local.GetCaptureAsync(runId, ct).ConfigureAwait(false);
                var readiness = await local.CaptureKnowledgeReadinessAsync(runId, ct).ConfigureAwait(false);
                var successful = completedReport.IsSuccessful && readiness.IsReady;
                outcome = successful ? "completed" : "attention";
                if (successful) { state.LastSuccess = DateTimeOffset.UtcNow; SaveTiming(completedReport); }
                var completionMessage = completedReport.Message + (finalVerified ? " · Périmètre final confirmé." : " · Fraîcheur finale à confirmer.")
                    + " " + readiness.Message;
                CollectionDiagnostic(journal, "completed", "Passage terminé", "collection-completed", completionMessage,
                    successful ? "info" : "warning");
                CollectionProgress(s => s with { Message = completionMessage, Readiness = readiness, ErrorCode = successful ? "" : "collection-incomplete" });
            }
        }
        catch (OperationCanceledException)
        {
            string intent; lock (_collectionGate) intent = _collectionIntent;
            outcome = intent == "stop" ? "stopped" : intent is "pause" or "sleep" ? "paused" : budget.IsCancellationRequested && !requestCancellation.IsCancellationRequested ? "budget" : "interrupted";
            limits.Add(intent == "sleep" ? SleepPaused
                : outcome == "budget" && plan is null ? "Budget atteint. Les fiches enregistrées sont conservées. La reprise relit l’index depuis la première page. Vérifiez le budget du passage dans les réglages de collecte."
                : outcome == "budget" ? "Budget atteint. Les fiches et les lots terminés sont conservés pour la reprise."
                : "Collecte suspendue. Les contenus enregistrés et le journal sont conservés.");
            CollectionDiagnostic(journal, "interrupted", "Collecte suspendue", "collection-" + outcome, limits[^1], "warning");
            CollectionProgress(s => s with { Message = limits[^1], ErrorCode = "collection-" + outcome });
        }
        // A read that fails once the computer goes to sleep fails because of the sleep (network cut, browser frozen): the collection is
        // paused as for the sleep, not left to be checked. A local storage failure stays one.
        catch (Exception error) when (IsLibraryCaptureFailure(error) && error is not (SqliteException or IOException or UnauthorizedAccessException) && CollectionIntent() == "sleep")
        {
            outcome = "paused";
            limits.Add(SleepPaused);
            CollectionDiagnostic(journal, "interrupted", "Collecte suspendue", "collection-paused", SleepPaused + " Lecture interrompue : " + LibraryCaptureFailureMessage(error), "warning");
            CollectionProgress(s => s with { Message = SleepPaused, ErrorCode = "collection-paused" });
        }
        catch (Exception error) when (IsLibraryCaptureFailure(error))
        {
            outcome = "attention";
            var code = LibraryCaptureFailureCategory(error); var message = LibraryCaptureFailureMessage(error);
            limits.Add(message);
            var phase = error is GlpiLibraryIndexException indexError ? indexError.PhaseLabel : ReadCollectionActivity().Phase;
            CollectionDiagnostic(journal, error is GlpiLibraryIndexException indexFailure ? indexFailure.Phase : ReadCollectionActivity().PhaseCode,
                phase.Length > 0 ? phase : "Collecte des tickets", code, message, "error");
            CollectionProgress(s => s with { Message = message, ErrorCode = code });
        }
        finally
        {
            // Caller cancellation must not cancel the short transaction that stores the resume point.
            using var saveBudget = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                if (ownsJournal && !finished)
                {
                    // Keep the historical journal contract for a cancelled request,
                    // independently of the held scheduler state stored below.
                    var journalStatus = outcome switch
                    {
                        "paused" or "stopped" => outcome,
                        "attention" => "failed",
                        "interrupted" when requestCancellation.IsCancellationRequested => "cancelled",
                        _ => "interrupted"
                    };
                    await local.FinishCaptureAsync(runId, journalStatus, limits, saveBudget.Token).ConfigureAwait(false);
                }
                if (checkpointStarted)
                {
                    state.State = outcome;
                    state.NextAt = state.Options.Automatic && !state.Held ? DateTimeOffset.UtcNow.AddMinutes(state.Options.IntervalMinutes) : null;
                    state = await local.SaveCollectionStateAsync(context.Fingerprint, state, state.Revision, saveBudget.Token).ConfigureAwait(false);
                }
                if (checkpointStarted && plan is not null && !finished)
                {
                    var savedCoverage = await local.CollectionPlanCoverageAsync(runId, context, saveBudget.Token).ConfigureAwait(false);
                    CollectionProgress(s => s with { Coverage = savedCoverage });
                }
            }
            catch (Exception error) when (IsLibraryCaptureFailure(error) || error is OperationCanceledException)
            {
                outcome = "interrupted";
                const string checkpointError = "Le point de reprise n’a pas pu être finalisé ; le journal sera vérifié à la prochaine ouverture, sans reprise automatique.";
                CollectionDiagnostic(journal, "checkpoint", "Sauvegarde du point de reprise", "local-storage",
                    checkpointError, "error");
                CollectionProgress(s => s with { PhaseCode = "checkpoint", Phase = "Sauvegarde du point de reprise", ErrorCode = "local-storage", Message = checkpointError });
            }
            finally
            {
                if (ownsJournal) TicketLibraryStore.ReleaseCapture(runId);
                lock (_collectionGate)
                {
                    _collectionCancellation = null; _collectionIntent = "";
                    // The pause of a sleep is kept only when this collection did pause with its resume point saved.
                    if (_sleepPause is { RunId.Length: 0 } pause && pause.Session == session)
                        _sleepPause = outcome == "paused" && runId.Length > 0 ? pause with { RunId = runId } : null;
                }
                await journal.CompleteAsync(saveBudget.Token).ConfigureAwait(false);
                CollectionProgress(s => s with { State = outcome, WaitSeconds = 0 });
                Publish("library.changed", new { captured = true, runId });
            }
        }
        // The caller must observe its cancellation, but only after durable state
        // has been committed. Dedicated pause/stop and budget tokens are separate.
        requestCancellation.ThrowIfCancellationRequested();
        if (!ownsJournal) throw new InvalidOperationException("La collecte n’a pas pu ouvrir son journal. Aucune lecture de ticket n’a été lancée.");
        using var reportBudget = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var report = await local.GetCaptureAsync(runId, reportBudget.Token).ConfigureAwait(false);
        var finalReadiness = await local.CaptureKnowledgeReadinessAsync(runId, reportBudget.Token).ConfigureAwait(false);
        return new { report.RunId, report.Message, report.Status, report.StatusLabel, report.StartedAt, report.CompletedAt, report.Mode, report.AllTicketTabs,
            report.Observed, report.Targeted, report.Processed, report.Read, report.Reused, report.Failed, report.Partial,
            report.Conflicts, report.Unconfirmed, report.RetryCount, report.Scope, report.FinalScopeVerified, report.Limitations,
            isSuccessful = report.IsSuccessful && finalReadiness.IsReady && outcome == "completed",
            needsAttention = report.NeedsAttention || !finalReadiness.IsReady || outcome == "attention",
            readiness = finalReadiness, preflight = ReadCollectionActivity().Preflight,
            coverage = ReadCollectionActivity().Coverage, collectionState = outcome };
    }

    private async Task<bool> AutomaticCollectionTickAsync(CancellationToken ct)
    {
        if (TicketSearchIndexWorking || IsTestMode || IsFileSource || IsCachedSource || IsHistorical || SessionLocked || EditorOpen || !_networkAvailable()
            || !Uri.TryCreate(Settings.PortalUrl, UriKind.Absolute, out var portal) || portal.Scheme is not ("http" or "https")) return false;
        var context = LibraryCaptureContext(Settings, LibrarySettings);
        var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
        // A collection paused by the sleep of the computer is resumed once, as with Resume, after the computer woke. One resumed,
        // stopped or replaced since, or of another source, is left as it is. A manual collection stays manual: the schedule is untouched.
        SleepPause? woke = null;
        lock (_collectionGate)
            if (_sleepPause is { Woken: true, RunId.Length: > 0 } pause && _collectionCancellation is null) { woke = pause; _sleepPause = null; }
        if (woke is not null && woke.Context == context.Fingerprint && state.State == "paused" && state.RunId == woke.RunId)
        {
            lock (_executionAdmission)
            {
                if (_collectionRequestReserved) return false;
                CurrentOperation = "library.capture";
            }
            EnsureCachedSourceOperationAllowed("library.capture"); EnsureSourceOperationAllowed("library.capture");
            Log("Réveil du poste : reprise de la collecte mise en pause par la veille.");
            var resume = JsonSerializer.SerializeToElement(new { mode = "resume", runId = woke.RunId, automatic = woke.Automatic }, Json);
            Publish("operation.state", new { busy = true, operation = "library.capture" });
            await CaptureLibraryAsync(resume, ct).ConfigureAwait(false); return true;
        }
        if (!state.Options.Automatic || !state.Scope.Enabled || state.Held || state.State == "running" || state.NextAt is null || state.NextAt > DateTimeOffset.UtcNow || !state.Options.Allows(DateTimeOffset.UtcNow)) return false;
        lock (_executionAdmission)
        {
            if (_collectionRequestReserved) return false;
            CurrentOperation = "library.capture";
        }
        EnsureCachedSourceOperationAllowed("library.capture"); EnsureSourceOperationAllowed("library.capture");
        state.NextAt = DateTimeOffset.UtcNow.AddMinutes(state.Options.IntervalMinutes);
        state = await TicketLibrary.SaveCollectionStateAsync(context.Fingerprint, state, state.Revision, ct).ConfigureAwait(false);
        var args = JsonSerializer.SerializeToElement(new { mode = state.State == "budget" && state.RunId.Length > 0 ? "resume" : "incremental", runId = state.RunId, automatic = true }, Json);
        Publish("operation.state", new { busy = true, operation = "library.capture" });
        await CaptureLibraryAsync(args, ct).ConfigureAwait(false); return true;
    }
}
