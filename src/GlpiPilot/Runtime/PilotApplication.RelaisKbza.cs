using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private RelaisKbza? _relaisKbza;
    private RelaisKbza? RelaisKbzaTest { get; set; }
    private RelaisKbza Kbza => RelaisKbzaTest ?? (_relaisKbza ??= new(Path.Combine(AppContext.BaseDirectory, "wad", "components", "kbza"), DataPath("kbza")));
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _kbzaProjections = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _kbzaWorkers = [];
    private const string KbzaSleepingMessage = "KBZA est en veille. La prochaine question réactivera la mémoire selon vos réglages.";
    private readonly AsyncLocal<List<KbzaSource>?> _kbzaObserved = new();
    private readonly object _kbzaPreparationGate = new();
    private Task? _kbzaPreparation;
    private string _kbzaPreparationError = "";
    private string _kbzaPreparationState = "idle";
    private string _kbzaPreparationErrorType = "";
    private string _kbzaPreparationNotificationErrorType = "";
    private bool KbzaPreparing => _kbzaPreparation is { IsCompleted: false };
    private bool KbzaSimulation => (IsTestMode || IsSimulationInstance) && RelaisKbzaTest is null;
    // Checks replace only the score provider, without loading any weights of the pack.
    private Func<string, IReadOnlyList<string>, CancellationToken, bool, Task<float[]?>>? RelaisTestRanking { get; set; }
    private static readonly TimeSpan KbzaRankingLimit = TimeSpan.FromMinutes(2);
    // Non-interactive checks and background work retain their bounded retrieval budgets.
    private static readonly TimeSpan RelaisAnswerRankLimit = TimeSpan.FromSeconds(30);

    private object KbzaPreparationDiagnostic()
    {
        // Inspect only the in-memory bootstrap snapshot and file existence.
        // This path neither starts preparation nor opens the private journal.
        var component = Kbza;
        lock (_kbzaPreparationGate)
            return new
            {
                taskState = _kbzaPreparationState,
                taskStatus = _kbzaPreparation?.Status.ToString() ?? "NotStarted",
                runtimeReady = component.RuntimeReady,
                errorType = _kbzaPreparationErrorType,
                notificationErrorType = _kbzaPreparationNotificationErrorType,
                preparation = component.Preparation
            };
    }

    private bool KbzaReadyForUse()
    {
        if (_disposed || RelaisSleeping || KbzaSimulation) return false;
        if (!Kbza.Installed) return false;
        if (Kbza.RuntimeReady) return true;
        // Capture this run's token before queuing. A late start must never inherit the next question's token.
        var background = RelaisBackgroundToken;
        lock (_kbzaPreparationGate)
        {
            if (background.IsCancellationRequested || _disposed) return false;
            if (_kbzaPreparation is null)
            {
                _kbzaPreparationState = "queued";
                _kbzaPreparation = Task.Run(async () =>
                {
                    var ready = false;
                    lock (_kbzaPreparationGate) _kbzaPreparationState = "running";
                    try
                    {
                        // A first status also creates the empty ticket database. The
                        // delayed BGE index can therefore prepare built-in sheets
                        // while this private runtime is still being copied. Give
                        // bootstrap the same background pause as an active question;
                        // every completion path releases it and resumes wanted work.
                        background.ThrowIfCancellationRequested();
                        using (QuietRelais())
                            await Kbza.PrepareRuntimeAsync(background).ConfigureAwait(false);
                        ready = true;
                        lock (_kbzaPreparationGate) _kbzaPreparationState = "ready";
                    }
                    catch (Exception error)
                    {
                        // Background failures must become terminal even when a
                        // new exception type is not part of the recall filter.
                        // Do not expose exception messages, paths or source text.
                        lock (_kbzaPreparationGate)
                        {
                            _kbzaPreparationState = background.IsCancellationRequested || error is OperationCanceledException ? "cancelled" : error is TimeoutException ? "timeout" : "failed";
                            _kbzaPreparationErrorType = error.GetType().Name;
                            _kbzaPreparationError = error is OperationCanceledException ? "La préparation de KBZA a été arrêtée."
                                : error is TimeoutException ? "La préparation privée de KBZA a atteint son délai. Les conversations existantes sont conservées."
                                : "La préparation privée de KBZA a échoué. Vous pouvez réessayer depuis l’Assistant.";
                        }
                    }
                    if (!_disposed && !background.IsCancellationRequested && !RelaisSleeping)
                        try { Publish("relais.kbza.ready", new { ready, message = _kbzaPreparationError }); }
                        catch (Exception error)
                        {
                            // A notification failure is distinct from a failed
                            // bootstrap and must not hide either observed state.
                            lock (_kbzaPreparationGate) _kbzaPreparationNotificationErrorType = error.GetType().Name;
                        }
                });
            }
        }
        return false;
    }
    // The Windows bootstrap belongs to the application. Cancelling one question
    // releases its waiter without cancelling preparation for the other windows.
    private async Task<bool> WaitForKbzaAsync(string requestId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SessionLocked) throw new RelaisScopeChangedException("La session est verrouillée.");
        if (KbzaReadyForUse()) return true;
        if (RelaisSleeping || KbzaSimulation || !Kbza.Installed) return false;
        Task? preparation;
        lock (_kbzaPreparationGate) preparation = _kbzaPreparation;
        if (preparation is null) return false;
        if (!preparation.IsCompleted)
        {
            const string label = "Préparation du moteur privé KBZA avant la recherche de souvenirs…";
            ReportRelaisComponent("kbza", "working", label);
            if (requestId.Length > 0) Publish("relais.agent.progress", new { requestId, tool = "stage", label });
        }
        await preparation.WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Bootstrap catches failures for the status page. Completion is not proof of readiness.
        return !_disposed && !RelaisSleeping && !KbzaSimulation && Kbza.Installed && Kbza.RuntimeReady;
    }

    // Run before the turn stopwatch and history window, including on first use.
    private async Task PrepareKbzaForChatAsync(JsonElement args, CancellationToken ct)
    {
        if (!RecallRequested(args) || KbzaSimulation) return;
        if (SessionLocked) throw new RelaisScopeChangedException("La session est verrouillée.");
        var revision = Revision;
        var space = RelaisMemorySpace();
        await WaitForKbzaAsync(Text(args, "requestId", 80), ct).ConfigureAwait(false);
        if (SessionLocked || revision != Revision || space != RelaisMemorySpace())
            throw new RelaisScopeChangedException("La session ou les droits ont changé pendant la préparation de KBZA.");
    }

    private sealed record KbzaSource(string Key, string Ticket, string Document, string Conversation = "",
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Help = null);
    private static KbzaSource KbzaDependency(RelaisConversationSource source) => KbzaReference(source.ConversationId,
        source.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal) ? source.Key[RelaisConversationSource.Prefix.Length..] : "",
        source.Revision, source.Hash, source.RevisionGraph) with { Key = source.Key };
    // Written one way only: a message both recalled and continued is one dependency, and the journal checks it once.
    private static KbzaSource KbzaReference(string conversation, string id, string revision, string sha256, string graph) =>
        new(RelaisConversationSource.Prefix + id, "", "", JsonSerializer.Serialize(new { conversation, id, revision, sha256, graph }));

    private void ResetKbzaPreparationLocked()
    {
        _kbzaPreparation = null; _kbzaPreparationError = ""; _kbzaPreparationState = "idle";
        _kbzaPreparationErrorType = ""; _kbzaPreparationNotificationErrorType = "";
    }

    private object SleepingKbzaStatus() => new
    {
        installed = Kbza.Installed, available = false, working = false, state = "sleeping", spaces = Array.Empty<string>(),
        message = KbzaSleepingMessage, diagnostic = KbzaPreparationDiagnostic(), upstreamCommit = RelaisKbza.UpstreamCommit
    };

    private void RegisterRelaisKbzaOperations()
    {
        Register("relais.kbza.status", async (args, ct) =>
        {
            RequireRelaisMemory(args);
            if (Flag(args, "diagnostic"))
                return new { installed = Kbza.Installed, available = false, state = "diagnostic", simulation = KbzaSimulation,
                    diagnostic = KbzaPreparationDiagnostic(), upstreamCommit = RelaisKbza.UpstreamCommit };
            if (KbzaSimulation) return new { installed = Kbza.Installed, available = false, state = "simulation", spaces = Array.Empty<string>(),
                message = "La démonstration ne prépare ni ne consulte la mémoire réelle du poste. Revenez aux données réelles pour utiliser KBZA.", upstreamCommit = RelaisKbza.UpstreamCommit };
            if (RelaisSleeping) return SleepingKbzaStatus();
            if (Flag(args, "retry") && !Kbza.RuntimeReady)
                lock (_kbzaPreparationGate)
                    if (_kbzaPreparation is { IsCompleted: true }) ResetKbzaPreparationLocked();
            var spaces = RelaisPublic ? [] : (await RelaisInstallationsAsync(ct).ConfigureAwait(false)).Prepend(RelaisKbzaScope.LocalInstallation).Distinct().ToArray();
            if (RelaisSleeping) return SleepingKbzaStatus();
            if (!Kbza.Installed) return new { installed = false, available = false, state = "not_installed", spaces,
                message = "Le noyau KBZA complet et son runtime ne sont pas présents dans ce pack.", diagnostic = KbzaPreparationDiagnostic(), upstreamCommit = RelaisKbza.UpstreamCommit };
            if (!KbzaReadyForUse()) return new { installed = true, available = false, state = KbzaPreparing ? "preparing" : "runtime_unavailable", spaces,
                message = KbzaPreparing ? "KBZA prépare son moteur privé pour ce compte Windows. Le modèle attendra la fin de la préparation et la vérification du rappel."
                    : _kbzaPreparationError, diagnostic = KbzaPreparationDiagnostic(), upstreamCommit = RelaisKbza.UpstreamCommit };
            var scope = await KbzaScopeAsync(args, ct).ConfigureAwait(false);
            try
            {
                using var poll = CancellationTokenSource.CreateLinkedTokenSource(ct, RelaisBackgroundToken);
                var status = await KbzaCallAsync(scope, "glpi-status", new { }, KbzaLive(args), new("", ""), poll.Token, rerank: Flag(args, "rerank")).ConfigureAwait(false);
                if (RelaisSleeping) return SleepingKbzaStatus();
                status["installed"] = true; status["available"] = status["erasurePending"]?.GetValue<bool>() != true;
                status["installation"] = scope.Public ? "GLPI" : scope.Installation;
                status["spaces"] = JsonSerializer.SerializeToNode(spaces, RelaisJson);
                status["working"] = _kbzaProjections.ContainsKey(scope.Id);
                status["diagnostic"] = JsonSerializer.SerializeToNode(KbzaPreparationDiagnostic(), RelaisJson);
                return (object)status;
            }
            catch (Exception error) when (RelaisSleeping && !ct.IsCancellationRequested &&
                (RelaisRecall.Unreadable(error) || error is OperationCanceledException or TimeoutException))
            { return SleepingKbzaStatus(); }
            catch (Exception error) when (RelaisRecall.Unreadable(error) || error is TimeoutException)
            { ct.ThrowIfCancellationRequested(); return new { installed = true, available = false, state = "runtime_unavailable", spaces, message = error.Message,
                diagnostic = KbzaPreparationDiagnostic(), upstreamCommit = RelaisKbza.UpstreamCommit }; }
        });
        Register("relais.kbza.operation", async (args, ct) =>
        {
            RequireRelaisMemory(args);
            if (KbzaSimulation) throw new InvalidOperationException("La mémoire réelle du poste n’est pas utilisée dans la démonstration.");
            if (RelaisSleeping) throw new InvalidOperationException(KbzaSleepingMessage);
            if (!KbzaReadyForUse()) throw new InvalidOperationException(KbzaPreparing ? "KBZA prépare son moteur privé. L’historique sera disponible après cette préparation." : "KBZA n’est pas disponible. " + _kbzaPreparationError);
            var scope = await KbzaScopeAsync(args, ct).ConfigureAwait(false);
            var action = Text(args, "action", 80);
            if (action is "glpi-capture" or "append" or "propose") throw new InvalidOperationException("Seule une conversation terminée peut être enregistrée comme échange GLPI.");
            if (action is "glpi-correct" or "glpi-conversation-rename" or "glpi-conversation-delete" or "glpi-rebuild" or "glpi-purge-derived" or "recovery-backup"
                || action.EndsWith("-apply", StringComparison.Ordinal) || action.EndsWith("-propose", StringComparison.Ordinal)
                || action is "engine-run" or "learn-run") RequireRelaisMemory(args, confirmed: true);
            var payload = args.TryGetProperty("arguments", out var supplied) && supplied.ValueKind == JsonValueKind.Object ? supplied.Clone()
                : JsonSerializer.SerializeToElement(new { });
            if (action == "glpi-correct" && RelaisMemorySecrets.Found(Text(payload, "text", 128 * 1024)) is not null)
                throw new InvalidOperationException("Cette correction contient un secret et ne peut pas être conservée.");
            var result = await KbzaCallAsync(scope, action, payload, KbzaLive(args), new(Text(args, "conversationId", 64), ""), ct, rerank: Flag(args, "rerank")).ConfigureAwait(false);
            if (action is "glpi-space-clear-plan" or "glpi-space-clear-apply")
            {
                result["audience"] = scope.Public ? "user" : "technical";
                var installationLabel = scope.Public ? "Portail GLPI de l’identité connectée"
                    : scope.Installation == RelaisKbzaScope.LocalInstallation ? "Documents et conversations de ce poste" : scope.Installation;
                result["installationLabel"] = installationLabel;
                result["scopeLabel"] = (scope.Public ? "Utilisateur · " : "Technicien · ") + installationLabel;
            }
            if (action is "consolidation-apply" or "learn-run" or "glpi-correct") QueueKbzaProjection(scope, KbzaLive(args));
            return result;
        });
    }

    private bool KbzaLive(JsonElement args) => RelaisPublic || Text(args, "source", 10) == "live";
    private async Task<RelaisKbzaScope> KbzaScopeAsync(JsonElement args, CancellationToken ct)
    {
        var live = KbzaLive(args);
        var installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false);
        if (live && Text(args, "installation", 3000) is { Length: > 0 } told
            && told != installation && told != ObjectIdentity.InstallationKey(Settings.PortalUrl))
            throw new InvalidOperationException("Cette mémoire appartient à une autre installation que la session GLPI ouverte.");
        return RelaisKbzaScope.Of(installation, RelaisPublic, RelaisMemoryOwner());
    }

    private bool KbzaEmbeddings => RelaisTestVectors is not null || RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory) is { Installed: true, EngineInstalled: true };

    private bool KbzaRerankEnabled(bool requested) => requested && RelaisRankingIssue() is null;

    // OpenCode owns the chat model only. RankAsync and VectorsAsync can use their own smaller contexts
    // without taking that model back. The resident still serializes access and checks memory under its gate.
    private string? RelaisRankingIssue()
    {
        if (RelaisLocalModel.ShortProcessOnly) return "Le mode sans moteur résident ne permet pas le reclassement.";
        if (RelaisLocalModel.PackWrites > 0) return "Le moteur est réservé à la mise à jour des modèles.";
        if (RelaisLocalModel.ResidentStops >= RelaisLocalModel.ResidentStopLimit)
            return "Le moteur résident est suspendu après plusieurs arrêts.";
        if (RelaisTestRanking is not null) return null;
        if (KbzaSimulation) return "Le reclassement est désactivé en simulation.";
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return "Le reclassement nécessite la version Windows x64.";
        var root = RelaisModelCatalog.PackDirectory;
        var bin = Path.GetDirectoryName(RelaisModelCatalog.ExecutablePath(root))!;
        if (!File.Exists(RelaisModelCatalog.ExecutablePath(root)) || !File.Exists(Path.Combine(bin, "llama.dll")) || !File.Exists(Path.Combine(bin, "ggml.dll")))
            return "Le moteur local est incomplet. Vérifiez le dossier wad.";
        if (RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) is null)
            return "Le fichier du reclasseur est absent ou invalide. Vérifiez-le dans Réglages → Assistant.";
        return null;
    }

    private RelaisConversationArchive? KbzaArchive(JsonElement args, string where)
    {
        if (!RecallRequested(args) || SessionLocked || !KbzaReadyForUse()) return null;
        var saved = args.Clone();
        var expectedSpace = RelaisMemorySpace();
        var revision = Revision;
        var live = where is "live" or "user";
        var sight = new RelaisSight(Text(args, "conversationId", 64), Text(args, "requestId", 80));
        async Task<RelaisKbzaScope> Scope(CancellationToken ct)
        {
            if (SessionLocked || RelaisMemorySpace() != expectedSpace || Revision != revision)
                throw new InvalidOperationException("L’identité ou les droits de cet historique ont changé.");
            return RelaisKbzaScope.Of(await RelaisMemoryInstallationAsync(saved, live, ct).ConfigureAwait(false), RelaisPublic, RelaisMemoryOwner());
        }
        IReadOnlyList<RelaisConversationSource> Sources(JsonObject value)
        {
            var result = new List<RelaisConversationSource>();
            foreach (var item in value["matches"]?.AsArray() ?? [])
            {
                if (item is not JsonObject row || row["reference"] is not JsonObject reference) continue;
                var id = row["message"]?.GetValue<string>() ?? "";
                var words = row["excerpt"]?.GetValue<string>() ?? "";
                if (id.Length == 0 || words.Length == 0) continue;
                result.Add(new(RelaisConversationSource.Prefix + id, row["conversation"]?.GetValue<string>() ?? "",
                    row["title"]?.GetValue<string>() ?? "Conversation conservée", row["role"]?.GetValue<string>() ?? "user",
                    DateTimeOffset.TryParse(row["at"]?.GetValue<string>(), out var at) ? at : DateTimeOffset.UnixEpoch,
                    words, reference["revision"]?.GetValue<string>() ?? "", reference["sha256"]?.GetValue<string>() ?? "")
                    { CorrectionNotice = row["correctionNotice"]?.GetValue<string>() ?? "", RevisionGraph = row["revisionGraph"]?.GetValue<string>() ?? "" });
            }
            _kbzaObserved.Value?.AddRange(result.Select(KbzaDependency));
            ReportRelaisComponent("kbza", result.Count > 0 ? "used" : "skipped", result.Count > 0 ? result.Count + " passages datés retrouvés dans les conversations autorisées." : "Aucun passage correspondant dans la mémoire accessible.");
            return result;
        }
        return new(async (query, ct) => Sources(await KbzaCallAsync(await Scope(ct).ConfigureAwait(false), "glpi-conversation-search", new { query, limit = 12 }, live, sight, ct, rerank: RelaisTurnFacts.Current?.Measuring != true || Flag(saved, "rerank")).ConfigureAwait(false)),
            async (anchor, ct) =>
            {
                if (!anchor.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Choisissez un passage retrouvé dans l’historique.");
                return Sources(await KbzaCallAsync(await Scope(ct).ConfigureAwait(false), "glpi-conversation-window",
                    new { @event = anchor[RelaisConversationSource.Prefix.Length..] }, live, sight, ct).ConfigureAwait(false));
            }, async (sources, ct) =>
            {
                if (sources.Count > 40 || sources.Any(item => !item.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal))) return false;
                var current = await KbzaCallAsync(await Scope(ct).ConfigureAwait(false), "glpi-conversation-current", new {
                    references = sources.Select(item => new { conversation = item.ConversationId, id = item.Key[RelaisConversationSource.Prefix.Length..], revision = item.Revision, sha256 = item.Hash, graph = item.RevisionGraph }) }, live, sight, ct).ConfigureAwait(false);
                return current["current"]?.GetValue<bool>() == true;
            });
    }

    private async Task<RelaisThread?> KbzaHistoryThreadAsync(JsonElement args, bool live, CancellationToken ct)
    {
        var id = Text(args, "historyConversationId", 128);
        if (id.Length == 0 || !RecallRequested(args) || !Flag(args, "history", true) ||
            SessionLocked || !KbzaReadyForUse()) return null;
        if (_kbzaUnread.TryGetValue(id, out var given) && DateTimeOffset.UtcNow - given < RelaisMemoryThresholds.ConversationPause) throw new KbzaUnreadException();
        var scope = RelaisKbzaScope.Of(await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), RelaisPublic, RelaisMemoryOwner());
        var result = await KbzaCallAsync(scope, "glpi-conversation-window", new { conversation = id }, live,
            new(Text(args, "conversationId", 64), Text(args, "requestId", 80)), ct).ConfigureAwait(false);
        // The last exchanges rest on the most tickets: without them, an older one would pass for the one that is continued.
        if (result["unverified"]?.GetValue<bool>() == true) { _kbzaUnread[id] = DateTimeOffset.UtcNow; throw new KbzaUnreadException(); }
        var messages = (result["matches"]?.AsArray() ?? []).OfType<JsonObject>().ToList();
        static bool By(JsonObject row, string role) => row["role"]?.GetValue<string>() == role;
        static string Words(JsonObject? row) => row?["excerpt"]?.GetValue<string>() ?? "";
        var user = messages.LastOrDefault(row => By(row, "user"));
        if (user is null) return null;
        var assistant = messages.Skip(messages.IndexOf(user) + 1).FirstOrDefault(row => By(row, "assistant"));
        var (question, answer) = (Words(user), Words(assistant));
        // A conversation reopened over the kept tickets: « ça n’a pas suffi » is about the breakdown reported before it, and the tickets which
        // answered it are not proposed again. A live conversation only takes the words of its own session.
        var opened = live ? user : messages.LastOrDefault(row => By(row, "user") && !LiveRetryFeedback(Words(row)) && RelaisMessage.Alone(Words(row)) is null) ?? user;
        List<string> told = live ? [] : messages.Skip(messages.IndexOf(opened) + 1).Where(row => By(row, "assistant")).SelectMany(KbzaToldTickets)
            .Distinct(StringComparer.Ordinal).TakeLast(RelaisThread.Keys).ToList();
        var sources = messages.Select(row => new RelaisConversationSource(RelaisConversationSource.Prefix + (row["message"]?.GetValue<string>() ?? ""),
            row["conversation"]?.GetValue<string>() ?? id, row["title"]?.GetValue<string>() ?? "Conversation conservée", row["role"]?.GetValue<string>() ?? "user",
            DateTimeOffset.TryParse(row["at"]?.GetValue<string>(), out var at) ? at : DateTimeOffset.UnixEpoch, row["excerpt"]?.GetValue<string>() ?? "",
            row["reference"]?["revision"]?.GetValue<string>() ?? "", row["reference"]?["sha256"]?.GetValue<string>() ?? "")
            { RevisionGraph = row["revisionGraph"]?.GetValue<string>() ?? "", CorrectionNotice = row["correctionNotice"]?.GetValue<string>() ?? "" }).ToList();
        // The journal lists among the sources of a message all those that it follows from, near or far.
        var before = messages.SelectMany(row => (row["sources"]?.AsArray() ?? []).OfType<JsonObject>()).Select(source => (Key: source["key"]?.GetValue<string>() ?? "", Source: source))
            .Where(item => item.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal)).DistinctBy(item => item.Key, StringComparer.Ordinal).ToList();
        var followed = before.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var exchanges = before.Where(item => KbzaConversationOf(item.Source) == id).Select(item => item.Key).Concat(sources.Select(source => source.Key))
            .Select(RelaisConversationSource.Exchange).Distinct(StringComparer.Ordinal).Count();
        return new(RelaisVectors.Cut(user["title"]?.GetValue<string>() ?? "Conversation conservée", RelaisThread.SubjectCharacters),
            RelaisVectors.Cut(question, RelaisThread.QuestionCharacters), RelaisVectors.Cut(answer, RelaisThread.AnswerCharacters), [], told)
            { Root = RelaisVectors.Cut(Words(opened), RelaisThread.QuestionCharacters), ConversationSources = sources, Followed = followed, Exchanges = exchanges,
                Withheld = (result["withheld"]?.GetValue<int>() ?? 0) > 0 };
    }

    private static string KbzaConversationOf(JsonObject source)
    {
        try { return (JsonNode.Parse(source["conversation"]?.GetValue<string>() ?? "{}") as JsonObject)?["conversation"]?.GetValue<string>() ?? ""; }
        catch (JsonException) { return ""; }
    }

    // The tickets that an archived answer told: those that its text numbers among its cards, or all those it rests on when it numbers none.
    private static IEnumerable<string> KbzaToldTickets(JsonObject row)
    {
        var keys = (row["sources"]?.AsArray() ?? []).OfType<JsonObject>().Select(source => source["ticket"]?.GetValue<string>() ?? "")
            .Where(key => key.Length > 0 && RelaisAnswer.IsTicket(key)).Distinct(StringComparer.Ordinal).ToList();
        var text = row["excerpt"]?.GetValue<string>() ?? "";
        var cards = Regex.Matches(text, @"^Ticket #(?<id>\d{1,12}) · ", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        if (cards.Count == 0 || cards.Count != keys.Count) return keys;
        var numbers = Regex.Matches(text[..cards[0].Index], @"\[(?<n>\d{1,2})\]", RegexOptions.CultureInvariant).Select(m => m.Groups["n"].Value).ToHashSet(StringComparer.Ordinal);
        var told = cards.Where((_, i) => numbers.Contains((i + 1).ToString(CultureInfo.InvariantCulture)))
            .SelectMany(card => keys.Where(key => key.EndsWith(":ticket:" + card.Groups["id"].Value, StringComparison.OrdinalIgnoreCase))).ToList();
        return told.Count > 0 ? told : keys;
    }

    private async Task<JsonObject> KbzaCallAsync(RelaisKbzaScope scope, string action, object args, bool live, RelaisSight sight, CancellationToken ct, bool background = false, bool rerank = false,
        KbzaSolutionMatches? solutions = null)
    {
        ct.ThrowIfCancellationRequested();
        using var active = EnterKbzaCall();
        var expectedSpace = RelaisMemorySpace();
        var revision = Revision;
        void Current()
        {
            if (SessionLocked || RelaisMemorySpace() != expectedSpace || Revision != revision)
                throw new InvalidOperationException("L’identité ou les droits ont changé pendant l’accès à la mémoire.");
        }
        Current();
        // History browsing can request BGE too, outside an active chat. Give
        // every foreground journal call priority over the normal index and
        // document work; nested chat pauses remain held by their own owners.
        // A background projection must never pause the work it belongs to.
        using var quiet = background ? null : QuietRelais();
        var ranking = KbzaRerankEnabled(rerank);
        // Keep the bridge alive long enough to receive a ranking refusal and
        // return its fusion order. The caller's cancellation still takes priority.
        var deadline = (background ? TimeSpan.FromSeconds(45) : TimeSpan.FromSeconds(20)) + (ranking ? KbzaRankingLimit : TimeSpan.Zero);
        // Expand only from the active, user-approved vocabulary in this installation. Never accept aliases from the page.
        IReadOnlyList<(string From, string To)> aliases = [];
        var question = "";
        if (action is "glpi-recall" or "glpi-conversation-search")
        {
            var payload = JsonSerializer.SerializeToNode(args, RelaisJson) as JsonObject;
            if (payload?.Remove("aliases") == true) args = payload;
            question = payload?["query"]?.GetValue<string>() ?? "";
            if (question.Length is > 0 and <= 2000 && payload is not null && RelaisMemory.Available)
            {
                if (_relaisRecall.Value?.Aliases(question, scope) is { } known) aliases = known;
                else
                {
                    var local = new RelaisRecall(RelaisMemory)
                    {
                        Owner = scope.Owner, Omitted = _relaisRecall.Value?.Omitted ?? "",
                        Sees = live ? (item, token) => SeesRelaisTicketAsync(item, sight, token) : SeesKeptTicketAsync
                    };
                    await local.OpenAsync(scope.Installation, scope.Public, question, ct).ConfigureAwait(false);
                    aliases = local.Aliases(question, scope) ?? [];
                }
                if (aliases.Count > 0)
                {
                    payload["aliases"] = JsonSerializer.SerializeToNode(aliases.Select(pair => pair.To).Distinct().ToArray());
                    args = payload;
                }
                Current();
            }
        }
        // What follows from one given conversation is asked for several times in a call, and several messages rest on the same tickets. A recall
        // goes through unrelated conversations: it keeps its few checks, and looks its solutions up again each time the journal asks.
        KbzaLookup? lookup = action is "glpi-capture" or "glpi-conversation-window" or "glpi-conversation-read" or "glpi-conversation-current"
            ? new(_kbzaTickets.Value ?? new()) : null;
        Task<JsonObject> Ask() => Kbza.CallAsync(scope, action, args, KbzaEmbeddings, async (name, payload, step) =>
        {
            Current();
            if (name == "rerank") return await KbzaRankAsync(payload, ranking, background, Current, step).ConfigureAwait(false);
            if (name == "embed")
            {
                if (Text(payload, "profile", 100) != RelaisKbza.VectorProfile || !payload.TryGetProperty("texts", out var texts)
                    || texts.ValueKind != JsonValueKind.Array || texts.GetArrayLength() is 0 or > 32) throw new InvalidDataException("Lot BGE KBZA invalide.");
                var values = texts.EnumerateArray().Select(value => value.GetString() ?? "").ToArray();
                if (values.Sum(value => value.Length) > 256 * 1024) throw new InvalidDataException("Lot BGE KBZA trop volumineux.");
                var meaning = background ? null : RelaisMeaningForTurn;
                if (meaning?.QuestionVector(values) is { Length: 1024 } cached)
                    return new { profile = RelaisKbza.VectorProfile, vectors = new[] { Convert.ToBase64String(cached) } };
                meaning?.Starting();
                try
                {
                    var vectors = RelaisTestVectors is { } test ? await test(values, step).ConfigureAwait(false)
                        : await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, values, step, background).ConfigureAwait(false);
                    Current();
                    if (vectors is null || vectors.Length != values.Length || vectors.Any(vector => vector is not { Length: 1024 } || vector.All(value => value == 0)))
                        throw new InvalidDataException("BGE n’a pas confirmé les vecteurs de la mémoire.");
                    meaning?.Prepared(values.Length);
                    return new { profile = RelaisKbza.VectorProfile, vectors = vectors.Select(Convert.ToBase64String).ToArray() };
                }
                catch
                {
                    meaning?.Unavailable("La préparation BGE de la mémoire n’a pas été confirmée.", pending: true);
                    throw;
                }
            }
            if (name == "visible")
            {
                if (!payload.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() > 50)
                    throw new InvalidDataException("Rappel KBZA invalide.");
                var identity = scope.Public ? Browser.RequireRelaisSupportIdentity(Settings) : "";
                if (scope.Public && (!live || !ConversationOnly || scope.Owner != RelaisMemoryRules.Fingerprint(identity)))
                    throw new RelaisScopeChangedException("L’identité de cette conversation n’est plus celle du portail ouvert.");
                // A single window may repeat the same receipt on the question, the reply and their descendants. Only this callback
                // shares exact validated receipts; a later callback, search or turn must re-read publication and passage again.
                var helpSeen = new Dictionary<string, bool>(StringComparer.Ordinal);
                var solved = lookup ?? new(null);
                var visible = new List<string>();
                foreach (var candidate in candidates.EnumerateArray())
                {
                    var yes = true;
                    var eventId = Text(candidate, "id", 128);
                    var matches = new List<KbzaSolutionMatch>();
                    if (!candidate.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array || sources.GetArrayLength() > 80) continue;
                    foreach (var source in sources.EnumerateArray())
                    {
                        if (Text(source, "key", 3000).StartsWith(KbzaSolutionKey, StringComparison.Ordinal))
                        {
                            var match = await VerifyKbzaSolutionAsync(scope, source, live, sight, solved, step).ConfigureAwait(false);
                            if (match is null) { yes = false; break; }
                            // Every inherited receipt must be current, but a descendant
                            // cannot silently acquire its ancestor's solution as its own.
                            if (eventId == "glpi:" + match.EventHash + ":user" || eventId == "glpi:" + match.EventHash + ":assistant")
                                matches.Add(match);
                        }
                        else if (!await KbzaSourceVisibleAsync(scope, source, live, sight, step, helpSeen, lookup).ConfigureAwait(false))
                        { yes = false; break; }
                    }
                    if (!yes) continue;
                    visible.Add(eventId);
                    if (solutions is not null && matches.Count > 0) solutions[eventId] = matches;
                }
                if (scope.Public && visible.Count > 0)
                {
                    await Browser.VerifyRelaisSupportIdentityAsync(Settings.Copy(), identity, step).ConfigureAwait(false);
                    if (scope.Owner != RelaisMemoryRules.Fingerprint(Browser.RequireRelaisSupportIdentity(Settings)))
                        throw new RelaisScopeChangedException("L’identité a changé pendant la lecture de l’historique.");
                }
                Current();
                return visible;
            }
            // External paths from an archived message never become file reads.
            throw new InvalidOperationException("Cette référence externe doit être rouverte dans GLPI ou dans les documents du poste.");
        }, ct, deadline, rerank: ranking, waitForModel: !background && RelaisTurnFacts.WaitForModel);
        JsonObject result;
        try
        {
            result = await RelaisKbza.AgainAsync(action, Ask, reason =>
            {
                // Asked again under the same identity and the same rights only, and without what the declined call had gathered.
                Current();
                solutions?.Clear();
                Log("KBZA · " + action + " · journal en cours d’écriture (" + reason + "), nouvelle lecture.");
            }, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log("KBZA · " + action + " · non confirmé (" + RelaisKbza.Reason(error) + ").");
            throw;
        }
        Current();
        if (lookup is { Incomplete: true }) result["unverified"] = true;
        if (action == "glpi-conversation-read" && !scope.Public && result["messages"] is JsonArray messages)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in messages.OfType<JsonObject>().Where(row => row["withheld"]?.GetValue<bool>() != true)
                .SelectMany(row => (row["sources"] as JsonArray ?? []).OfType<JsonObject>()))
            {
                if (source["document"]?.GetValue<string>()?.Split('|') is not [var id, var hash, var passage, _]) continue;
                if (!names.TryGetValue(id, out var name))
                {
                    if (await RelaisDocuments.GetAsync(id, ct).ConfigureAwait(false) is not { Enabled: true } document || document.ContentHash != hash) continue;
                    names[id] = name = document.Name;
                }
                source["label"] = name + " · passage " + passage.Split(':').Last();
            }
            Current();
        }
        if (question.Length > 0 && result[action == "glpi-recall" ? "sources" : "matches"] is JsonArray rows)
        {
            var terms = RelaisMessage.Distinctive(question);
            var uncommon = terms.Where(t => !t.Subject && !t.Code && t.Key.Length >= 6 && !SupportBroad.Contains(DashboardService.Normalize(t.Text))
                && SupportWords(t.Text).Length > 0
                && !System.Text.RegularExpressions.Regex.IsMatch(DashboardService.Normalize(t.Text), @"^(?:probleme|incident|connexion|impossible|solution|connecter|fonctionne|demarre|erreur|question|procedure|retrouv|ancien|utilis|bloqu|convers|pouvez|souven|lancem|depann|logiciel|appli|ouvert|depuis|acceder)"))
                .Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            // An internal capital often identifies a product in prose. In that case a shared
            // generic verb alone must not qualify a conversation about another application.
            var productNames = terms.Where(t => uncommon.Contains(t.Key)
                && System.Text.RegularExpressions.Regex.IsMatch(t.Text, @"\p{Ll}\p{Lu}"))
                .Select(t => t.Key).ToArray();
            if (productNames.Length > 0) uncommon.IntersectWith(productNames);
            var noCatalog = !terms.Any(t => t.Subject || t.Code);
            foreach (var row in rows.OfType<JsonObject>().ToArray())
            {
                var body = row["text"]?.GetValue<string>() ?? row["excerpt"]?.GetValue<string>() ?? "";
                var said = RelaisMemoryRules.Said(body);
                var matched = aliases.FirstOrDefault(pair => RelaisMemoryRules.Says(said, pair.To) || RelaisMemoryRules.Says(said, pair.From));
                if (matched.To is not null)
                {
                    row["aliasMatch"] = matched.From;
                    row["aliasOther"] = matched.To;
                }
                else if (noCatalog && (aliases.Count > 0 || uncommon.Count > 0 && !TicketLibraryResolutionService.RelaisContentWords(body).Any(uncommon.Contains)))
                    rows.Remove(row);
            }
        }
        if (!background && result["vectorComparison"]?.GetValue<bool>() == true)
            RelaisMeaningForTurn?.Memory((result["comparedIds"]?.AsArray() ?? []).Select(value => value?.GetValue<string>() ?? "").Where(value => value.Length > 0));
        return result;
    }

    /// <summary>Check availability when a search has candidates, never when preparing a simple list or count.</summary>
    private Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? RelaisRankerOf(bool requested)
    {
        if (!requested) return null;
        var run = RelaisRankForTurn ?? new();
        return async (question, passages, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (passages.Count == 0) return null;
            if (RelaisRankingIssue() is { } issue) { run.Unavailable(issue); return null; }
            if (!RelaisTurnFacts.WaitForModel && RelaisTurnFacts.Current is { } facts && facts.Exploration.TotalSeconds < 2)
            {
                run.Unavailable("Temps réservé à la restitution des sources.");
                return null;
            }
            // One finite score per supplied passage, including a one-item batch. Never
            // substitute another passage's score when the model did not read an item.
            run.Starting();
            var (scores, kept) = await RelaisRankAsync(question, passages, ct).ConfigureAwait(false);
            if (scores is null) run.Kept(kept);
            else
            {
                run.Ranked(scores.Length);
                RelaisTurnFacts.Current?.Ranked(false, scores.Length);
            }
            return scores;
        };
    }

    /// <summary>One ranking for a question: the question, the passages in the order of the search, and one score per passage in that order,
    /// or why there is none: the delay passed, the weights are gone, the engine failed, or it did not confirm one finite score per passage.
    /// The caller then keeps the order of its search. A stopping of the caller is not swallowed.</summary>
    private async Task<(float[]? Scores, string Kept)> RelaisRankAsync(string question, IReadOnlyList<string> passages, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var remaining = RelaisTurnFacts.Current?.Exploration ?? RelaisAnswerRankLimit;
        var budget = remaining < RelaisAnswerRankLimit ? remaining : RelaisAnswerRankLimit;
        if (!RelaisTurnFacts.WaitForModel)
        {
            if (remaining.TotalSeconds < 2) return (null, "Temps réservé à la restitution des sources.");
            limit.CancelAfter(budget);
        }
        float[]? scores;
        try
        {
            if (RelaisTestRanking is { } test) scores = await test(question, passages, limit.Token, false).ConfigureAwait(false);
            else if (RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Ranking) is { } weights)
                scores = await RelaisLocalModel.RankAsync(RelaisModelCatalog.PackDirectory, weights, question, passages, limit.Token).ConfigureAwait(false);
            else return (null, "Les poids du reclasseur ne sont plus installés.");
            limit.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            return (null, "Le reclassement a atteint son délai de " + (int)Math.Ceiling(budget.TotalSeconds) + " secondes.");
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return (null, "Le moteur du reclasseur a échoué."); }
        ct.ThrowIfCancellationRequested();
        return scores is not null && scores.Length == passages.Count && scores.All(float.IsFinite) ? (scores, "")
            : (null, "Le reclasseur n’a pas rendu un score par source.");
    }

    private async Task<object?> KbzaRankAsync(JsonElement payload, bool enabled, bool background, Action current, CancellationToken ct)
    {
        current();
        if (!enabled || !KbzaRerankEnabled(true)) throw new InvalidDataException("Le reclassement KBZA n’est pas disponible pour cette opération.");
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.String || profile.GetString() != RelaisKbza.RankingProfile
            || !payload.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.String || query.GetString() is not { Length: > 0 and <= 4096 } question
            || !payload.TryGetProperty("texts", out var texts) || texts.ValueKind != JsonValueKind.Array || texts.GetArrayLength() is 0 or > 64)
            throw new InvalidDataException("Lot de reclassement KBZA invalide.");
        var values = new List<string>(texts.GetArrayLength());
        foreach (var value in texts.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= 1200 } text)
                throw new InvalidDataException("Passage de reclassement KBZA invalide.");
            values.Add(text);
        }
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (background || !RelaisTurnFacts.WaitForModel)
        {
            var rankingTime = !background && RelaisTurnFacts.Current is { } turn ? Math.Min(8, turn.Exploration.TotalSeconds / 4) : KbzaRankingLimit.TotalSeconds;
            limit.CancelAfter(TimeSpan.FromSeconds(rankingTime));
        }
        var run = background ? null : RelaisRankForTurn;
        run?.Starting();
        float[]? scores;
        try
        {
            scores = RelaisTestRanking is { } test ? await test(question, values, limit.Token, background).ConfigureAwait(false)
                : RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Ranking) is { } weights
                    ? await RelaisLocalModel.RankAsync(RelaisModelCatalog.PackDirectory, weights, question, values, limit.Token, background).ConfigureAwait(false) : null;
            limit.Token.ThrowIfCancellationRequested();
            current();
            ct.ThrowIfCancellationRequested();
            if (scores is null || scores.Length != values.Count || scores.Any(value => !float.IsFinite(value)))
                throw new InvalidDataException("Le reclasseur n’a pas confirmé les scores de la mémoire.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            run?.Kept("Le reclassement des souvenirs a atteint son délai.");
            throw new TimeoutException("Le reclassement KBZA a atteint son délai. L’ordre de recherche est conservé.");
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            run?.Kept("Le reclasseur n’a pas confirmé les scores des souvenirs.");
            throw;
        }
        if (!background) RelaisTurnFacts.Current?.Ranked(true, values.Count);
        run?.Ranked(values.Count);
        return new { profile = RelaisKbza.RankingProfile, scores };
    }

    private async Task<bool> KbzaSourceVisibleAsync(RelaisKbzaScope scope, JsonElement source, bool live, RelaisSight sight, CancellationToken ct,
        Dictionary<string, bool>? helpSeen = null, KbzaLookup? lookup = null)
    {
        var ticket = Text(source, "ticket", 3000);
        var document = Text(source, "document", 3000);
        var key = Text(source, "key", 3000);
        var hasHelp = source.TryGetProperty("help", out var help);
        if (key.StartsWith(RelaisHelpReceipt.Prefix, StringComparison.Ordinal) || hasHelp && (help.ValueKind != JsonValueKind.String || help.GetString() is { Length: > 0 }))
        {
            if (!key.StartsWith(RelaisHelpReceipt.Prefix, StringComparison.Ordinal) || ticket.Length > 0 || document.Length > 0 || Text(source, "conversation", 3000).Length > 0
                || !source.TryGetProperty("help", out help) || help.ValueKind != JsonValueKind.String || RelaisHelpReceipt.Read(help.GetString()) is not { } receipt) return false;
            var encoded = help.GetString()!;
            if (helpSeen?.TryGetValue(encoded, out var current) == true) return current;
            var visible = await RelaisHelpVisibleAsync(scope, receipt, live, ct).ConfigureAwait(false);
            if (helpSeen is not null) helpSeen[encoded] = visible;
            return visible;
        }
        if (document.Length > 0)
        {
            if (scope.Public || ConversationOnly) return false;
            var parts = document.Split('|');
            return parts.Length == 4 && await RelaisDocuments.CurrentAsync(parts[0], parts[1], parts[2], parts[3], ct).ConfigureAwait(false);
        }
        if (ticket.Length == 0)
        {
            if (!scope.Public) return true;
            // Old user FAQ receipts sometimes carried only an S-number. That cannot prove a publication today. Conversations are
            // checked by the journal for their exact revision/graph and inherited sources before this callback; retain that typed path.
            if (!key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal) || Text(source, "conversation", 3000) is not { Length: > 0 } reference) return false;
            try
            {
                using var parsed = JsonDocument.Parse(reference);
                var value = parsed.RootElement;
                var fields = new[] { "conversation", "id", "revision", "sha256", "graph" };
                return value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == fields.Length
                    && fields.All(field => value.TryGetProperty(field, out var part) && part.ValueKind == JsonValueKind.String && part.GetString() is { Length: > 0 })
                    && key == RelaisConversationSource.Prefix + value.GetProperty("id").GetString();
            }
            catch (JsonException) { return false; }
        }
        // The user chat does not gain access to ticket details through history.
        if (scope.Public) return false;
        var item = new RelaisMemoryItem { Installation = scope.Installation, Ticket = ticket };
        if (!live) return await SeesKeptTicketAsync(item, ct).ConfigureAwait(false);
        if (lookup is null) return await SeesRelaisTicketAsync(item, sight, ct).ConfigureAwait(false);
        if (!lookup.Seen.TryGetValue(ticket, out var seen))
            lookup.Seen[ticket] = seen = await SeesRelaisTicketAsync(item, sight, ct, lookup).ConfigureAwait(false);
        return seen;
    }

    private async Task<IReadOnlyList<RelaisMemoryNote>> KbzaRecallAsync(string installation, bool published, string question,
        string owner, bool live, RelaisSight sight, CancellationToken ct, bool rerank = false)
    {
        var execution = _relaisExecution.Value;
        if (execution is not null) execution.KbzaConfirmed = false;
        var revision = Revision;
        void VerifyOwner()
        {
            ct.ThrowIfCancellationRequested();
            if (sight.ScopeChanged || SessionLocked || revision != Revision || published != RelaisPublic || owner != RelaisMemoryOwner())
                throw new RelaisScopeChangedException("L’identité ou les droits ont changé pendant le rappel KBZA.");
        }
        VerifyOwner();
        // A direct call can also arrive without the chat preflight.
        var ready = await WaitForKbzaAsync(sight.RequestId, ct).ConfigureAwait(false);
        VerifyOwner();
        if (!ready)
        {
            ReportRelaisComponent("kbza", "fallback", "Le moteur privé KBZA est indisponible. Recherche sans génération par le modèle.");
            return [];
        }
        var scope = RelaisKbzaScope.Of(installation, published, owner);
        ReportRelaisComponent("kbza", "working", "Recherche dans les conversations et les propositions citées de cet espace.");
        // Interactive calls keep the caller's cancellation and the bridge watchdog.
        // A measured run also reserves time for the answer.
        using var recallLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!RelaisTurnFacts.WaitForModel && RelaisTurnFacts.Current is { } facts) recallLimit.CancelAfter(facts.Exploration);
        // Only the original recall may propose a ticket to the main search.
        // An optional later tool call must never replace it with its own subject.
        var ticketTurn = _kbzaTicketTurn.Value;
        var primary = ticketTurn is { PrimaryRecallStarted: false } && CurrentKbzaTicketTurn(ticketTurn);
        if (primary) ticketTurn!.PrimaryRecallStarted = true;
        var solutions = primary ? new KbzaSolutionMatches() : null;
        JsonObject result;
        try
        {
            result = await KbzaCallAsync(scope, "glpi-recall", new { query = question }, live, sight, recallLimit.Token,
                rerank: rerank, solutions: solutions).ConfigureAwait(false);
            // An empty array is a valid answer. A missing or malformed packet is not.
            if (result["schema"]?.GetValue<string>() != RelaisKbza.Schema || result["sources"] is not JsonArray sources ||
                sources.Any(item => item is not JsonObject row || string.IsNullOrEmpty(row["id"]?.GetValue<string>()) || row["text"] is null))
                throw new InvalidDataException("Le rappel KBZA n’a pas été confirmé.");
            VerifyOwner();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && recallLimit.IsCancellationRequested)
        {
            ReportRelaisComponent("kbza", "fallback", "Le temps de recherche est écoulé. Aucun souvenir non vérifié n’a été utilisé.");
            return [];
        }
        catch (Exception error) when (error is not RelaisScopeChangedException && (RelaisRecall.Unreadable(error) || error is TimeoutException))
        {
            ct.ThrowIfCancellationRequested();
            ReportRelaisComponent("kbza", "fallback", "KBZA n’a pas pu vérifier les souvenirs de cette demande.");
            throw;
        }
        var notes = new List<RelaisMemoryNote>();
        var candidates = new List<(RelaisMemoryNote Note, JsonObject Row, bool Current)>();
        // Reranking a small history still returns a best item even when all items are unrelated.
        // Match the message itself, before adding IDs, registering dependencies or prompting the model.
        var retryWithoutSubject = LiveRetryFeedback(question);
        var terms = RelaisMessage.Distinctive(question);
        var subjects = terms.Where(term => term.Subject).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        var codes = terms.Where(t => t.Code).Select(t => t.Key).ToArray();
        var context = terms.Where(t => !t.Subject && t.Key.Length >= 4 && SupportWords(t.Text).Length > 0)
            .Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in result["sources"]?.AsArray() ?? [])
        {
            if (source is not JsonObject row) continue;
            var words = row["text"]?.GetValue<string>() ?? "";
            if (words.Length == 0 || words == "[oublié]") continue;
            var aliasMatch = row["aliasMatch"]?.GetValue<string>() ?? "";
            // With no subject, code or matching term, a relative ranking alone is not relevance.
            if (retryWithoutSubject || subjects.Count == 0 && codes.Length == 0 &&
                context.Count == 0 && aliasMatch.Length == 0) continue;
            var aliasTerms = TicketLibraryResolutionService.RelaisContentWords(row["aliasOther"]?.GetValue<string>() ?? "");
            var excerpt = words;
            if (words.Length > 1200)
            {
                var positions = TicketLibraryResolutionService.RelaisPositions(words).ToList();
                var hit = positions.FirstOrDefault(p => codes.Contains(p.Key));
                if (hit.Key is null) hit = positions.FirstOrDefault(p => aliasTerms.Contains(p.Key));
                if (hit.Key is null) hit = positions.FirstOrDefault(p => context.Contains(p.Key));
                if (hit.Key is null) hit = positions.FirstOrDefault(p => subjects.Contains(p.Key));
                var start = Math.Clamp(hit.Start - 450, 0, words.Length - 1200);
                if (start > 0 && char.IsLowSurrogate(words[start])) start--;
                excerpt = (start == 0 ? "" : "… ") + RelaisVectors.Cut(words[start..], 1200);
            }
            var tokens = TicketLibraryResolutionService.RelaisContentWords(excerpt).ToHashSet(StringComparer.Ordinal);
            if (aliasMatch.Length > 0) tokens.UnionWith(TicketLibraryResolutionService.RelaisContentWords(aliasMatch));
            if (subjects.Count > 0 && !tokens.Overlaps(subjects)) continue;
            if (subjects.Count > 0 && codes.Length == 0 && context.Count == 0 && RelaisIncidentSubject(question, null).Length > 0 &&
                solutions?.ContainsKey(row["id"]?.GetValue<string>() ?? "") != true) continue;
            if (codes.Length > 0 && !tokens.Overlaps(codes)) continue;
            if (context.Count > 0 && codes.Length == 0 && !tokens.Overlaps(context) && aliasMatch.Length == 0) continue;
            if (!seen.Add(DashboardService.Normalize(excerpt))) continue;
            var origin = row["record_type"]?.GetValue<string>() == "learning" ? "Proposition extraite d’un message utilisateur, à vérifier"
                : row["role"]?.GetValue<string>() == "assistant" ? "Réponse proposée par l’assistant, résultat non établi" : "Message utilisateur conservé";
            var stamp = row["correctedAt"]?.GetValue<string>() ?? row["recorded_at"]?.GetValue<string>() ?? row["created_at"]?.GetValue<string>();
            var date = DateTimeOffset.TryParse(stamp, out var parsed) ? parsed : DateTimeOffset.UnixEpoch;
            var id = row["id"]?.GetValue<string>() ?? "";
            var correction = row["correctionNotice"]?.GetValue<string>() ?? "";
            var thread = row["conversation"]?.GetValue<string>() ?? row["session_id"]?.GetValue<string>()
                ?? (row["references"] as JsonArray)?.FirstOrDefault()?["conversation"]?.GetValue<string>() ?? "";
            var current = row["currentCorrection"]?.GetValue<string>() ?? "";
            var body = current.Length > 0 ? "Conseil remplacé · " + current
                : origin + (correction.Length > 0 ? " · " + correction : "") + " — " + excerpt;
            if (current.Length == 0 && row["turnPeer"] is JsonObject peer && peer["text"]?.GetValue<string>() is { Length: > 0 } peerText)
                body = peer["role"]?.GetValue<string>() == "user"
                    ? "Message utilisateur conservé — " + peerText + "\n" + body
                    : body + "\nRéponse de l’assistant pour le même échange, sans confirmation indépendante — " + peerText;
            candidates.Add((new RelaisMemoryNote("kbza:" + id, "kbza", body, date)
            {
                Thread = thread,
                Match = string.Join(" · ", new[] { aliasMatch.Length > 0 ? "Alias validé localement" : "",
                    tokens.Overlaps(subjects) ? "Même produit" : "", tokens.Overlaps(codes) ? "Même code" : "",
                    tokens.Overlaps(context) ? "Termes du problème en commun" : "" }.Where(s => s.Length > 0))
            }, row, current.Length > 0));
        }
        // A conversation gets a single slot, including the dependencies of both speakers.
        foreach (var group in candidates.GroupBy(item => item.Note.Thread.Length == 0 ? item.Note.Id : item.Note.Thread)
            .OrderByDescending(group => group.Any(item => item.Current)).Take(4))
        {
            var ordered = group.OrderByDescending(item => item.Current)
                .ThenByDescending(item => item.Row["turnPeer"] is JsonObject)
                .ThenBy(item => item.Row["record_type"]?.GetValue<string>() == "learning")
                .ThenBy(item => item.Row["role"]?.GetValue<string>() == "assistant").ToArray();
            var members = ordered.Take(ordered[0].Current || ordered[0].Row["turnPeer"] is JsonObject ? 1 : 2).ToList();
            var first = members[0].Note;
            if (solutions is not null && ticketTurn is not null)
                foreach (var member in members)
                {
                    if (member.Current || member.Row["correctionNotice"]?.GetValue<string>() is { Length: > 0 } ||
                        !solutions.TryGetValue(member.Row["id"]?.GetValue<string>() ?? "", out var matches)) continue;
                    foreach (var match in matches)
                        if (ticketTurn.Solutions.Count < RelaisMemoryThresholds.Checks &&
                            ticketTurn.Solutions.All(s => s.Detail.Id != match.Detail.Id))
                            ticketTurn.Solutions.Add((match.Detail, match.Passage));
                }
            foreach (var member in members)
                foreach (var reference in member.Row["references"]?.AsArray() ?? [])
                    if (reference is JsonObject dependency)
                    {
                        string Field(string name) => dependency[name]?.GetValue<string>() ?? "";
                        _kbzaObserved.Value?.Add(KbzaReference(Field("conversation"), Field("id"), Field("revision"), Field("sha256"), Field("graph")));
                    }
            notes.Add(first with
            {
                Id = first.Thread.Length == 0 ? first.Id : "kbza:" + RelaisMemoryRules.Fingerprint(first.Thread),
                Text = string.Join("\n", members.Select(member => member.Note.Text)),
                Match = string.Join(" · ", members.Select(item => item.Note.Match).Where(s => s.Length > 0).Distinct())
            });
        }
        VerifyOwner();
        ReportRelaisComponent("kbza", "used", notes.Count switch
        {
            0 => "KBZA consulté. Aucun souvenir pertinent dans cet espace.",
            1 => "Un souvenir cité et revérifié dans KBZA.",
            _ => notes.Count + " souvenirs cités et revérifiés dans KBZA."
        });
        if (execution is not null) execution.KbzaConfirmed = true;
        return notes;
    }

    private async Task<object?> AskWithKbzaAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct)
    {
        RelaisKbzaScope? scope = null;
        var history = Flag(args, "history", true) && !SessionLocked && (RelaisKbzaTest is not null || !IsTestMode && !IsSimulationInstance);
        var learning = history && Flag(args, "learn", true);
        // Bind the owner and installation before the question, even when first-use setup is still running.
        var kbzaStarted = history && (KbzaReadyForUse() || KbzaPreparing);
        if (kbzaStarted)
        {
            try { scope = RelaisKbzaScope.Of(await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), RelaisPublic, RelaisMemoryOwner()); }
            catch (InvalidOperationException) { }
        }
        var expectedSpace = scope is null ? "" : RelaisMemorySpace();
        var revision = Revision;
        var dependencies = new List<KbzaSource>();
        if (args.TryGetProperty("branchRefs", out var branch))
        {
            if (branch.ValueKind != JsonValueKind.Array || branch.GetArrayLength() is < 1 or > 20 || RelaisPublic || !KbzaReadyForUse()
                || SessionLocked || Flag(args, "memory") || !Flag(args, "plain") || Flag(args, "learn"))
                throw new InvalidOperationException("Rouvrez le passage de départ de cette piste.");
            var branchScope = scope ?? RelaisKbzaScope.Of(await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), RelaisPublic, RelaisMemoryOwner());
            var prior = Text(args, "historyConversationId", 128);
            foreach (var reference in branch.EnumerateArray())
            {
                if (reference.ValueKind != JsonValueKind.Object || Text(reference, "conversation", 128) == prior || reference.GetRawText().Length > 3000)
                    throw new InvalidOperationException("Cette piste doit avoir son propre fil.");
                dependencies.Add(new(RelaisConversationSource.Prefix + Text(reference, "id", 128), "", "", reference.GetRawText()));
            }
            var verified = await KbzaCallAsync(branchScope, "glpi-conversation-current", new { references = branch }, live,
                new("", Text(args, "requestId", 80)), ct).ConfigureAwait(false);
            if (verified["current"]?.GetValue<bool>() != true || revision != Revision)
                throw new InvalidOperationException("Une source choisie a changé ou n’est plus disponible. Rouvrez le passage avant de poursuivre.");
        }
        var past = RelaisThreadOf(args);
        dependencies.AddRange((past?.ConversationHeads ?? []).Select(KbzaDependency));
        var ongoing = KbzaOngoing(args, live);
        var previousObserved = _kbzaObserved.Value;
        var previousTurn = _kbzaTicketTurn.Value;
        var ticketTurn = live && Observation is { CanRead: true } run && RecallRequested(args) &&
            !LiveRetryFeedback(Text(args, "question", 128 * 1024).Trim())
            ? new KbzaTicketTurn(revision, Settings.ActiveSourceId, CurrentAudience, run.CanWrite && learning && scope is not null) : null;
        object? result;
        _kbzaObserved.Value = dependencies;
        _kbzaTicketTurn.Value = ticketTurn;
        try { result = await ask(args, ct).ConfigureAwait(false); }
        finally
        {
            if (ticketTurn is not null) ticketTurn.Closed = true;
            _kbzaTicketTurn.Value = previousTurn;
            _kbzaObserved.Value = previousObserved;
        }
        var answer = JsonSerializer.SerializeToNode(result, RelaisJson) as JsonObject;
        if (answer is null) return result;
        // Finalize before capturing the exchange. No fallback or diagnostic enters KBZA as a reply.
        if (revision != Revision || SessionLocked) throw new RelaisScopeChangedException("La session a changé pendant la réponse.");
        await FinishRelaisOrchestrationAsync(args, answer, live, ct).ConfigureAwait(false);
        if (answer["draftIssue"] is not null) return answer;
        if (revision == Revision) await TrackAnswerGuidesAsync(args, answer, ct).ConfigureAwait(false);
        var memoryTurn = answer["memoryCard"] is JsonObject card ? KbzaMemoryTurnOf(Text(args, "question", 128 * 1024), answer, card) : null;
        // A request to retain something is still awaiting its explicit click.
        // Keeping that conversation must not silently confirm it through the
        // automatic learner, nor restore a token or an executable action.
        learning &= memoryTurn is null;
        object report = new { state = history ? "unavailable" : "off", message = history ? "KBZA n’a pas pu conserver cet échange. Vérifiez le moteur privé dans les réglages de l’Assistant." : "Historique désactivé : cet échange et ses dérivés ne sont pas conservés." };
        if (history && KbzaPreparing)
        {
            report = new { state = "preparing", message = "Le moteur privé KBZA est en préparation. Cet échange n’est pas conservé tant que la préparation n’est pas terminée." };
            ReportRelaisComponent("kbza", "working", "Préparation du moteur privé KBZA. La génération attend un rappel confirmé.");
        }
        else if (kbzaStarted && scope is null)
            report = new { state = "unavailable", message = "KBZA n’a pas conservé cet échange. Vérifiez l’installation GLPI et l’identité sélectionnées." };
        else if (scope is not null && (SessionLocked || Revision != revision))
            report = new { state = "unavailable", message = "La session a changé pendant la réponse. Cet échange reste hors de l’historique." };
        bool sameSpace = false;
        if (scope is not null && !SessionLocked && Revision == revision)
        {
            try { sameSpace = RelaisMemorySpace() == expectedSpace; }
            catch (InvalidOperationException) { }
            if (!sameSpace) report = new { state = "unavailable", message = "L’identité a changé ou n’est plus disponible. Cet échange reste hors de l’historique." };
        }
        if (scope is not null && sameSpace && KbzaReadyForUse() && !SessionLocked && Revision == revision)
        {
            var question = memoryTurn?.Question ?? Text(args, "question", 128 * 1024);
            var words = memoryTurn?.Answer ?? KbzaVisibleAnswer(answer);
            var finding = RelaisMemorySecrets.Found(question) ?? RelaisMemorySecrets.Found(words);
            if (KbzaCaptureRefusal(finding) is { } refusal)
                report = new { state = "filtered", message = refusal };
            else if (question.Length > 0)
            {
                var liveConversation = Text(args, "conversationId", 64);
                if (liveConversation.Length == 0) liveConversation = answer["conversationId"]?.GetValue<string>() ?? "";
                var conversation = Text(args, "historyConversationId", 128);
                if (conversation.Length == 0) conversation = liveConversation.Length > 0 ? liveConversation : Guid.NewGuid().ToString("N");
                var turn = Text(args, "requestId", 80);
                if (turn.Length == 0) turn = Guid.NewGuid().ToString("N");
                try
                {
                    // Kept without the messages it follows from, this exchange would outlive their erasure and the rights on their tickets.
                    // The notice of a memory command rests on none, and is tied to none.
                    if (memoryTurn is null || memoryTurn.IncludesContent)
                    {
                        if (ongoing && !_kbzaFull.ContainsKey(conversation) && await KbzaHistoryThreadAsync(args, live, ct).ConfigureAwait(false) is { } followed)
                        {
                            past = followed;
                            dependencies.AddRange(followed.ConversationHeads.Select(KbzaDependency));
                        }
                        if (past is { Exchanges: >= RelaisMemoryThresholds.ConversationExchanges }) _kbzaFull[conversation] = true;
                        if (_kbzaFull.ContainsKey(conversation)) throw new KbzaFullException();
                        var ties = RelaisConversationSource.Ties(dependencies.Select(source => source.Key), past);
                        dependencies.RemoveAll(source => !ties.Contains(source.Key));
                    }
                    // A redacted command notice contains no recalled value.
                    // Do not attach an old live chat's unrelated ticket list to
                    // it, or deserialize a memory card as a search answer.
                    var sources = (memoryTurn is null ? KbzaSources(result, answer, live, liveConversation, ticketTurn,
                        RelaisMemoryRules.Fingerprint(conversation + "\n" + turn)).Concat(dependencies)
                        : memoryTurn.IncludesContent ? dependencies : []).Distinct().ToList();
                    if (sources.Count > 40) throw new InvalidOperationException("La provenance de cet échange dépasse la limite de conservation sûre ; aucun lien n’a été omis silencieusement.");
                    // A successful save does not prove that recall worked earlier in this turn.
                    var recall = _relaisExecution.Value?.Snapshot["kbza"];
                    ReportRelaisComponent("kbza", "working", "Conservation des échanges, de leurs sources et des choix d’apprentissage.");
                    var receipt = await KbzaCallAsync(scope, "glpi-capture", new { conversation, turn, question, answer = words,
                        model = memoryTurn is null && Flag(args, "useModel", false) ? "modele-demande:" + RelaisChatModelId(args) : "sans-modele", sources, learn = learning }, live, new(liveConversation, turn), ct).ConfigureAwait(false);
                    answer["historyConversationId"] = conversation;
                    // Messages that the journal already held under this turn are kept as well.
                    var events = (receipt["receipt"]?["stored"]?.GetValue<int>() ?? 0) + (receipt["receipt"]?["duplicates"]?.GetValue<int>() ?? 0);
                    report = new { state = "stored", message = memoryTurn?.Notice ?? (learning ? "Échange conservé dans KBZA avec sa provenance. Les propositions restent distinctes des faits établis."
                        : "Échange conservé dans l’historique KBZA. L’extraction de connaissances est désactivée pour ces messages."),
                        conversation, events,
                        proposals = receipt["learning"]?["proposals_new"]?.GetValue<int>() ?? 0,
                        projection = receipt["projection"]?["state"]?.GetValue<string>() ?? "pending" };
                    QueueKbzaProjection(scope, live);
                    var recallDetail = recall is { State: "used" or "fallback" } ? recall.Detail + " " : "";
                    ReportRelaisComponent("kbza", recall?.State == "fallback" ? "fallback" : "used",
                        recallDetail + "Échange conservé : " + events
                        + " événements et " + (receipt["learning"]?["proposals_new"]?.GetValue<int>() ?? 0) + " propositions citées.");
                }
                catch (Exception error) when (RelaisRecall.Unreadable(error) || error is TimeoutException)
                { ct.ThrowIfCancellationRequested(); ReportRelaisComponent("kbza", "fallback", "La conservation KBZA n’a pas été confirmée. " + error.Message);
                    report = new { state = "unavailable", message = "KBZA n’a pas confirmé la conservation de cet échange. " + error.Message }; }
            }
        }
        answer["learning"] = JsonSerializer.SerializeToNode(report, RelaisJson);
        if (memoryTurn is not null)
        {
            // Both chat views render memory cards directly and do not render
            // the ordinary learning footer. Put the actual persistence result
            // beside the card, including an unavailable/preparing/off result.
            var message = answer["message"]?.GetValue<string>() ?? "";
            var notice = answer["learning"]?["message"]?.GetValue<string>() ?? "";
            var shown = message + (message.Length > 0 && notice.Length > 0 ? "\n\n" : "") + notice;
            answer["message"] = shown;
            answer["answer"] = shown;
        }
        return answer;
    }

    internal static string? KbzaCaptureRefusal(string? finding) => finding switch
    {
        null => null,
        RelaisMemorySecrets.IncompleteCheck => "Le contrôle de confidentialité n’a pas pu se terminer. KBZA n’a pas conservé cet échange.",
        _ => "Cet échange contient un secret détecté ; il n’a pas été conservé dans KBZA."
    };

    private sealed record KbzaMemoryTurn(string Question, string Answer, string Notice, bool IncludesContent = false);

    private static KbzaMemoryTurn KbzaMemoryTurnOf(string question, JsonObject answer, JsonObject card)
    {
        // These are observations of the command shown at this instant. A later
        // click may accept or reject it, but reopening this turn cannot do so.
        var action = card["action"]?.GetValue<string>() ?? "";
        if (action == "keep")
            return new(question, "À confirmer avant d’être retenu.\n\nProposition non confirmée au moment de cet échange. La conservation de cette conversation n’ajoute aucune consigne à la mémoire.",
                "La demande est conservée dans l’historique KBZA comme proposition en attente, sans apprentissage automatique. La réouverture de cette conversation ne vaut pas confirmation.", IncludesContent: true);
        if (action == "list")
            return new("Consultation des souvenirs retenus.", "Une liste de souvenirs a été affichée. Son contenu n’est pas recopié dans cet historique ; consultez la mémoire actuelle pour relire les souvenirs encore disponibles.",
                "Seule une notice de consultation est conservée dans l’historique KBZA. Le texte de la demande et les valeurs des souvenirs affichés ne sont pas recopiés ; aucun apprentissage automatique n’est lancé.");
        if (action is "forget" or "none" or "clear")
        {
            var outcome = action == "none" ? "Aucun souvenir correspondant n’a été trouvé."
                : "Une demande d’oubli a été présentée ; son exécution restait à confirmer au moment de cet échange.";
            return new(action == "clear" ? "Demande d’effacement des souvenirs." : "Demande d’oubli d’un souvenir.",
                outcome + " La valeur recherchée et les souvenirs affichés ne sont pas recopiés ici. Cet aperçu n’a exécuté aucun effacement.",
                "Seule une notice de la demande d’oubli est conservée dans l’historique KBZA. Le texte de la demande et les souvenirs visés ne sont pas recopiés ; cet aperçu ne confirme ni n’exécute l’oubli.");
        }
        if (action == "refused")
        {
            var reason = answer["message"]?.GetValue<string>() ?? "";
            // Only fixed refusal reasons are allowed into the journal. Never
            // echo a rejected value, even if a future card includes it.
            var refusal = reason == RelaisMemoryRules.CopiedText ? RelaisMemoryRules.CopiedText
                : reason.Contains("aucun secret", StringComparison.Ordinal) ? "La mémoire ne garde aucun secret."
                : "La proposition de souvenir a été refusée.";
            return new("Demande de mémorisation refusée ; contenu non conservé.", refusal + " Le texte soumis n’a pas été conservé dans cet historique.",
                "Seule une notice du refus est conservée dans l’historique KBZA. Le texte soumis, le secret éventuel ou le contenu protégé ne sont pas historisés et ne sont pas appris.");
        }
        return new("Commande de mémoire ; contenu non conservé.", "Une carte de mémoire a été affichée. Son contenu et ses commandes ne sont pas recopiés dans cet historique.",
            "Seule une notice de la carte est conservée dans l’historique KBZA ; son contenu et ses commandes ne sont pas historisés et ne sont pas appris.");
    }

    private static string KbzaVisibleAnswer(JsonObject answer)
    {
        // The deterministic answer is often a short introduction followed by
        // source cards. Keep the actual displayed passages with attribution,
        // without serializing actions, browser state, drafts or tool payloads.
        var parts = new List<string>();
        var written = answer["answer"]?.GetValue<string>() ?? answer["message"]?.GetValue<string>() ?? "";
        if (written.Length > 0) parts.Add(written);
        var sources = (answer["sources"]?.AsArray() ?? []).OfType<JsonObject>().ToList();
        foreach (var node in (answer["points"]?.AsArray() ?? []).OfType<JsonObject>())
        {
            var quote = node["quote"]?.GetValue<string>() ?? "";
            if (node["conversation"] is JsonObject conversation && conversation.Deserialize<RelaisConversationSource>(RelaisJson) is { } archived)
                parts.Add((quote.Length > 0 ? archived with { Text = quote } : archived).EvidenceText);
            else if (node["document"] is JsonObject document && document.Deserialize<RelaisDocumentSource>(RelaisJson) is { } cited)
                parts.Add("Document « " + cited.Name + " » · " + cited.Location + " :\n" + (quote.Length > 0 ? quote : cited.Excerpt));
            else if (node["sheet"] is JsonObject sheet && sheet.Deserialize<RelaisSheetSource>(RelaisJson) is { } general)
                parts.Add("Fiche intégrée « " + general.Title + " » · savoir général fourni avec l’application :\n" + general.Text);
            else
            {
                var key = node["sourceKey"]?.GetValue<string>() ?? "";
                var source = sources.FirstOrDefault(row => row["key"]?.GetValue<string>() == key);
                var passage = quote.Length > 0 ? quote : source?["excerpt"]?.GetValue<string>() ?? "";
                if (passage.Length == 0) continue;
                var ticket = source?["ticket"]?["id"]?.GetValue<string>() ?? source?["ticketId"]?.GetValue<string>() ?? "";
                var label = source?["title"]?.GetValue<string>() ?? source?["label"]?.GetValue<string>() ?? "Source citée";
                var date = source?["solvedAt"]?.GetValue<string>() ?? source?["readAt"]?.GetValue<string>() ?? "";
                parts.Add((ticket.Length > 0 ? "Ticket #" + ticket + " · " : "") + label
                    + (date.Length > 0 ? " · date de la source : " + date : "") + " · extrait affiché :\n" + passage);
            }
        }
        if (answer["sheet"] is JsonObject related && related.Deserialize<RelaisSheetSource>(RelaisJson) is { } relatedSheet)
            parts.Add("Fiche intégrée proche « " + relatedSheet.Title + " » · aide générale proposée :\n" + relatedSheet.Text);
        return string.Join("\n\n", parts.Distinct(StringComparer.Ordinal));
    }

    private IReadOnlyList<KbzaSource> KbzaSources(object? result, JsonObject answer, bool live, string conversation,
        KbzaTicketTurn? ticketTurn, string eventHash)
    {
        static string Document(RelaisDocumentSource? source) => source is null ? "" : string.Join('|', source.DocumentId, source.DocumentHash, source.PassageId, source.ContentHash);
        static string Conversation(RelaisConversationSource? source) => source is null ? "" : JsonSerializer.Serialize(new {
            conversation = source.ConversationId, id = source.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal) ? source.Key[RelaisConversationSource.Prefix.Length..] : "",
            revision = source.Revision, sha256 = source.Hash, graph = source.RevisionGraph });
        if (live && FindRelaisConversation(conversation) is { } chat)
            return chat.Cited.Select(piece => chat.Audience == "user" && piece.Source.Conversation is null
                ? new KbzaSource(piece.HelpReceipt is { } receipt ? RelaisHelpDependencyKey(receipt) : RelaisHelpReceipt.Prefix + "unverified-" + piece.Source.Key,
                    "", "", Help: piece.HelpReceipt?.Encode() ?? "")
                : KbzaLiveSource(new KbzaSource(piece.Source.Key, piece.Source.TicketId.Length > 0 ? RelaisTicketKey(piece.Source.TicketId, piece.Source.Url) : "",
                    Document(piece.Source.Document), Conversation(piece.Source.Conversation)), piece.Source, ticketTurn, eventHash)).Distinct().ToList();
        if (live)
        {
            if (answer["sources"] is JsonArray { Count: > 0 }) throw new InvalidOperationException("La provenance GLPI de cet échange n’est plus disponible.");
            return [];
        }
        // The inner wrapper may have converted the answer to JSON to append manual memories.
        var local = result as RelaisLocalAnswer ?? answer.Deserialize<RelaisLocalAnswer>(RelaisJson);
        if (local is null) return [];
        return local.Sources.Where(source => !source.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal))
            .Select(source => new KbzaSource(source.Key, source.Key, ""))
            .Concat(local.Points.Where(point => point.Document is not null).Select(point => new KbzaSource(point.SourceKey, "", Document(point.Document))))
            .Concat(local.Points.Where(point => point.Conversation is not null).Select(point => new KbzaSource(point.SourceKey, "", "", Conversation(point.Conversation))))
            .Distinct().ToList();
    }

    // Admission and the stop snapshot share the same lock. Wait for writes already sent to the
    // journal to finish under their own deadline, while background projections can be cancelled.
    private IDisposable EnterKbzaCall()
    {
        if (_disposed || RelaisSleeping) throw new InvalidOperationException(KbzaSleepingMessage);
        var background = RelaisBackgroundToken;
        lock (_kbzaPreparationGate)
        {
            if (_disposed || background.IsCancellationRequested) throw new InvalidOperationException(KbzaSleepingMessage);
            return TrackKbzaWorkerLocked();
        }
    }

    private IDisposable TrackKbzaWorkerLocked()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _kbzaWorkers.Add(completion.Task);
        return new RelaisAfter(() =>
        {
            lock (_kbzaPreparationGate) _kbzaWorkers.Remove(completion.Task);
            completion.TrySetResult();
        });
    }

    private void QueueKbzaProjection(RelaisKbzaScope scope, bool live)
    {
        if (_disposed || RelaisSleeping || SessionLocked || !KbzaEmbeddings || _kbzaProjections.ContainsKey(scope.Id)) return;
        var background = RelaisBackgroundToken;
        var expectedSpace = RelaisMemorySpace();
        CancellationTokenSource cancellation;
        IDisposable active;
        lock (_kbzaPreparationGate)
        {
            if (_disposed || background.IsCancellationRequested) return;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(background);
            if (!_kbzaProjections.TryAdd(scope.Id, cancellation)) { cancellation.Dispose(); return; }
            active = TrackKbzaWorkerLocked();
        }
        _ = Task.Run(async () =>
        {
            try
            {
                // Conversation text is durable before embeddings run. Only one bounded
                // batch is projected here; the next turn or explicit run resumes it.
                await Task.Delay(TimeSpan.FromSeconds(1), cancellation.Token).ConfigureAwait(false);
                if (!SessionLocked && RelaisMemorySpace() == expectedSpace) await KbzaCallAsync(scope, "engine-run", new { operation_id = "glpi-background-" + Guid.NewGuid().ToString("N") }, live, new("", ""), cancellation.Token, background: true).ConfigureAwait(false);
            }
            catch (Exception error) when (RelaisRecall.Unreadable(error) || error is OperationCanceledException or TimeoutException) { }
            finally
            {
                _kbzaProjections.TryRemove(scope.Id, out _); cancellation.Dispose();
                active.Dispose();
            }
        });
    }

    private void CloseKbza()
    {
        foreach (var step in _kbzaProjections.Values) try { step.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task StopKbzaAsync()
    {
        var steps = new ShutdownSteps();
        steps.Run(CloseKbza);
        Task? preparation;
        List<Task> workers;
        lock (_kbzaPreparationGate)
        {
            preparation = _kbzaPreparation;
            workers = _kbzaWorkers.ToList();
        }
        if (preparation is not null) workers.Add(preparation);
        await steps.WaitAsync(() => Task.WhenAll(workers)).ConfigureAwait(false);
        // A cancelled bootstrap is retryable on the next question. Keep a ready private
        // runtime and all journal files, and preserve genuine failure diagnostics for Retry.
        lock (_kbzaPreparationGate)
            if (!_disposed && _kbzaPreparation == preparation && _kbzaPreparationState == "cancelled") ResetKbzaPreparationLocked();
        steps.Check();
    }
}
