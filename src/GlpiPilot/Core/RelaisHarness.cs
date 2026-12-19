using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace GlpiPilot.Core;

/// <summary>What one question may cost. The application enforces them whatever the component does.</summary>
internal sealed record RelaisHarnessLimits
{
    internal static readonly RelaisHarnessLimits Default = new();
    /// <summary>A whole question, once the engine and the component are started.</summary>
    public TimeSpan Turn { get; init; } = TimeSpan.FromSeconds(180);
    /// <summary>Without a word, while the model writes; and before it writes, while it reads what it was given.</summary>
    public TimeSpan Frozen { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan Reading { get; init; } = TimeSpan.FromSeconds(45);
    public TimeSpan Engine { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan Component { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan Tools { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan Tool { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long a cancelled question has to end before the component is stopped.</summary>
    public TimeSpan Cancel { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Without a question, after which the engine and the component are stopped.</summary>
    public TimeSpan Idle { get; init; } = TimeSpan.FromMinutes(5);
    public int Calls { get; init; } = 8;
    /// <summary>Requests the component may make again after a failure of the engine: the next one ends the question.</summary>
    public int Retries { get; init; } = 1;
    public int Answer { get; init; } = 6000;
    /// <summary>Questions in a row that fail before no other is asked.</summary>
    public int Failures { get; init; } = 3;

    // The host limits are ceilings. Every turn gets its own search budget; shorter test/operator limits always win.
    internal RelaisHarnessLimits ForQuestion(string reasoning)
    {
        var (calls, seconds) = reasoning switch { "fast" => (2, 60), "deep" => (8, 180), _ => (4, 90) };
        var time = TimeSpan.FromSeconds(seconds);
        if (RelaisTurnFacts.Current is { } turn && turn.Exploration < time)
            time = TimeSpan.FromMilliseconds(Math.Max(1, turn.Exploration.TotalMilliseconds));
        return this with { Calls = Math.Min(Calls, calls), Turn = Turn < time ? Turn : time };
    }

    // A healthy server can still be paging in Qwen4 weights on its first prompt. Keep
    // shorter host limits and the mode's turn ceiling. Exploration already excludes
    // final synthesis. Leave an additional native read for the direct GLPI fallback.
    internal TimeSpan FirstReading(bool coldQwen4)
    {
        if (!coldQwen4 || Reading != Default.Reading) return Reading;
        var allowance = TimeSpan.FromSeconds(90);
        if (Turn < allowance) allowance = Turn;
        if (RelaisTurnFacts.Current is { } turn)
        {
            var available = turn.Exploration - Tool;
            if (available < allowance) allowance = available;
        }
        return allowance > Reading ? allowance : Reading;
    }
}

/// <summary>Why a question ended without an answer.</summary>
internal static class RelaisHarnessStop
{
    internal const string Dependency = "dependency";
    internal const string ActionClaim = "action-claim";
    internal const string MissingEvidence = "missing-evidence", UnexpectedRead = "unexpected-read", ExpectedQuestion = "expected-question";
    internal const string UnsupportedValue = "unsupported-value", Contact = "contact", Markup = "markup", MissingLimit = "missing-limit", MisplacedCause = "misplaced-cause", UntoldGesture = "untold-gesture";
    internal const string Calls = "calls", Time = "time", Frozen = "frozen", Silent = "silent", Retries = "retries", Empty = "empty", Incomplete = "incomplete",
        UnfinishedSearch = "unfinished-search", Invented = "invented", Reading = "reading", Changed = "changed", Tools = "tools", Engine = "engine", Component = "component", Refused = "refused";
    /// <summary>The model or a reading is what failed, not the component: the next question may well succeed.</summary>
    internal static bool Model(string stop) => stop is Calls or Empty or Incomplete or UnfinishedSearch or Invented or Reading or Changed or ActionClaim
        or UnsupportedValue or Contact or Markup or MissingEvidence or MissingLimit or MisplacedCause or UntoldGesture or UnexpectedRead or ExpectedQuestion;
    internal static string Told(string stop) => stop switch
    {
        Dependency => "KBZA, BGE, le reclasseur et OpenCode doivent être disponibles ensemble",
        ActionClaim => "la rédaction attribuait à l’assistant une intervention non vérifiée",
        MissingEvidence => "la réponse ne précisait pas quel passage justifiait sa conclusion",
        MissingLimit => "la réponse ne disait pas clairement qu’aucune solution vérifiée n’a été trouvée",
        MisplacedCause => "la rédaction donnait pour cause de la panne le geste qui l’a réparée",
        UntoldGesture => "la rédaction citait un ticket sans donner le geste qui l’a réparé",
        UnexpectedRead => "le modèle a demandé une nouvelle lecture pendant la correction",
        ExpectedQuestion => "il manquait une précision sur le symptôme et le modèle n’a pas formulé de question exploitable",
        UnsupportedValue => "une valeur technique ou chiffrée ne figure pas dans les passages vérifiés",
        Contact => "la rédaction contenait une adresse ou un lien à ne pas afficher",
        Markup => "la rédaction contenait une balise ou un champ entre chevrons",
        Calls => "trop de recherches pour cette question", Time => "le temps prévu est dépassé", Frozen => "la réponse s’est figée", Silent => "le modèle n’a rien écrit à temps",
        Retries => "le moteur local a échoué plusieurs fois", Empty => "aucune réponse n’a été écrite", Incomplete => "la réponse est restée inachevée",
        UnfinishedSearch => "la recherche annoncée n’a pas donné de réponse vérifiée", Invented => "une référence ne correspondait pas aux extraits vérifiés", Reading => "une lecture des sources n’a pas abouti", Changed => "une source lue a changé entre-temps", Tools => "ses outils de lecture ne sont plus joignables", Engine => "le moteur local n’a pas démarré",
        Component => "le composant s’est arrêté", _ => "le composant a refusé la demande"
    };
}

/// <summary>Figures and codes only, beside the text: Text is empty when Stop is not. TotalMs includes waiting, startup, session creation
/// and cleanup. FirstWordMs measures the first nonblank fragment after the prompt; it can be an announcement later removed before a tool,
/// not the first word of the final answer. The optional trace distinguishes that later fragment.</summary>
internal sealed record RelaisHarnessResult(string Stop, string Text, IReadOnlyList<string> Unverified, int Calls, int Retries, int Refused, double StartMs, double FirstWordMs, double TotalMs)
{
    internal bool Answered => Stop.Length == 0;
    internal bool SearchContinued { get; init; }
    /// <summary>The model said it did something: that was left out of the text, and the person is told.</summary>
    internal bool Claimed { get; init; }
    internal static RelaisHarnessResult Failed(string stop) => new(stop, "", [], 0, 0, 0, 0, 0, 0);
}

/// <summary>Optional diagnostic of a turn or warm-up. Fixed phases, allowed tool names and numbers only: no prompt, answer, arguments,
/// session identifier or credentials. ElapsedMs starts before the wait for the exclusive engine.</summary>
internal sealed record RelaisHarnessTrace(string Phase, double ElapsedMs, int Calls = 0, string Tool = "", string Stop = "", int Characters = 0);

/// <summary>What is started: the component and its engine, with the first arguments of each, and the folder they may write in.</summary>
internal sealed record RelaisHarnessLaunch(string Component, IReadOnlyList<string> ComponentArguments, string Engine, IReadOnlyList<string> EngineArguments, string Weights, string Folder)
{
    /// <summary>How the component starts its tools. The checks may name another server.</summary>
    internal IReadOnlyList<string> Relay { get; init; } = [];
    /// <summary>False for the checks whose server of tools is not the one of the application: nothing tells then that it is there.</summary>
    internal bool OwnTools { get; init; } = true;
}

/// <summary>The host of the component: it starts it with its engine, asks it one question at a time, answers its calls of tools, shows
/// what it writes and ends the question itself when it goes wrong. It never decides what the component may do: its configuration allows
/// the tools of the application and nothing else, and those read or prepare.</summary>
internal sealed class RelaisHarness(Func<RelaisHarnessLaunch> launch, RelaisHarnessLimits? given = null) : IDisposable
{
    internal const string Preparing = "Je prépare OpenCode et le modèle local", Thinking = "OpenCode organise la recherche et la réponse";
    private readonly RelaisHarnessLimits limits = given ?? RelaisHarnessLimits.Default;
    private readonly SemaphoreSlim one = new(1, 1);
    private readonly CancellationTokenSource ended = new();
    private CancellationTokenSource? warming;
    private int waiting;
    private RelaisHarnessServer? engine;
    // Accessed only by the owner of "one". A cancelled prefill can leave both
    // processes alive without the model ever producing a single token.
    private bool awaitingFirstQwen4Prompt;
    private Component? component;
    private System.Threading.Timer? idle;
    private long lastUse;

    /// <summary>Questions that failed in a row, for another reason than the model.</summary>
    internal int Failures { get; private set; }
    /// <summary>It failed too often: the usual path answers until it is turned on again or the application restarts.</summary>
    internal bool Suspended => Failures >= limits.Failures;
    internal void Retry() => Failures = 0;
    /// <summary>For the checks and the diagnostic: whether its processes run.</summary>
    internal bool Running => component is { Child.Alive: true } || engine is { Alive: true };
    /// <summary>The next question goes on from what was read. A generation of the usual path takes the engine back and leaves the component.</summary>
    internal bool Warm => component is { Child.Alive: true } && engine is { Alive: true };
    /// <summary>Whether this model has already read the instructions that go with these tools. Another question is coming: what runs then
    /// stays on for as long as after an answer.</summary>
    internal bool Keep(IReadOnlyList<string> names, string? weights = null)
    {
        if (component is not { Read: true } current || engine is not { Alive: true } running || weights is not null && running.Weights != weights ||
            !running.SameSettings(running.Weights) || !current.Serves(string.Join(',', names), running.Port)) return false;
        Volatile.Write(ref lastUse, Environment.TickCount64);
        return true;
    }
    internal Action<RelaisHarnessTrace>? Trace { get; init; }
    /// <summary>The checks over invented tickets read a draft with the reason of its refusal ("" when kept). The application never
    /// sets it: neither its journal nor its messages hold a rejected draft.</summary>
    internal static Action<string, string, string>? DraftChecked { get; set; }

    private void Report(string phase, Stopwatch clock, int calls = 0, string tool = "", string stop = "", int characters = 0)
    {
        // An optional diagnostic must not turn a successful answer, or its cancellation, into a failure.
        try
        {
            if (phase != "question.pulse") Trace?.Invoke(new(phase, clock.Elapsed.TotalMilliseconds, calls, tool, stop, characters));
            if (!phase.StartsWith("warm.", StringComparison.Ordinal))
                RelaisTurnFacts.Current?.Activity?.Invoke(phase, calls, tool, characters,
                    phase == "question.pulse" ? engine?.CpuMilliseconds : null);
        }
        catch (Exception) { }
    }

    /// <summary>One start of the component: its process, its folder, its tools and the protocol with it.</summary>
    private sealed class Component(RelaisHarnessFolder folder, RelaisMcpHub hub, RelaisHarnessChild child, RelaisAcpClient acp, string names, int port, string policy) : IDisposable
    {
        internal RelaisMcpHub Hub => hub;
        internal RelaisHarnessChild Child => child;
        internal RelaisAcpClient Acp => acp;
        internal string Work => folder.Work;
        internal bool Serves(string tools, int enginePort) => child.Alive && !acp.Closed.IsCompleted && names == tools && port == enginePort && policy == (RelaisChatPolicy.Current?.Fingerprint ?? "");
        /// <summary>The updates of the session being followed, in the order they came.</summary>
        internal Action<string, JsonElement>? Updated { get; set; }
        /// <summary>The model has written a first word from these instructions: it keeps what it read of them.</summary>
        internal bool Read { get; set; }
        public void Dispose()
        {
            hub.Dispose();
            // Closing its input is how it ends by itself, with what it started.
            child.Stop(TimeSpan.FromMilliseconds(1500));
            acp.Dispose();
            folder.Dispose();
        }
    }

    // Interrupt optional work, but allow a shared start to finish. Only the owner may release one.
    private async Task<bool> EnterAsync(TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref waiting);
        try
        {
            try { Volatile.Read(ref warming)?.Cancel(); } catch (ObjectDisposedException) { }
            return await one.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref waiting); }
    }

    private void Leave()
    {
        try
        {
            lastUse = Environment.TickCount64;
            idle ??= new(_ => _ = IdleAsync());
            idle.Change(limits.Idle, Timeout.InfiniteTimeSpan);
        }
        finally { one.Release(); }
    }

    /// <summary>Asks one question. A stop of the person is the only exception thrown for it, with a change of the GLPI session.</summary>
    internal async Task<RelaisHarnessResult> AskAsync(string prompt, string known, RelaisToolbox tools, Action<string> stage, Action<string>? written, CancellationToken ct, string reasoning = "balanced")
    {
        // The application that stops ends the question as the person would.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ended.Token);
        ct = linked.Token;
        var clock = Stopwatch.StartNew();
        Report("question.wait", clock);
        var interactive = RelaisTurnFacts.WaitForModel;
        if (!await EnterAsync(interactive ? Timeout.InfiniteTimeSpan : limits.Engine + limits.Component, ct).ConfigureAwait(false))
        {
            Report("question.stop", clock, stop: RelaisHarnessStop.Time);
            return RelaisHarnessResult.Failed(RelaisHarnessStop.Time) with { TotalMs = clock.Elapsed.TotalMilliseconds };
        }
        try
        {
            Report("question.begin", clock);
            string stop = RelaisHarnessStop.Engine;
            double started = 0;
            bool open = false;
            try
            {
                var current = await StartAsync(tools.AllowedNames, stage, () => { stop = RelaisHarnessStop.Component; Report("engine.ready", clock); }, ct, interactive).ConfigureAwait(false);
                (started, open) = (clock.Elapsed.TotalMilliseconds, true);
                Report("component.ready", clock);
                // The tools are checked before every question: without them, the component would answer all the same.
                stop = RelaisHarnessStop.Tools;
                if (launch().OwnTools)
                {
                    if (interactive)
                    {
                        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        var ready = current.Hub.ReadyAsync(Timeout.InfiniteTimeSpan, connecting.Token);
                        try
                        {
                            if (await Task.WhenAny(ready, current.Acp.Closed).ConfigureAwait(false) != ready ||
                                !await ready.ConfigureAwait(false)) throw new IOException("La liaison avec les outils a été interrompue.");
                        }
                        finally { connecting.Cancel(); }
                    }
                    else if (!await current.Hub.ReadyAsync(limits.Tools, ct).ConfigureAwait(false)) throw new TimeoutException();
                }
                Report("tools.ready", clock);
                stop = RelaisHarnessStop.Component;
                stage(Thinking);
                var result = await TurnAsync(current, prompt, known, tools, stage, written, started, limits.ForQuestion(reasoning), clock, ct).ConfigureAwait(false);
                current.Read |= result.Answered || result.FirstWordMs > 0;
                result = Note(result);
                Report("question.stop", clock, result.Calls, stop: result.Stop, characters: result.Text.Length);
                return result with { TotalMs = clock.Elapsed.TotalMilliseconds };
            }
            // Whatever fails, a folder that is refused as well as a process that ends, leaves the question to the usual path and counts.
            catch (Exception error) when (error is not RelaisScopeChangedException)
            {
                ct.ThrowIfCancellationRequested();
                StopComponent();
                // Nothing uses the model of a component that could not start.
                if (!open || engine is { Alive: false }) StopEngine();
                var result = Note(new(stop, "", [], tools.Calls, 0, 0, started, 0, clock.Elapsed.TotalMilliseconds));
                Report("question.stop", clock, tools.Calls, stop: stop);
                return result with { TotalMs = clock.Elapsed.TotalMilliseconds };
            }
        }
        finally
        {
            if (ct.IsCancellationRequested) Report("question.cancelled", clock);
            Leave();
        }
    }

    /// <summary>Counts a question that failed before it was asked: a component that is no longer the one that was verified.</summary>
    internal async Task<RelaisHarnessResult> FailAsync(string stop, CancellationToken ct)
    {
        if (!await EnterAsync(limits.Engine + limits.Component, ct).ConfigureAwait(false)) return RelaisHarnessResult.Failed(stop);
        try { return Note(RelaisHarnessResult.Failed(stop)); }
        finally { one.Release(); }
    }

    private RelaisHarnessResult Note(RelaisHarnessResult result)
    {
        if (result.Answered) Failures = 0;
        else if (!RelaisHarnessStop.Model(result.Stop)) Failures++;
        if (Suspended) { StopComponent(); StopEngine(); }
        return result;
    }

    /// <summary>Starts the engine and the component ahead of a question and lets the model pre-read their shared instructions.
    /// A question ends the optional prefill, keeps that start and goes on from what was read. Nothing while a question runs, and no error:
    /// the question itself says what fails.</summary>
    internal async Task WarmAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        if (ended.IsCancellationRequested || Suspended || Volatile.Read(ref waiting) > 0 || !await one.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try { await WarmHeldAsync(names, ct).ConfigureAwait(false); }
        finally { Volatile.Write(ref warming, null); Leave(); }
    }

    private async Task WarmHeldAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ended.Token);
        ct = linked.Token;
        // A question can arrive while the shared engine is still starting. Publish the cancellation of its optional prefill now,
        // without cancelling the start itself: the question uses that start and must not wait behind another whole generation.
        using var prefill = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(prefill.Token);
        Volatile.Write(ref warming, prefill);
        if (Volatile.Read(ref waiting) > 0) return;
        var clock = Stopwatch.StartNew();
        bool open = false;
        try
        {
            Report("warm.begin", clock);
            var current = await StartAsync(names, _ => { }, () => Report("warm.engine.ready", clock), ct).ConfigureAwait(false);
            open = true;
            Report("warm.component.ready", clock);
            if (prefill.IsCancellationRequested) { Report("warm.interrupted", clock); return; }
            if (launch().OwnTools && !await current.Hub.ReadyAsync(limits.Tools, prefill.Token).ConfigureAwait(false)) { Report("warm.failed", clock, stop: RelaisHarnessStop.Tools); return; }
            Report("warm.tools.ready", clock);
            limit.CancelAfter(limits.ForQuestion("balanced").Turn);
            var session = await SessionAsync(current, limit.Token).ConfigureAwait(false);
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            current.Updated = (id, update) =>
            {
                if (id != session) return;
                var kind = RelaisAcpClient.Text(update, "sessionUpdate");
                if (kind == "tool_call" || kind == "agent_message_chunk" && update.TryGetProperty("content", out var content)
                    && RelaisAcpClient.Text(content, "type") == "text" && !string.IsNullOrWhiteSpace(RelaisAcpClient.Text(content, "text"))) first.TrySetResult();
            };
            Report("warm.prompt", clock);
            var asked = current.Acp.RequestAsync("session/prompt", Prompt(session, "Message : bonjour"), CancellationToken.None);
            try
            {
                var finished = await Task.WhenAny(first.Task, asked).WaitAsync(limit.Token).ConfigureAwait(false);
                // WhenAny itself succeeds even if the request failed. Observe that result before declaring a completed warm-up.
                if (ReferenceEquals(finished, asked))
                {
                    var result = await asked.ConfigureAwait(false);
                    if (RelaisAcpClient.Text(result, "stopReason") != "end_turn") { Report("warm.failed", clock, stop: RelaisHarnessStop.Refused); return; }
                }
                if (first.Task.IsCompletedSuccessfully) awaitingFirstQwen4Prompt = false;
                current.Read = true;
                Report(first.Task.IsCompleted ? "warm.first" : "warm.complete", clock);
            }
            finally { if (!asked.IsCompleted && !await EndAsync(current, session, asked).ConfigureAwait(false)) StopComponent(); }
        }
        catch (Exception)
        {
            Report(prefill.IsCancellationRequested ? "warm.interrupted" : limit.IsCancellationRequested ? "warm.timeout" : "warm.failed", clock);
            if (!open && !ended.IsCancellationRequested) { StopComponent(); StopEngine(); }
        }
        finally
        {
            if (component is { } warmed) warmed.Updated = null;
        }
    }

    private async Task<Component> StartAsync(IReadOnlyList<string> names, Action<string> stage, Action engineReady, CancellationToken ct, bool interactive = false)
    {
        var asked = launch();
        if (engine is null || engine.Weights != asked.Weights || !engine.SameSettings(asked.Weights) || !await engine.HealthyAsync(ct).ConfigureAwait(false))
        {
            stage(Preparing);
            StopComponent();
            StopEngine();
            // The server's health clock starts only after the previous engine has been handed over.
            using var start = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var startup = interactive ? Timeout.InfiniteTimeSpan : limits.Engine;
            start.CancelAfter(startup);
            engine = await RelaisHarnessServer.StartAsync(asked.Engine, asked.EngineArguments, asked.Weights, startup, start.Token).ConfigureAwait(false);
            awaitingFirstQwen4Prompt = engine.Sampling?.Qwen4 ??
                (RelaisModelCatalog.LanguageForWeights(asked.Weights)?.Style == RelaisPromptStyle.Qwen4);
        }
        engineReady();
        var tools = string.Join(',', names);
        if (component is not null && component.Serves(tools, engine.Port) && (!asked.OwnTools || component.Hub.Ready)) return component;
        stage(Preparing);
        StopComponent();
        return component = await OpenAsync(asked, engine, names, tools, ct, interactive).ConfigureAwait(false);
    }

    private async Task<Component> OpenAsync(RelaisHarnessLaunch asked, RelaisHarnessServer server, IReadOnlyList<string> names, string tools, CancellationToken ct, bool interactive)
    {
        RelaisHarnessFolder? folder = null; RelaisMcpHub? hub = null; RelaisHarnessChild? child = null; RelaisAcpClient? acp = null;
        try
        {
            folder = new(asked.Folder);
            hub = new(RelaisTools.Definitions(names.ToArray()));
            await File.WriteAllTextAsync(folder.ConfigFile, RelaisHarnessConfig.Write(server.Port, RelaisHarnessServer.Context,
                asked.Relay.Count > 0 ? asked.Relay : RelaisMcpRelay.Command(),
                names.Count == 0 ? RelaisHarnessConfig.ReviewInstructions : RelaisHarnessConfig.Instructions, server.Sampling), ct).ConfigureAwait(false);
            child = RelaisHarnessChild.Start(asked.Component, asked.ComponentArguments, folder.Work, folder.Environment(hub.Environment().Append(new(RelaisHarnessConfig.KeyVariable, server.Key))));
            hub.Only(child.Owns);
            Component? opened = null;
            acp = new(child.Output, child.Input, (method, parameters) =>
            {
                if (method == "session/update" && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("update", out var update))
                    Volatile.Read(ref opened)?.Updated?.Invoke(RelaisAcpClient.Text(parameters, "sessionId"), update);
            });
            Volatile.Write(ref opened, new(folder, hub, child, acp, tools, server.Port, RelaisChatPolicy.Current?.Fingerprint ?? ""));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!interactive) limit.CancelAfter(limits.Component);
            try
            {
                var answer = await acp.RequestAsync("initialize", new { protocolVersion = 1, clientCapabilities = new { fs = new { readTextFile = false, writeTextFile = false }, terminal = false } }, limit.Token).ConfigureAwait(false);
                if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("protocolVersion", out var version) || !version.TryGetInt32(out var number) || number != 1)
                    throw new InvalidDataException("Version du protocole inattendue.");
                // The tools start with the first session.
                await SessionAsync(opened, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Le composant n’a pas démarré à temps."); }
            return opened;
        }
        catch
        {
            hub?.Dispose(); child?.Dispose(); acp?.Dispose(); folder?.Dispose();
            throw;
        }
    }

    private static async Task<string> SessionAsync(Component current, CancellationToken ct)
    {
        var answer = await current.Acp.RequestAsync("session/new", new { cwd = current.Work, mcpServers = Array.Empty<object>() }, ct).ConfigureAwait(false);
        return RelaisAcpClient.Text(answer, "sessionId") is { Length: > 0 and <= 200 } id ? id : throw new InvalidDataException("Session absente.");
    }

    private static object Prompt(string session, string text) => new { sessionId = session, prompt = new[] { new { type = "text", text } } };

    // A call of a tool, answered where the question is asked: one at a time, in its own asynchronous flow.
    private sealed record Asked(RelaisMcpCall Call, TaskCompletionSource<RelaisToolOutput> Answer);

    private async Task<RelaisHarnessResult> TurnAsync(Component current, string prompt, string known, RelaisToolbox tools, Action<string> stage, Action<string>? written, double started, RelaisHarnessLimits question, Stopwatch elapsed, CancellationToken ct)
    {
        var events = Channel.CreateUnbounded<object>(new() { SingleReader = true });
        string session;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            if (!RelaisTurnFacts.WaitForModel) limit.CancelAfter(limits.Component);
            try { session = await SessionAsync(current, limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Le composant ne répond plus."); }
        }
        current.Updated = (id, update) => { if (id == session) events.Writer.TryWrite(update); };
        var lost = launch().OwnTools ? current.Hub.Lost : new TaskCompletionSource().Task;
        using var open = current.Hub.Open(session, call =>
        {
            var answer = new TaskCompletionSource<RelaisToolOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
            return events.Writer.TryWrite(new Asked(call, answer)) ? answer.Task : Task.FromResult(new RelaisToolOutput("La question est terminée.", Failed: true));
        });
        var refusedBefore = current.Acp.Refused;
        var clock = Stopwatch.StartNew();
        var active = TimeSpan.Zero;
        var text = new StringBuilder();
        var calls = new HashSet<string>(StringComparer.Ordinal);
        var toolProgress = new Dictionary<string, int>(StringComparer.Ordinal);
        int served = 0, retries = 0;
        bool writing = false, sentence = false, continued = false, correcting = false;
        int whole = 0, wordsForCalls = -1;
        double firstWord = 0;
        string stop = "", answered = "", spare = "";
        bool claimed = false, astray = false, shortened = false;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? broken = null;
        // Its own end only: a question that is stopped is cancelled in the component too.
        var interactive = RelaisTurnFacts.WaitForModel;
        var firstReading = question.FirstReading(awaitingFirstQwen4Prompt);
        var nextCheck = TimeSpan.Zero;
        // Only the explicit, separate ACP thought stream can populate the local viewer.
        // Never parse prompts, private drafts, tool arguments, stdout or answer tokens.
        var notes = new StringBuilder();
        var noteAt = TimeSpan.Zero;
        void FlushNotes(bool end = true)
        {
            try
            {
                var send = RelaisTurnFacts.Current?.ModelNote;
                if (notes.Length != 0) send?.Invoke(notes.ToString());
                if (end) send?.Invoke("");
            }
            catch (Exception) { /* The optional panel must never affect inference. */ }
            notes.Clear();
        }
        awaitingFirstQwen4Prompt = false;
        bool warmingReported = false;
        // What the final text was given, when it is read sentence by sentence, and the message that was really sent.
        var expected = tools is { DraftPositions: not null, AllowedNames.Count: 0, Draft.Mode: not RelaisDraftMode.Question } ? tools.Draft : null;
        var sent = prompt;
        Report("question.prompt", elapsed);
        var asked = current.Acp.RequestAsync("session/prompt", Prompt(session, prompt), CancellationToken.None);
        Task<bool>? more = null;

        void Forget() { if (text.Length > 0) { text.Clear(); written?.Invoke(""); } (writing, sentence, whole, wordsForCalls, astray) = (false, false, 0, -1, false); }
        static int ToolProgress(JsonElement update) => RelaisAcpClient.Text(update, "status") switch { "in_progress" => 1, "completed" or "failed" => 2, _ => 0 };
        // Only whole sentences are shown, as they will stay: what only the application may say is never seen, even for a moment.
        void Show(string piece)
        {
            sentence |= piece.AsSpan().IndexOfAny(".!?…\n") >= 0;
            // After a search-only turn, publish the follow-up only after its sources have been checked.
            if (written is null || continued || correcting || tools.DraftPositions is not null || !sentence || !piece.Any(char.IsWhiteSpace)) return;
            sentence = piece[^1] is '.' or '!' or '?' or '…';
            var shown = RelaisHarnessText.Shown(text.ToString(), tools.Tickets, tools.Knows);
            if (shown.Length > whole && !RelaisHarnessText.OnlyAnnouncesSearch(shown)) written(shown);
            whole = Math.Max(whole, shown.Length);
        }
        async Task TakeAsync(object item)
        {
            if (item is Asked call)
            {
                // Text written before a call announces it, and is not the answer.
                Forget();
                if (correcting)
                {
                    call.Answer.TrySetResult(new("Aucune lecture supplémentaire pendant la correction.", Failed: true));
                    stop = RelaisHarnessStop.UnexpectedRead;
                    return;
                }
                if (++served > question.Calls) { call.Answer.TrySetResult(new("Trop d’appels : répondez avec ce que vous avez.", Failed: true)); stop = RelaisHarnessStop.Calls; return; }
                active = clock.Elapsed;
                string name = RelaisTools.Known(call.Call.Name) ? call.Call.Name : "other";
                Report("tool.begin", elapsed, served, name);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, call.Call.Cancelled);
                var left = question.Turn - clock.Elapsed;
                // Native operations retain their network and scope guards. The time
                // already spent decoding must not cancel the next tool immediately.
                if (!interactive) limit.CancelAfter(left < limits.Tool ? left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1) : limits.Tool);
                var reading = tools.RunAsync(call.Call.Name, call.Call.Arguments, c => stage(c.Step), limit.Token);
                try
                {
                    var output = await reading.WaitAsync(limit.Token).ConfigureAwait(false);
                    call.Answer.TrySetResult(output);
                    Report(output.Failed ? "tool.failed" : "tool.end", elapsed, served, name, characters: output.Text.Length);
                }
                catch (OperationCanceledException)
                {
                    if (!ct.IsCancellationRequested) tools.ReadingFailed();
                    call.Answer.TrySetResult(new("La lecture a pris trop de temps.", Failed: true));
                    // A reading of GLPI that is stopped ends before anything else is read.
                    await Task.WhenAny(reading, Task.Delay(limits.Cancel, CancellationToken.None)).ConfigureAwait(false);
                    Report("tool.cancelled", elapsed, served, name);
                }
                catch (Exception error)
                {
                    // The session of GLPI changed, which ends the question, or something unexpected: the usual path reads in its own way.
                    call.Answer.TrySetResult(new("Lecture impossible.", Failed: true));
                    broken = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                    Report("tool.failed", elapsed, served, name);
                }
                active = clock.Elapsed;
                return;
            }
            var update = (JsonElement)item;
            switch (RelaisAcpClient.Text(update, "sessionUpdate"))
            {
                case "agent_thought_chunk":
                    if (RelaisTurnFacts.Current?.ModelNote is not null && update.TryGetProperty("content", out var note)
                        && note.ValueKind == JsonValueKind.Object && RelaisAcpClient.Text(note, "type") == "text")
                    {
                        var chunk = RelaisAcpClient.Text(note, "text");
                        if (chunk.Length <= 8192) notes.Append(chunk);
                        if (clock.Elapsed >= noteAt || notes.Length >= 1024)
                        {
                            FlushNotes(false);
                            noteAt = clock.Elapsed + TimeSpan.FromMilliseconds(250);
                        }
                    }
                    break;
                case "agent_message_chunk":
                    if (noteAt != TimeSpan.Zero) { FlushNotes(); noteAt = TimeSpan.Zero; }
                    if (!update.TryGetProperty("content", out var content) || RelaisAcpClient.Text(content, "type") != "text") break;
                    var piece = RelaisAcpClient.Text(content, "text");
                    // Empty chunks, thinking and metadata are not progress on the answer. Preserve whitespace in the text, but a
                    // stream of spaces cannot keep a question alive or pretend that the first word was already written.
                    if (!string.IsNullOrWhiteSpace(piece))
                    {
                        active = clock.Elapsed;
                        if (firstWord == 0) { firstWord = clock.Elapsed.TotalMilliseconds; Report("answer.first", elapsed, Math.Max(served, calls.Count)); }
                        int count = Math.Max(served, calls.Count);
                        if (wordsForCalls != count && count > 0) Report("answer.after-tool", elapsed, count);
                        wordsForCalls = count;
                        writing = true;
                    }
                    text.Append(piece);
                    if (text.Length > limits.Answer) stop = RelaisHarnessStop.Incomplete;
                    else Show(piece);
                    // « Vérifiez… Vérifiez… » without end: the model is stopped, and what it already wrote is read as its answer.
                    if (!astray && stop.Length == 0 && expected is not null && text.Length >= 500 && piece.AsSpan().IndexOfAny(".!?…\n") >= 0 && RelaisDraftReview.Astray(text.ToString(), expected))
                    {
                        astray = true;
                        Report("answer.astray", elapsed, Math.Max(served, calls.Count), characters: text.Length);
                        await current.Acp.NotifyAsync("session/cancel", new { sessionId = session }, ct).ConfigureAwait(false);
                    }
                    break;
                case "tool_call":
                    var announced = RelaisAcpClient.Text(update, "toolCallId");
                    if (announced.Length == 0 || !calls.Add(announced)) break;
                    active = clock.Elapsed;
                    toolProgress[announced] = ToolProgress(update);
                    Forget();
                    Report("tool.announced", elapsed, calls.Count);
                    if (calls.Count > question.Calls) stop = RelaisHarnessStop.Calls;
                    break;
                case "tool_call_update":
                    var updated = RelaisAcpClient.Text(update, "toolCallId");
                    int progress = ToolProgress(update);
                    // Apart tools report their end through ACP. Only a forward transition of an already announced tool counts,
                    // never repeated status notifications or an unknown call that the application did not observe.
                    if (!calls.Contains(updated) || progress <= toolProgress.GetValueOrDefault(updated)) break;
                    toolProgress[updated] = progress;
                    active = clock.Elapsed;
                    Report("tool.progress", elapsed, calls.Count);
                    break;
                case "session_info_update":
                    if (!update.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object || !meta.TryGetProperty("opencode/retry", out var retry) || retry.ValueKind != JsonValueKind.Object) break;
                    // What was written before the failure is written again.
                    Forget();
                    if (++retries > limits.Retries) stop = RelaisHarnessStop.Retries;
                    else { active = clock.Elapsed; Report("question.retry", elapsed, Math.Max(served, calls.Count)); }
                    break;
            }
        }

        try
        {
            while (stop.Length == 0 && broken is null)
            {
                // Check the wall-clock guards even when the component fills the queue continuously. Notifications are data to
                // inspect, not permission to postpone cancellation, the overall budget or a lack of useful progress.
                ct.ThrowIfCancellationRequested();
                var now = clock.Elapsed;
                var first = firstWord == 0 && served == 0 && calls.Count == 0 && retries == 0;
                var silence = (writing ? limits.Frozen : first ? firstReading : limits.Reading) - (now - active);
                var left = question.Turn - now;
                if (interactive && now >= nextCheck)
                {
                    if (!asked.IsCompleted && (current.Acp.Closed.IsCompleted || !current.Child.Alive))
                    { stop = RelaisHarnessStop.Component; break; }
                    if (!asked.IsCompleted && engine is not { Alive: true })
                    { stop = RelaisHarnessStop.Engine; break; }
                    Report("question.pulse", elapsed, Math.Max(served, calls.Count), characters: text.Length);
                    nextCheck = now + TimeSpan.FromSeconds(3);
                    if (!warmingReported && !writing && now >= limits.Reading)
                    {
                        warmingReported = true;
                        stage("Le modèle local calcule encore la réponse. Vous pouvez le laisser terminer ou cliquer sur Arrêter.");
                    }
                }
                if (!interactive && left <= TimeSpan.Zero) { stop = RelaisHarnessStop.Time; break; }
                if (!interactive && silence <= TimeSpan.Zero) { stop = writing ? RelaisHarnessStop.Frozen : RelaisHarnessStop.Silent; break; }
                // A single status change explains the longer initial wait. Neither this
                // message nor metadata, whitespace or hidden reasoning restart the clock.
                if (!interactive && first && !warmingReported && firstReading > limits.Reading)
                {
                    if (now < limits.Reading) silence = limits.Reading - now;
                    else
                    {
                        warmingReported = true;
                        stage("Qwen4 prépare sa première réponse sur ce poste. Vous pouvez arrêter la demande.");
                        Report("question.cold-wait", elapsed);
                    }
                }
                if (events.Reader.TryRead(out var item)) { await TakeAsync(item).ConfigureAwait(false); continue; }
                // Everything the component said before its answer was read before it.
                if (asked.IsCompleted)
                {
                    if (events.Reader.TryPeek(out _)) continue;
                    var ending = asked.IsCompletedSuccessfully ? RelaisAcpClient.Text(await asked.ConfigureAwait(false), "stopReason") : "";
                    var raw = text.ToString();
                    // A draft that was stopped, or that reached the longest length, is read up to its last whole sentence rather than lost.
                    shortened = expected is not null && (astray && ending == "cancelled" || ending == "max_tokens") && RelaisDraftReview.Whole(raw).Length > 0;
                    if (shortened) raw = RelaisDraftReview.Whole(raw);
                    else if (ending != "end_turn") break;
                    (answered, claimed) = RelaisHarnessText.Clean(raw, tools.Tickets);
                    var positions = tools.DraftPositions;
                    var finalDraft = positions is not null && tools.AllowedNames.Count == 0 && tools.Action is null;
                    if (claimed && finalDraft && expected is null && current.Acp.Refused == refusedBefore &&
                        RelaisHarnessText.IndependentDraft(raw, answered, positions!))
                    {
                        claimed = false;
                        stage("OpenCode a écarté une annonce d’action. Vérification des phrases citées.");
                    }
                    var draft = positions is null ? answered : RelaisHarnessText.NumberDraft(answered, positions, true);
                    var invalidCitation = draft is null || RelaisHarnessText.Invented(answered, tools.Knows).Count > 0;
                    // Perform the last display checks while ACP still owns the
                    // session. Otherwise an unsupported detail costs a full new search.
                    var issue = claimed && finalDraft ? RelaisHarnessStop.ActionClaim
                        : invalidCitation ? RelaisHarnessStop.Invented
                        : finalDraft ? RelaisHarnessText.DraftStop(answered,
                            RelaisHarnessText.Unverified(answered, tools.Told + "\n" + known).Count) : "";
                    if (finalDraft && issue.Length == 0)
                    {
                        if (tools.ClarificationOnly && (draft != answered || !RelaisHarnessText.Clarification(answered)))
                            issue = RelaisHarnessStop.ExpectedQuestion;
                        else if ((correcting || tools.RequireEvidence) && draft == answered && !RelaisHarnessText.Clarification(answered))
                            issue = RelaisHarnessStop.MissingEvidence;
                    }
                    if (finalDraft && expected is not null)
                    {
                        // A sentence that nothing supports is left out when the others stand without it. The rest is written again.
                        var review = RelaisDraftReview.Review(raw, expected, tools.RequireEvidence || correcting && expected.Positions.Length > 0, correcting);
                        (answered, claimed, issue) = (review.Text, review.Issue == RelaisHarnessStop.ActionClaim, review.Issue);
                        if (issue.Length == 0 && review.Dropped > 0) stage("OpenCode a rédigé la réponse. Les phrases sans appui dans les extraits ont été écartées.");
                        if (review.Spare.Length > 0) spare = review.Spare;
                    }
                    if (DraftChecked is { } observed) observed(issue, sent, raw);
                    // The first text was right and only lacked the gesture: it stands when it is not written again, or when the second one is refused.
                    if (issue.Length > 0 && spare.Length > 0 && (correcting || !interactive || current.Acp.Refused != refusedBefore || tools.Action is not null))
                        (answered, claimed, issue) = (spare, false, "");
                    if (issue.Length > 0)
                    {
                        // Keep the original ACP session and its exact evidence. One correction only,
                        // without another search, a fresh time budget or reusing the rejected prose.
                        var ids = tools.SourceIds;
                        if (correcting || !interactive || claimed && !finalDraft || current.Acp.Refused != refusedBefore || tools.Action is not null ||
                            positions is null && ids.Count == 0)
                        { stop = issue; break; }
                        var allowed = positions is not null ? RelaisHarnessText.DraftInstructions(positions)
                            : "Cite seulement les extraits lus avec les repères " + string.Join(" ", ids.Select(id => "[" + id + "]")) + ".";
                        ct.ThrowIfCancellationRequested();
                        correcting = true;
                        Forget();
                        answered = "";
                        stage(issue switch
                        {
                            RelaisHarnessStop.ActionClaim => "OpenCode reformule la réponse sans annoncer d’action, avec les mêmes extraits.",
                            RelaisHarnessStop.Invented => "OpenCode corrige une référence avec les extraits déjà lus.",
                            RelaisHarnessStop.UnsupportedValue => "OpenCode revérifie une valeur dans les extraits déjà lus.",
                            RelaisHarnessStop.UntoldGesture => "OpenCode complète la réponse avec le geste de réparation, sans nouvelle recherche.",
                            _ => "OpenCode reprend la rédaction avec les mêmes extraits, sans nouvelle recherche."
                        });
                        var correction = issue switch
                        {
                            RelaisHarnessStop.ActionClaim => "Attribue l’intervention passée au suivi ou à la source. Ne déclare aucune action de ta part.",
                            RelaisHarnessStop.UnsupportedValue => "Une valeur est absente des sources. Omets les paramètres, chemins, codes et quantités non cités à l’identique. Ne propose aucune commande.",
                            RelaisHarnessStop.Contact or RelaisHarnessStop.Markup => "Retire les liens, adresses, coordonnées, balises et signatures. Utilise du texte simple.",
                            RelaisHarnessStop.Invented => "Une référence n’a pas pu être vérifiée.",
                            RelaisHarnessStop.MissingEvidence => "Il manque le repère du passage utilisé.",
                            _ => "Donne une réponse courte en français."
                        };
                        claimed = false;
                        active = clock.Elapsed;
                        if (expected is not null)
                        {
                            // The same message in a new session: the engine already read it, and the rejected text is not there to be commented on.
                            session = await SessionAsync(current, ct).ConfigureAwait(false);
                            sent = prompt + "\n" + RelaisHarnessText.Correction(issue, expected);
                            asked = current.Acp.RequestAsync("session/prompt", Prompt(session, sent), CancellationToken.None);
                            Report("question.retry", elapsed, Math.Max(served, calls.Count));
                            continue;
                        }
                        var retry = tools.ClarificationOnly ? RelaisHarnessText.FinalInstructions([], true)
                            + "\nRéécris uniquement cette question. Commence directement par le mot Quel ou À. Termine par ?"
                            : correction + " Réécris la réponse complète et concise sans appel d’outil. "
                            + allowed + " Vérifie chaque affirmation dans son extrait. Retire celles sans appui au lieu de changer leur référence. "
                            + "Sans référence utile, réponds uniquement par une question de clarification sans proposer de manipulation.";
                        asked = current.Acp.RequestAsync("session/prompt", Prompt(session, retry), CancellationToken.None);
                        Report("question.retry", elapsed, Math.Max(served, calls.Count));
                        continue;
                    }
                    // Dropping the citation while keeping an unsupported assertion is not a correction.
                    if (correcting && !finalDraft && !RelaisHarnessText.Clarification(answered) &&
                        !RelaisHarnessAnswer.HasSearchResult(answered, RelaisHarnessText.Numbered(answered, tools.SourceIds).Cited.Count, tools))
                    { stop = RelaisHarnessStop.MissingEvidence; break; }
                    if (!RelaisHarnessText.OnlyAnnouncesSearch(answered)) break;

                    // An ACP end_turn may contain only an announcement. Keep the same question, scope, clock and call budgets.
                    if (continued || correcting || tools.AllowedNames.Count == 0 || Math.Max(served, calls.Count) >= question.Calls) { stop = RelaisHarnessStop.UnfinishedSearch; break; }
                    ct.ThrowIfCancellationRequested();
                    continued = true;
                    Forget();
                    active = clock.Elapsed;
                    asked = current.Acp.RequestAsync("session/prompt", Prompt(session, RelaisHarnessConfig.ContinueSearch), CancellationToken.None);
                    Report("question.continue-search", elapsed, Math.Max(served, calls.Count));
                    continue;
                }
                // The tools end with the component too: which of the two ended is seen a moment later.
                if (lost.IsCompleted) { stop = await Task.WhenAny(current.Acp.Closed, Task.Delay(500, ct)).ConfigureAwait(false) == current.Acp.Closed ? RelaisHarnessStop.Component : RelaisHarnessStop.Tools; break; }
                if (more is null or { IsCompleted: true }) more = events.Reader.WaitToReadAsync(CancellationToken.None).AsTask();
                using var pause = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await Task.WhenAny(asked, more, lost, Task.Delay(interactive ? nextCheck - now : silence < left ? silence : left, pause.Token)).ConfigureAwait(false);
                pause.Cancel();
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested && stop.Length == 0) FlushNotes();
            current.Updated = null;
            events.Writer.TryComplete();
            while (events.Reader.TryRead(out var item)) if (item is Asked late) late.Answer.TrySetResult(new("La question est terminée.", Failed: true));
            // A question that did not end by itself is cancelled; a component that does not end it is stopped.
            if (!asked.IsCompleted && !await EndAsync(current, session, asked).ConfigureAwait(false)) StopComponent();
        }
        if (broken is { SourceException: RelaisScopeChangedException }) broken.Throw();
        if (broken is not null) stop = RelaisHarnessStop.Reading;
        if (stop.Length == 0)
            try
            {
                var ended = RelaisAcpClient.Text(await asked.ConfigureAwait(false), "stopReason");
                // What was read of a text cut short is the answer. A second one that says nothing does not take the first one away either.
                if (shortened) ended = "end_turn";
                if (ended is "max_tokens" or "max_turn_requests" && spare.Length > 0) (answered, ended) = (spare, "end_turn");
                int cited = RelaisHarnessText.Numbered(answered, tools.SourceIds).Cited.Count;
                stop = ended is "max_tokens" or "max_turn_requests" ? RelaisHarnessStop.Incomplete : ended != "end_turn" ? RelaisHarnessStop.Refused : answered.Length == 0 ? RelaisHarnessStop.Empty
                    : continued && !RelaisHarnessAnswer.HasSearchResult(answered, cited, tools) ? RelaisHarnessStop.UnfinishedSearch
                    : !tools.Rests(cited) ? RelaisHarnessStop.Reading
                    : !await tools.CurrentAsync(ct).ConfigureAwait(false) ? RelaisHarnessStop.Changed : "";
            }
            catch (RelaisAcpException) { stop = RelaisHarnessStop.Refused; }
            catch (IOException) { stop = RelaisHarnessStop.Component; }
        written?.Invoke(stop.Length > 0 ? "" : answered);
        if (!RelaisHarnessStop.Model(stop) && stop.Length > 0)
        {
            // A component that ended its question as asked is kept. An engine that is only slow is kept too: it starts again when it says
            // nothing twice in a row. A generation of the usual path takes it back first: what it read is then read again ahead of the next
            // question, once that path has answered (PilotApplication.RelaisDeepAgain).
            if (stop is RelaisHarnessStop.Component or RelaisHarnessStop.Tools or RelaisHarnessStop.Refused) StopComponent();
            if (engine is not null && (Failures > 0 && stop is RelaisHarnessStop.Silent or RelaisHarnessStop.Frozen || !await engine.HealthyAsync(ct).ConfigureAwait(false))) StopEngine();
        }
        // The review already compared each value with the extract that its sentence cites.
        var unverified = stop.Length == 0 && expected is null ? RelaisHarnessText.Unverified(answered, tools.Told + "\n" + known) : [];
        return new(stop, stop.Length == 0 ? answered : "", unverified, Math.Max(served, calls.Count), retries + (correcting ? 1 : 0), current.Acp.Refused - refusedBefore, started, firstWord, started + clock.Elapsed.TotalMilliseconds) { Claimed = claimed, SearchContinued = continued };
    }

    // True once the question ended. The component answers the question it was asked to cancel.
    private async Task<bool> EndAsync(Component current, string session, Task asked)
    {
        try
        {
            using var limit = new CancellationTokenSource(limits.Cancel);
            await current.Acp.NotifyAsync("session/cancel", new { sessionId = session }, limit.Token).ConfigureAwait(false);
            await asked.WaitAsync(limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is IOException or TimeoutException) { return error is RelaisAcpException; }
    }

    private async Task IdleAsync()
    {
        await one.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ended.IsCancellationRequested) return;
            var since = TimeSpan.FromMilliseconds(Environment.TickCount64 - lastUse);
            if (since < limits.Idle) { idle?.Change(limits.Idle - since, Timeout.InfiniteTimeSpan); return; }
            // As a stop asked for: what could not be deleted at once is tried again once the engine is gone too.
            StopComponent(); StopEngine(); RelaisHarnessFolder.Sweep(launch().Folder);
        }
        finally { one.Release(); }
    }

    /// <summary>Stops everything once no question runs, and deletes what an application that was ended left.</summary>
    internal async Task StopAsync(CancellationToken ct = default)
    {
        if (!await EnterAsync(limits.Engine + limits.Component + limits.Turn, ct).ConfigureAwait(false))
            throw new TimeoutException("OpenCode n’a pas pu être arrêté à temps.");
        try { StopComponent(); StopEngine(); RelaisHarnessFolder.Sweep(launch().Folder); }
        finally { one.Release(); }
    }

    private void StopComponent() { component?.Dispose(); component = null; }
    private void StopEngine() { engine?.Dispose(); engine = null; }

    /// <summary>Ends what runs, whatever it does: the application stops.</summary>
    public void Dispose()
    {
        if (ended.IsCancellationRequested) return;
        ended.Cancel();
        idle?.Dispose();
        StopComponent(); StopEngine();
    }
}
