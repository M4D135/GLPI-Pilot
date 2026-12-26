using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public interface IPilotHost
{
    Task<string?> OpenFileAsync(string title, string filter);
    async Task<string[]> OpenFilesAsync(string title, string filter)
    {
        var file = await OpenFileAsync(title, filter);
        return file is null ? [] : [file];
    }
    Task<string?> SaveFileAsync(string title, string filter, string suggestedName);
    Task<string?> PickFolderAsync(string title);
    Task SetClipboardAsync(string text);
    Task<(string? File, string? Text)> ReadRelaisClipboardAsync() => throw new PlatformNotSupportedException();
    Task ShowRelaisFolderAsync(string directory) => throw new PlatformNotSupportedException();
    Task OpenExternalAsync(string url);
    Task CloseAsync();
    Task<byte[]> CapturePngAsync();
    Task PrintPdfAsync(string path);
    Task<bool> NotifyAsync(string title, string message);
}

/// <summary>Owns the desktop session. Only registered operations reach the C# engines; the page never executes code here.</summary>
public sealed partial class PilotApplication : IAsyncDisposable
{
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 48,
        NumberHandling = JsonNumberHandling.Strict
    };
    private readonly Dictionary<string, Func<JsonElement, CancellationToken, Task<object?>>> _handlers = new(StringComparer.Ordinal);
    private readonly OperationLanes _lanes = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<string, object?> _publish;
    private readonly ConcurrentQueue<string> _logs = new();
    private readonly LocalResultMappingStore _localMappings = new();
    private readonly OperationJournal _journal;
    private readonly object _executionAdmission = new();
    private readonly Dictionary<Task, CancellationTokenSource> _pendingExecutions = new();
    private readonly HashSet<CancellationTokenSource> _assistantQuestions = new();
    private readonly HashSet<CancellationTokenSource> _ticketCounts = new();
    private AppSettings _savedSettings;
    private AppSettings? _resultContext;
    private sealed record LocalFileTestContext(ExtractionResult? Previous, CityEnrichmentResult? Locations, SnapshotDocument? Historical,
        AppSettings? Interpretation, string InitialQueries, string FileName, long? SourceRows, bool FileReadComplete, int MissingFormulaValues);
    private LocalFileTestContext? _localFileTest = null;
    private readonly string? _simulationRoot;
    private PilotApplication? _simulation;
    private bool IsSimulationInstance => _simulationRoot is not null;
    private AppSettings _settings = null!;
    private ExtractionResult? _result;
    private SnapshotDocument? _historicalDocument;
    private CityEnrichmentResult? _locations;
    private long _revision;
    private Task? _disposeTask;
    private volatile bool _disposed;
    private volatile bool _isBusy;
    private volatile string _currentOperation = "", _currentQuestion = "";
    public AppSettings Settings { get => _simulation?.Settings ?? _settings; private set => _settings = value; }
    public ExtractionResult? Result { get => _simulation is { } simulation ? simulation.Result : _result; private set => _result = value; }
    public SnapshotDocument? HistoricalDocument { get => _simulation is { } simulation ? simulation.HistoricalDocument : _historicalDocument; private set => _historicalDocument = value; }
    public CityEnrichmentResult? Locations { get => _simulation is { } simulation ? simulation.Locations : _locations; private set => _locations = value; }
    public BrowserService Browser { get; }
    private readonly SnapshotStore _snapshots;
    public SnapshotStore Snapshots => _simulation?.Snapshots ?? _snapshots;
    public BackgroundWorkScheduler Jobs { get; } = new();
    public IPilotHost Host { get; }
    public long Revision { get => _simulation?.Revision ?? _revision; private set => _revision = value; }
    public bool IsHistorical => HistoricalDocument is not null;
    public bool IsTestMode => IsSimulationInstance || _simulation is not null;
    public bool IsBusy => _isBusy || _currentQuestion.Length > 0;
    /// <summary>The operation beside a question comes first: the question lasts, and is read once nothing else runs.</summary>
    public string CurrentOperation { get => _currentOperation is { Length: > 0 } running ? running : _currentQuestion; private set => _currentOperation = value; }
    public bool SessionLocked
    {
        get => _sessionLocked;
        set
        {
            lock (_executionAdmission)
            {
                _sessionLocked = value;
                if (value)
                    foreach (var question in _assistantQuestions.Concat(_ticketCounts).ToArray()) question.Cancel();
            }
            ReconsiderRelaisDocumentWork();
            ReconsiderTicketSearchIndexWork();
            // The resident engine of the local model holds gigabytes nobody uses while the session is locked. It stops once no
            // generation runs.
            if (value) CloseRelaisMemory();
            if (value && !IsSimulationInstance) { _ = RelaisLocalModel.UnloadAsync(); _ = StopRelaisHarnessAsync(); }
            else if (!value) WakeRelaisIndex();
        }
    }
    private bool _sessionLocked;
    public bool EditorOpen { get; set; }
    public IReadOnlyCollection<string> Operations => _handlers.Keys;
    public AppSettings EffectiveSettings
    {
        get
        {
            if (_simulation is { } simulation) return simulation.EffectiveSettings;
            var copy = Settings.Copy();
            if (HistoricalDocument is { } history)
            { copy.Dashboard = history.Dashboard.Copy(); copy.Cities = history.Cities.Copy(); copy.Queries = history.Queries.Copy(); }
            else if (Result is not null && _resultContext is { } loadedContext)
            { copy.Dashboard = loadedContext.Dashboard.Copy(); copy.Cities = loadedContext.Cities.Copy(); copy.Queries = loadedContext.Queries.Copy(); }
            if (!IsHistorical && Result is { } result && IsLocalResult(result))
            {
                // A local file remains attached to the interpretation that opened it, even
                // when the user selects another GLPI profile for a future collection.
                if ((_localMappings.Get(result) ?? (Locations is { } locations && ReferenceEquals(locations.Data, result) ? _localMappings.Get(locations.Source) : null)) is { } mapping) copy.Dashboard = mapping;
                if (result.Provenance is { SourceKind: "local", Method: "ticket-library" })
                {
                    // Cached rows keep their own proven installation and canonical ID column.
                    // Online reads/writes still validate against Settings and RequireCurrentResult.
                    copy.PortalUrl = result.SourceUrl;
                    copy.TicketDetails.IdColumn = "ID";
                    copy.TicketDetails.UrlTemplate = "";
                }
            }
            if (!IsHistorical) copy.Dashboard.PersonalTechnician = Settings.Dashboard.PersonalTechnician;
            if (Result?.Provenance is { SourceKind: "browser", Method: "ticket-history-index" })
                copy.TicketDetails.IdColumn = "ID";
            return copy;
        }
    }

    public PilotApplication(IPilotHost host, Action<string, object?> publish, AppSettings? settings = null, BrowserService? browser = null, SnapshotStore? snapshots = null)
        : this(host, publish, settings, browser, snapshots, null) { }
    private PilotApplication(IPilotHost host, Action<string, object?> publish, AppSettings? settings, BrowserService? browser, SnapshotStore? snapshots, string? simulationRoot)
    {
        _relaisBackgroundLifetime = new(_lifetime.Token);
        _simulationRoot = simulationRoot;
        _preferredAudience = ReadAudience();
        Host = host; _publish = publish; Settings = settings?.Copy() ?? AppSettings.Load();
        _savedSettings = Settings.Copy();
        Browser = browser ?? new(); _snapshots = snapshots ?? new(); _journal = new();
        Browser.Log += Log; Browser.ConnectionProgress += message => Publish("operation.progress", new { message });
        RegisterFoundationOperations(); RegisterAnalyticsOperations(); RegisterWorkplaceOperations(); RegisterTerrainOperations(); RegisterCalendarOperations(); RegisterIdentityOperations(); RegisterFieldPreparationOperations(); RegisterComponentOperations();
        RegisterRelaisDocumentOperations();
        RegisterRelaisSleepOperations();
        if (IsSimulationInstance) { RegisterSimulationOperations(); RegisterSimulationIntegrations(); }
        else NotificationPolicy.CanNotify = () => !IsTestMode && !SessionLocked && !AutomationPolicy.IsQuiet(Settings.Automation, DateTimeOffset.Now);
    }

    public Task<object?> ExecuteAsync(string operation, JsonElement arguments, CancellationToken ct = default)
    {
        lock (_executionAdmission)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_handlers.TryGetValue(operation, out var handler)) throw new InvalidDataException("Opération inconnue ; rien n’a été exécuté.");
            if (arguments.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Les paramètres de l’opération doivent être un objet.");
            ct.ThrowIfCancellationRequested();
            CheckOperatorOperation(operation);
            // This registered control operation must bypass the business semaphore so it
            // also reaches a scheduled collection, which has no WebBridge request ID.
            if (operation is "operations.cancel" or "study.stop") return handler(arguments, ct);
            if (operation == "library.history.get" && !IsTestMode && !IsSimulationInstance)
                return handler(arguments, ct);
            if (TryCollectionControl(operation, arguments, ct, out var collectionControl)) return collectionControl;
            if (TryStartupCollectionAdmission(operation, arguments, out var startupReply)) return Task.FromResult(startupReply);
            var ownsCollection = IsCollectionRequest(operation);
            if (ownsCollection && (_collectionRequestReserved || IsBusy && IsCollectionRequest(CurrentOperation)))
                throw new InvalidOperationException("Une collecte ou sa restauration est déjà en cours. Cette nouvelle demande n’est pas mise en attente.");
            var ownedArguments = arguments.Clone();
            var question = operation is "assistant.ask" or "relais.agent.ask" or "library.relais.ask" or "library.relais.action.prepare";
            if (question && SessionLocked) throw new OperationCanceledException("La session est verrouillée.");
            var lane = LaneOf(operation, ownedArguments); var stops = StopsQuestions(operation, ownedArguments);
            // Stop running and queued inferences before waiting for admission. Collections,
            // model downloads and durable KBZA writes have separate cancellation paths.
            if (stops)
                foreach (var request in _assistantQuestions.ToArray())
                    try { request.Cancel(); }
                    catch (AggregateException) { AppPaths.AppendLog("Un rappel d’annulation de l’assistant a échoué. L’opération demandée continue."); }
            var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            if (TakesTrialPlace(operation)) YieldTrial();
            if (UsesAssistantEngine(operation) || lane == OperationLane.Question) _assistantQuestions.Add(linked);
            if (operation == "library.tickets.total") _ticketCounts.Add(linked);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingExecutions.Add(finished.Task, linked);
            if (ownsCollection) _collectionRequestReserved = true;
            if (operation == "collect.startup") _startupCollectionCancellation = linked;
            return ExecuteRegisteredAsync(operation, handler, ownedArguments, linked, finished, ownsCollection, lane, stops);
        }
    }
    private async Task<object?> ExecuteRegisteredAsync(string operation, Func<JsonElement, CancellationToken, Task<object?>> handler, JsonElement arguments,
        CancellationTokenSource cancellation, TaskCompletionSource finished, bool ownsCollection, OperationLane lane, bool stops)
    {
        var entered = false;
        try
        {
            using var storageScope = _simulationRoot is null ? null : AppPaths.EnterSimulation(_simulationRoot);
            // A GLPI navigation (including an unreachable intranet outside the VPN) must
            // not hold the catalogue hostage. Only these independent, gated operations
            // may proceed. Keep profile, storage, lifecycle and cancellation checks.
            if (_simulation is null && !IsSimulationInstance && operation is
                ("relais.agent.install" or "relais.agent.install.status" or "relais.agent.install.cancel"
                 or "relais.install.plan" or "relais.agent.browser" or "relais.agent.transfer.cancel"))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                CheckOperatorOperation(operation);
                RequireRelaisPreferences();
                using var modelScope = AdministrationCapabilities.Enter(OperatorView().Active);
                EnsureCachedSourceOperationAllowed(operation);
                EnsureSourceOperationAllowed(operation);
                return await handler(arguments, cancellation.Token).ConfigureAwait(false);
            }
            // The page says why nothing happens yet: this operation starts after the answer.
            if (lane == OperationLane.Exclusive && _currentQuestion.Length > 0) Publish("operation.waiting", new { operation });
            await _lanes.EnterAsync(lane, stops, cancellation.Token).ConfigureAwait(false); entered = true;
            // Two operations at once: neither may hold the admission lock during its first synchronous part, which the other or « Annuler »
            // may need. Without a question a short read still ends inside that lock, so that the collection at startup never finds it pending.
            if (lane == OperationLane.Question || lane == OperationLane.Beside && _currentQuestion.Length > 0) await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            // Cancellation may release the preceding operation's lane while it
            // is still cancelling the rest of the queue. Do not start a queued
            // handler until that admission/cancellation pass has finished.
            lock (_executionAdmission)
            {
                if (_disposed) throw new OperationCanceledException(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (lane == OperationLane.Question) _currentQuestion = operation;
                else { _isBusy = true; CurrentOperation = operation; }
            }
            CheckOperatorOperation(operation);
            using var operatorScope = AdministrationCapabilities.Enter(OperatorView().Active);
            Publish("operation.state", new { busy = true, operation });
            if (_simulation is { } simulation && operation is not ("records.test.exit" or "records.test.import" or "records.import" or "records.file.close" or "app.demo"))
            {
                simulation.SessionLocked = SessionLocked; simulation.EditorOpen = EditorOpen;
                return await simulation.ExecuteAsync(operation, arguments, cancellation.Token).ConfigureAwait(false);
            }
            if (operation.StartsWith("admin.", StringComparison.Ordinal)) AdministrationCapabilities.Require();
            if (HistoryNeedsExclusiveAccess(operation)) await StopHistoryAsync().ConfigureAwait(false);
            EnsureCachedSourceOperationAllowed(operation);
            EnsureSourceOperationAllowed(operation);
            if (UsesAssistantEngine(operation) || operation is "relais.documents.process" or "library.index.embed")
                ResumeRelais();
            if (lane != OperationLane.Question) return await handler(arguments, cancellation.Token).ConfigureAwait(false);
            var revision = Revision;
            var answer = await handler(arguments, cancellation.Token).ConfigureAwait(false);
            // An answer that comes too late belongs to the session that was just left or locked.
            cancellation.Token.ThrowIfCancellationRequested();
            return Revision == revision ? answer : throw new OperationCanceledException("La session a changé pendant la question.");
        }
        finally
        {
            try
            {
                if (entered)
                {
                    if (lane == OperationLane.Question) _currentQuestion = "";
                    else { _isBusy = false; CurrentOperation = ""; }
                    try { Publish("operation.state", new { busy = false, operation }); }
                    finally { _lanes.Leave(lane); }
                }
            }
            finally
            {
                lock (_executionAdmission)
                {
                    if (ReferenceEquals(_startupCollectionCancellation, cancellation)) _startupCollectionCancellation = null;
                    if (ownsCollection) _collectionRequestReserved = false;
                    _assistantQuestions.Remove(cancellation); _ticketCounts.Remove(cancellation);
                    _pendingExecutions.Remove(finished.Task); cancellation.Dispose(); finished.TrySetResult();
                }
            }
        }
    }
    private Task<object?> ExecuteWhenIdleAsync(string operation, JsonElement arguments, CancellationToken ct)
    {
        lock (_executionAdmission)
        {
            if (_disposed || _pendingExecutions.Count > 0 || SessionLocked || EditorOpen) return Task.FromResult<object?>(null);
            return ExecuteAsync(operation, arguments, ct);
        }
    }
    private object CancelOperations()
    {
        lock (_executionAdmission)
        {
            var pending = _pendingExecutions.Values.ToArray();
            foreach (var cancellation in pending) cancellation.Cancel();
            return new { cancelled = pending.Length > 0, count = pending.Length };
        }
    }
    private void Register(string operation, Func<JsonElement, CancellationToken, Task<object?>> handler)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(operation, "^[a-z][A-Za-z0-9]*(\\.[A-Za-z][A-Za-z0-9]*)+$") || !_handlers.TryAdd(operation, handler))
            throw new InvalidOperationException("Opération dupliquée ou invalide : " + operation);
    }
    partial void RegisterSimulationIntegrations();
    private void ReplaceSimulationOperation(string operation, Func<JsonElement, CancellationToken, Task<object?>> handler)
    {
        if (!IsSimulationInstance || !_handlers.ContainsKey(operation)) throw new InvalidOperationException("Adaptateur de simulation invalide : " + operation);
        _handlers[operation] = handler;
    }
    private ExtractionResult RequireResult() => Result ?? throw new InvalidOperationException("Chargez un relevé ou la démonstration pour ouvrir cet espace.");
    private void RequireCurrentResult()
    {
        var data = RequireResult();
        if (IsSimulationInstance && !IsHistorical) return;
        if (IsHistorical || IsLocalResult(data) || !data.Provenance.SearchVerified || !data.Provenance.ScopeVerified
            || SourceMappingPolicy.Resolve(data, Settings, false) != SourceMappingTarget.CurrentConfiguration)
            throw new InvalidOperationException("Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.");
    }
    private void SetResult(ExtractionResult data, CityEnrichmentResult? locations = null, SnapshotDocument? historical = null, AppSettings? context = null)
    {
        var previous = Result;
        var sameObservation = ReferenceEquals(previous, data) || locations is not null
            && (ReferenceEquals(locations.Source, previous) || Locations is not null && ReferenceEquals(locations.Source, Locations.Source));
        var nextContext = context?.Copy() ?? (sameObservation ? _resultContext?.Copy() : null) ?? Settings.Copy();
        if (IsLocalResult(data) && _localMappings.Get(data) is null)
        {
            var mapping = locations is not null ? _localMappings.Get(locations.Source) ?? (sameObservation ? _localMappings.Get(previous) : null) ?? nextContext.Dashboard : nextContext.Dashboard;
            _localMappings.Set(data, mapping);
            if (locations is not null && IsLocalResult(locations.Source) && _localMappings.Get(locations.Source) is null) _localMappings.Set(locations.Source, mapping);
        }
        Result = data; Locations = locations; HistoricalDocument = historical;
        _resultContext = nextContext;
        Revision++; InvalidatePreparedActions();
        Publish("session.changed", SessionState());
    }
    private void SaveSettings()
    {
        AppSettings next;
        try { next = StoreSettings(Settings); }
        catch { Settings = _savedSettings.Copy(); throw; }
        ApplySavedSettings(next);
    }
    // A question may read the current settings meanwhile: they are replaced once saved, never changed in place.
    private AppSettings StoreSettings(AppSettings settings)
    {
        DashboardService.ValidateSettings(settings.Dashboard); settings.Queries.Validate(); settings.Cities.Validate();
        var next = settings.Copy();
        if (IsSimulationInstance) RebaseSimulationSettings(next);
        ForgetOtherSource(next);
        next.Save();
        return next;
    }
    private void ApplySavedSettings(AppSettings next)
    {
        var previous = _savedSettings; Settings = next; _savedSettings = next.Copy();
        var sourceChanged = SourceContextSignature(previous) != SourceContextSignature(next);
        if (sourceChanged || SessionConfigurationSignature(previous) != SessionConfigurationSignature(next))
        {
            if (sourceChanged && Result is { } data && !IsHistorical && !IsLocalResult(data))
            { Result = null; Locations = null; _resultContext = null; }
            else if (!IsHistorical && Result is { } current && !IsLocalResult(current))
            {
                if (Locations is { } locations && GeographySignature(previous) != GeographySignature(next)) { Result = locations.Source; Locations = null; }
                _resultContext = next.Copy();
            }
            else if (!IsHistorical && _resultContext is { } local)
            {
                // A local observation keeps the mapping that opened it, and the queries of another
                // source do not reach it. The site reference is shared by every source: a replaced
                // reference reaches it even when the same save also selects another source.
                if (!sourceChanged && JsonSerializer.Serialize(previous.Queries, Json) != JsonSerializer.Serialize(next.Queries, Json)) local.Queries = next.Queries.Copy();
                if (JsonSerializer.Serialize(previous.Cities, Json) != JsonSerializer.Serialize(next.Cities, Json))
                {
                    local.Cities = next.Cities.Copy();
                    if (Locations is { } locations)
                    {
                        if (_localMappings.Get(locations.Data) is { } mapping) _localMappings.Set(locations.Source, mapping);
                        Result = locations.Source; Locations = null;
                    }
                }
            }
            Revision++; InvalidatePreparedActions(); SettingsContextChanged();
            Publish("session.changed", SessionState());
        }
        Publish("settings.changed", new { settings = Settings, revision = Revision });
    }
    private static bool IsLocalResult(ExtractionResult data) => data.Provenance.SourceKind is "demo" or "local" or "file" or "simulation";
    private static string SourceContextSignature(AppSettings settings) => JsonSerializer.Serialize(new
    { url = SnapshotStore.SourceKey(settings.PortalUrl), settings.ActiveSourceId, settings.BrowserChannel, settings.AutoMode }, Json);
    private static string GeographySignature(AppSettings settings) => JsonSerializer.Serialize(new { settings.Cities, settings.Dashboard.ColumnMappings, settings.Dashboard.ValueDictionaries }, Json);
    private static string SessionConfigurationSignature(AppSettings settings) => JsonSerializer.Serialize(new
    {
        rules = SnapshotStore.RulesFingerprint(settings), settings.TicketDetails, settings.Dashboard.PersonalTechnician, settings.Sources,
        settings.TimeoutSeconds, settings.DownloadTimeoutSeconds, settings.ListTimeoutSeconds, settings.DetailTimeoutSeconds, settings.ReconnectAttempts,
        settings.MaxPages, settings.MaxRows, settings.ExpectedTotal, settings.ResumePagination, settings.CheckpointMaximumAgeMinutes,
        settings.MinimumFreeSpaceMb, settings.AutoSaveXlsx, settings.ColumnPreparationMode, settings.ExportFolder, settings.History, settings.Automation,
        settings.ReadySelector, settings.NextSelector, settings.SelectorOrigin, settings.TableSelector, settings.TableHeaderFingerprint, settings.TableFrameOrigin, settings.TableFrameName, settings.TableTargetUrl,
        settings.NativeSelectorOrigin, settings.NativeMenuSelector, settings.NativeFormatSelector, settings.NativeFormatValue, settings.NativeScopeSelector, settings.NativeScopeValue, settings.NativeSubmitSelector
    }, Json);
    partial void InvalidatePreparedActions();
    partial void SettingsContextChanged();
    private static string DataPath(string fixedName)
    {
        if (Path.GetFileName(fixedName) != fixedName || fixedName.Contains(':')) throw new ArgumentException("Nom de donnée locale invalide.", nameof(fixedName));
        return Path.Combine(AppPaths.DataRoot, fixedName);
    }
    private void Publish(string eventName, object? data)
    {
        if (_disposed) return;
#if GLPI_PILOT_RUST
        if (RustDesktop.Call<bool>(new { kind = "publish", role = CurrentAudience, @event = eventName })) _publish(eventName, data);
#else
        if (!ConversationOnly || eventName is "session.changed" or "operation.state" or "relais.agent.progress" or "relais.answer.text" or "assistant.step" or "assistant.view" or "relais.kbza.stored" or "relais.power") _publish(eventName, data);
#endif
        // Tickets came in or changed: the search by meaning follows.
        if (eventName == "library.changed") WakeRelaisIndex();
    }
    private void Log(string message)
    {
        var safe = AppPaths.SafeLog(message); _logs.Enqueue(safe); while (_logs.Count > 500) _logs.TryDequeue(out _);
        AppPaths.AppendLog(safe); Publish("operation.log", new { at = DateTimeOffset.Now, message = safe });
    }
    /// <summary>Which GLPI is open, and whose account the portal was proven for: two fingerprints that the page compares, to show nothing of the one to the other.</summary>
    private string SessionInstallation() { try { return ObjectIdentity.InstallationKey(Settings.PortalUrl); } catch (InvalidDataException) { return ""; } }
    private string SessionAccount() { try { return RelaisMemoryOwner(); } catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return ""; } }
    private object SessionState() => ConversationOnly ? new { profile = OperatorView(), revision = Revision, administration = false, status = "Assistance informatique", installation = SessionInstallation(), account = SessionAccount() }
        : _simulation is { } simulation ? simulation.SessionState() : new
    {
        profile = OperatorView(), revision = Revision, installation = SessionInstallation(), loaded = Result is not null, title = Result?.Title ?? "Aucun relevé chargé",
        rows = Result?.Rows.Count ?? 0, columns = Result?.Headers.Count ?? 0, complete = Result?.Complete ?? false,
        date = Result?.ExtractedAt, historical = IsHistorical, demo = Result?.Provenance.SourceKind == "demo", demoSimulation = IsSimulationInstance && _simulationLiveData?.Provenance.SourceKind == "demo",
        testMode = IsTestMode, testFileName = _localFileTest?.FileName ?? "", testCanRestore = _localFileTest?.Previous is not null,
        simulation = IsTestMode, fileSource = IsFileSource, administration = OperatorView().Active == "admin",
        // La page des réglages ne propose que les navigateurs que ce pack peut réellement lancer.
        browserChannels = BrowserChannels.Supported.Where(BrowserChannels.IsAvailable).ToArray(),
        cachedSource = IsCachedSource, cachedSavedAt = IsCachedSource ? _activeCachedEntry?.SavedAt : null, cachedRecovered = IsCachedSource && _cachedRecovered,
        cacheError = IsTestMode ? "" : _cacheError,
        fileName = IsFileSource ? _fileSource?.FileName ?? Result?.Provenance.OriginalFileName ?? "" : "",
        fileReadComplete = IsFileSource && FileSourceReadComplete, fileSourceRows = IsFileSource ? Result?.Quality?.SourceRows : null,
        fileMissingFormulaValues = IsFileSource ? Result?.Quality?.UncachedFormulaCount ?? 0 : 0,
        fileCanRestore = IsFileSource && _fileSource?.Previous is not null,
        capabilities = new { ticketDetails = !IsFileSource, ticketDetailsReason = IsFileSource ? FileSourceDetailReason : IsCachedSource ? "Les contenus déjà conservés sont consultables hors connexion ; leur état actuel dans GLPI n’est pas vérifié." : "", automaticCollection = !IsFileSource && !IsCachedSource },
        testSourceRows = _localFileTest?.SourceRows, testFileReadComplete = _localFileTest?.FileReadComplete ?? false,
        testMissingFormulaValues = _localFileTest?.MissingFormulaValues ?? 0,
        status = Result?.Status ?? "Configurez une source ou explorez la démonstration.", warnings = Result?.Warnings,
        source = Result is null ? "" : AppPaths.SafeUrl(Result.SourceUrl), provenance = Result?.Provenance,
        quality = Result?.Quality, expectedTotal = Result?.ExpectedTotal
    };
    private static string Text(JsonElement args, string name, int max = 8192, string fallback = "")
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return fallback;
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > max) throw new InvalidDataException("Champ texte invalide : " + name);
        return value.GetString()!;
    }
    private static int Number(JsonElement args, string name, int fallback = 0, int min = 0, int max = 1000000)
    {
        if (!args.TryGetProperty(name, out var value)) return fallback;
        if (!value.TryGetInt32(out var number) || number < min || number > max) throw new InvalidDataException("Valeur numérique hors limites : " + name);
        return number;
    }
    private static bool Flag(JsonElement args, string name, bool fallback = false)
    {
        if (!args.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException("Choix invalide : " + name);
        return value.GetBoolean();
    }
    private static T Read<T>(JsonElement args) => args.Deserialize<T>(Json) ?? throw new InvalidDataException("Données absentes ou illisibles.");
    private void CheckRevision(JsonElement args)
    {
        if (!args.TryGetProperty("revision", out var value) || !value.TryGetInt64(out var revision) || revision != Revision)
            throw new InvalidOperationException("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
    }
    public ValueTask DisposeAsync()
    {
        lock (_executionAdmission)
        {
            if (_disposeTask is not null) return new(_disposeTask);
            ClearRelaisFiles();
            _disposed = true;
            // Stop admitting work immediately. Never invoke native cancellation callbacks
            // or wait for a worker while holding the admission lock it needs on exit.
            var pending = _pendingExecutions.Keys.ToArray();
            _disposeTask = Task.Run(() => DrainAndDisposeAsync(pending));
            return new(_disposeTask);
        }
    }
    private async Task DrainAndDisposeAsync(Task[] pending)
    {
        var steps = new ShutdownSteps();
        steps.Run(_lifetime.Cancel);
        steps.Run(Jobs.Dispose);
        // Receipts, partial reads and local saves finish their cancellation paths before
        // the authenticated browser and session resources are disposed.
        await steps.WaitAsync(() => Task.WhenAll(pending)).ConfigureAwait(false);
        await steps.WaitAsync(StopTrialAsync).ConfigureAwait(false);
        if (_relaisJournal is { } journal) await steps.WaitAsync(journal.DrainAsync).ConfigureAwait(false);
        RelaisVectorIndex? index;
        lock (_relaisBackground) index = _relaisIndex;
        if (index is not null) steps.Run(index.Close);
        await steps.WaitAsync(StopDocumentJobAsync).ConfigureAwait(false);
        await steps.WaitAsync(StopStudyAsync).ConfigureAwait(false);
        await steps.WaitAsync(StopTicketSearchIndexAsync).ConfigureAwait(false);
        await ReleaseEnginesAsync(steps, closing: true).ConfigureAwait(false);
        // The cancelled model download keeps its resumable partial file. Wait for it to release that file.
        Task? relaisInstall;
        lock (_relaisInstallGate) relaisInstall = _relaisInstall?.Completion;
        if (relaisInstall is not null) await steps.WaitAsync(() => relaisInstall).ConfigureAwait(false);
        try
        {
            if (_simulation is { } simulation)
            {
                await steps.WaitAsync(() => simulation.DisposeAsync().AsTask()).ConfigureAwait(false);
                _simulation = null;
                steps.Run(ReleaseSimulationRelaisPause);
            }
            using var storageScope = _simulationRoot is null ? null : AppPaths.EnterSimulation(_simulationRoot);
            try { ClearLibraryBootstrapPreview(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            steps.Run(() => _sleepingTitles?.Dispose());
            steps.Run(() => _sleepingVectors?.Dispose());
            await steps.WaitAsync(() => Browser.DisposeAsync().AsTask()).ConfigureAwait(false);
        }
        finally
        {
            if (!IsSimulationInstance) NotificationPolicy.CanNotify = () => true;
            else steps.Run(() => DeleteSimulationFolder(_simulationRoot!));
            _relaisBackgroundLifetime.Dispose(); _lifetime.Dispose(); _relaisModelPublication.Dispose();
        }
        steps.Check();
    }
}
