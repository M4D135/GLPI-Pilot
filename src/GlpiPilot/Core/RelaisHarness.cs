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
    public TimeSpan Turn { get; init; } = TimeSpan.FromSeconds(90);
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
    public int Calls { get; init; } = 4;
    /// <summary>Requests the component may make again after a failure of the engine: the next one ends the question.</summary>
    public int Retries { get; init; } = 1;
    public int Answer { get; init; } = 6000;
    /// <summary>Questions in a row that fail before no other is asked.</summary>
    public int Failures { get; init; } = 3;

    // Reasoning changes the bound for this question, never the safeguards of a host used by another one. The established deep
    // path retains its four-call, 90-second guard; the fast path stops sooner. Startup keeps its separate existing timeouts.
    internal RelaisHarnessLimits ForQuestion(string reasoning) => reasoning == "fast"
        ? this with { Calls = Math.Min(Calls, 2), Turn = Turn < TimeSpan.FromSeconds(60) ? Turn : TimeSpan.FromSeconds(60) }
        : this;
}

/// <summary>Why a question ended without an answer.</summary>
internal static class RelaisHarnessStop
{
    internal const string Calls = "calls", Time = "time", Frozen = "frozen", Silent = "silent", Retries = "retries", Empty = "empty", Incomplete = "incomplete",
        Invented = "invented", Reading = "reading", Changed = "changed", Tools = "tools", Engine = "engine", Component = "component", Refused = "refused";
    /// <summary>The model or a reading is what failed, not the component: the next question may well succeed.</summary>
    internal static bool Model(string stop) => stop is Calls or Empty or Incomplete or Invented or Reading or Changed;
    internal static string Told(string stop) => stop switch
    {
        Calls => "trop de recherches pour cette question", Time => "le temps prévu est dépassé", Frozen => "la réponse s’est figée", Silent => "le modèle n’a rien écrit à temps",
        Retries => "le moteur local a échoué plusieurs fois", Empty => "aucune réponse n’a été écrite", Incomplete => "la réponse est restée inachevée",
        Invented => "la réponse citait un ticket qui n’a pas été lu", Reading => "une lecture des tickets n’a pas abouti", Changed => "une fiche lue a changé entre-temps", Tools => "ses outils de lecture ne sont plus joignables", Engine => "le moteur local n’a pas démarré",
        Component => "le composant s’est arrêté", _ => "le composant a refusé la demande"
    };
}

/// <summary>Figures and codes only, beside the text: Text is empty when Stop is not.</summary>
internal sealed record RelaisHarnessResult(string Stop, string Text, IReadOnlyList<string> Unverified, int Calls, int Retries, int Refused, double StartMs, double FirstWordMs, double TotalMs)
{
    internal bool Answered => Stop.Length == 0;
    /// <summary>The model said it did something: that was left out of the text, and the person is told.</summary>
    internal bool Claimed { get; init; }
    internal static RelaisHarnessResult Failed(string stop) => new(stop, "", [], 0, 0, 0, 0, 0, 0);
}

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
    private RelaisHarnessServer? engine;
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

    /// <summary>One start of the component: its process, its folder, its tools and the protocol with it.</summary>
    private sealed class Component(RelaisHarnessFolder folder, RelaisMcpHub hub, RelaisHarnessChild child, RelaisAcpClient acp, string names, int port) : IDisposable
    {
        internal RelaisMcpHub Hub => hub;
        internal RelaisHarnessChild Child => child;
        internal RelaisAcpClient Acp => acp;
        internal string Work => folder.Work;
        internal bool Serves(string tools, int enginePort) => child.Alive && !acp.Closed.IsCompleted && names == tools && port == enginePort;
        /// <summary>The updates of the session being followed, in the order they came.</summary>
        internal Action<string, JsonElement>? Updated { get; set; }
        public void Dispose()
        {
            hub.Dispose();
            // Closing its input is how it ends by itself, with what it started.
            child.Stop(TimeSpan.FromMilliseconds(1500));
            acp.Dispose();
            folder.Dispose();
        }
    }

    /// <summary>Asks one question. A stop of the person is the only exception thrown for it, with a change of the GLPI session.</summary>
    internal async Task<RelaisHarnessResult> AskAsync(string prompt, string known, RelaisToolbox tools, Action<string> stage, Action<string>? written, CancellationToken ct, string reasoning = "balanced")
    {
        // The application that stops ends the question as the person would.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ended.Token);
        ct = linked.Token;
        try { Volatile.Read(ref warming)?.Cancel(); } catch (ObjectDisposedException) { }
        await one.WaitAsync(ct).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        try
        {
            string stop = RelaisHarnessStop.Engine;
            double started = 0;
            bool open = false;
            try
            {
                var current = await StartAsync(RelaisToolbox.Names, stage, () => stop = RelaisHarnessStop.Component, ct).ConfigureAwait(false);
                (started, open) = (clock.Elapsed.TotalMilliseconds, true);
                // The tools are checked before every question: without them, the component would answer all the same.
                stop = RelaisHarnessStop.Tools;
                if (launch().OwnTools && !await current.Hub.ReadyAsync(limits.Tools, ct).ConfigureAwait(false)) throw new TimeoutException();
                stop = RelaisHarnessStop.Component;
                stage(Thinking);
                return Note(await TurnAsync(current, prompt, known, tools, stage, written, started, limits.ForQuestion(reasoning), ct).ConfigureAwait(false));
            }
            // Whatever fails, a folder that is refused as well as a process that ends, leaves the question to the usual path and counts.
            catch (Exception error) when (error is not RelaisScopeChangedException)
            {
                ct.ThrowIfCancellationRequested();
                StopComponent();
                // Nothing uses the model of a component that could not start.
                if (!open || engine is { Alive: false }) StopEngine();
                return Note(new(stop, "", [], tools.Calls, 0, 0, started, 0, clock.Elapsed.TotalMilliseconds));
            }
        }
        finally
        {
            lastUse = Environment.TickCount64;
            idle ??= new(_ => _ = IdleAsync());
            idle.Change(limits.Idle, Timeout.InfiniteTimeSpan);
            one.Release();
        }
    }

    /// <summary>Counts a question that failed before it was asked: a component that is no longer the one that was verified.</summary>
    internal async Task<RelaisHarnessResult> FailAsync(string stop, CancellationToken ct)
    {
        await one.WaitAsync(ct).ConfigureAwait(false);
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

    /// <summary>Starts the engine and the component ahead of a question and has the model read what every question starts with, which is
    /// most of the wait for a first word. A question ends it, and goes on from what was read. Nothing while a question runs, and no error:
    /// the question itself says what fails.</summary>
    internal async Task WarmAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        if (ended.IsCancellationRequested || Suspended || !await one.WaitAsync(0, ct).ConfigureAwait(false)) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ended.Token);
        ct = linked.Token;
        bool open = false;
        try
        {
            var current = await StartAsync(names, _ => { }, () => { }, ct).ConfigureAwait(false);
            open = true;
            if (launch().OwnTools && !await current.Hub.ReadyAsync(limits.Tools, ct).ConfigureAwait(false)) return;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(limits.Turn);
            Volatile.Write(ref warming, limit);
            var session = await SessionAsync(current, limit.Token).ConfigureAwait(false);
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            current.Updated = (id, update) => { if (id == session && RelaisAcpClient.Text(update, "sessionUpdate") is "agent_message_chunk" or "tool_call") first.TrySetResult(); };
            var asked = current.Acp.RequestAsync("session/prompt", Prompt(session, "Message : bonjour"), CancellationToken.None);
            try { await Task.WhenAny(first.Task, asked).WaitAsync(limit.Token).ConfigureAwait(false); }
            finally { if (!asked.IsCompleted && !await EndAsync(current, session, asked).ConfigureAwait(false)) StopComponent(); }
        }
        catch (Exception) { if (!open && !ended.IsCancellationRequested) { StopComponent(); StopEngine(); } }
        finally
        {
            Volatile.Write(ref warming, null);
            if (component is { } warmed) warmed.Updated = null;
            lastUse = Environment.TickCount64;
            idle ??= new(_ => _ = IdleAsync());
            idle.Change(limits.Idle, Timeout.InfiniteTimeSpan);
            one.Release();
        }
    }

    private async Task<Component> StartAsync(IReadOnlyList<string> names, Action<string> stage, Action engineReady, CancellationToken ct)
    {
        var asked = launch();
        if (engine is null || engine.Weights != asked.Weights || !await engine.HealthyAsync(ct).ConfigureAwait(false))
        {
            stage(Preparing);
            StopComponent();
            StopEngine();
            engine = await RelaisHarnessServer.StartAsync(asked.Engine, asked.EngineArguments, asked.Weights, limits.Engine, ct).ConfigureAwait(false);
        }
        engineReady();
        var tools = string.Join(',', names);
        if (component is not null && component.Serves(tools, engine.Port) && (!asked.OwnTools || component.Hub.Ready)) return component;
        stage(Preparing);
        StopComponent();
        return component = await OpenAsync(asked, engine, names, tools, ct).ConfigureAwait(false);
    }

    private async Task<Component> OpenAsync(RelaisHarnessLaunch asked, RelaisHarnessServer server, IReadOnlyList<string> names, string tools, CancellationToken ct)
    {
        RelaisHarnessFolder? folder = null; RelaisMcpHub? hub = null; RelaisHarnessChild? child = null; RelaisAcpClient? acp = null;
        try
        {
            folder = new(asked.Folder);
            hub = new(RelaisTools.Definitions(names.ToArray()));
            await File.WriteAllTextAsync(folder.ConfigFile, RelaisHarnessConfig.Write(server.Port, RelaisHarnessServer.Context, asked.Relay.Count > 0 ? asked.Relay : RelaisMcpRelay.Command()), ct).ConfigureAwait(false);
            child = RelaisHarnessChild.Start(asked.Component, asked.ComponentArguments, folder.Work, folder.Environment(hub.Environment().Append(new(RelaisHarnessConfig.KeyVariable, server.Key))));
            hub.Only(child.Owns);
            Component? opened = null;
            acp = new(child.Output, child.Input, (method, parameters) =>
            {
                if (method == "session/update" && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("update", out var update))
                    Volatile.Read(ref opened)?.Updated?.Invoke(RelaisAcpClient.Text(parameters, "sessionId"), update);
            });
            Volatile.Write(ref opened, new(folder, hub, child, acp, tools, server.Port));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(limits.Component);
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

    private async Task<RelaisHarnessResult> TurnAsync(Component current, string prompt, string known, RelaisToolbox tools, Action<string> stage, Action<string>? written, double started, RelaisHarnessLimits question, CancellationToken ct)
    {
        var events = Channel.CreateUnbounded<object>(new() { SingleReader = true });
        string session;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(limits.Component);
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
        int served = 0, retries = 0;
        bool writing = false, sentence = false;
        int whole = 0;
        double firstWord = 0;
        string stop = "";
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? broken = null;
        // Its own end only: a question that is stopped is cancelled in the component too.
        var asked = current.Acp.RequestAsync("session/prompt", Prompt(session, prompt), CancellationToken.None);
        Task<bool>? more = null;

        void Forget() { if (text.Length > 0) { text.Clear(); written?.Invoke(""); } (writing, sentence, whole) = (false, false, 0); }
        // Only whole sentences are shown, as they will stay: what only the application may say is never seen, even for a moment.
        void Show(string piece)
        {
            sentence |= piece.AsSpan().IndexOfAny(".!?…\n") >= 0;
            if (written is null || !sentence || !piece.Any(char.IsWhiteSpace)) return;
            sentence = piece[^1] is '.' or '!' or '?' or '…';
            var shown = RelaisHarnessText.Shown(text.ToString(), tools.Tickets, tools.Knows);
            if (shown.Length > whole) written(shown);
            whole = Math.Max(whole, shown.Length);
        }
        async Task TakeAsync(object item)
        {
            active = clock.Elapsed;
            if (item is Asked call)
            {
                // Text written before a call announces it, and is not the answer.
                Forget();
                if (++served > question.Calls) { call.Answer.TrySetResult(new("Trop d’appels : répondez avec ce que vous avez.", Failed: true)); stop = RelaisHarnessStop.Calls; return; }
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, call.Call.Cancelled);
                var left = question.Turn - clock.Elapsed;
                limit.CancelAfter(left < limits.Tool ? left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1) : limits.Tool);
                var reading = tools.RunAsync(call.Call.Name, call.Call.Arguments, c => stage(c.Step), limit.Token);
                try { call.Answer.TrySetResult(await reading.WaitAsync(limit.Token).ConfigureAwait(false)); }
                catch (OperationCanceledException)
                {
                    if (!ct.IsCancellationRequested) tools.ReadingFailed();
                    call.Answer.TrySetResult(new("La lecture a pris trop de temps.", Failed: true));
                    // A reading of GLPI that is stopped ends before anything else is read.
                    await Task.WhenAny(reading, Task.Delay(limits.Cancel, CancellationToken.None)).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    // The session of GLPI changed, which ends the question, or something unexpected: the usual path reads in its own way.
                    call.Answer.TrySetResult(new("Lecture impossible.", Failed: true));
                    broken = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                }
                active = clock.Elapsed;
                return;
            }
            var update = (JsonElement)item;
            switch (RelaisAcpClient.Text(update, "sessionUpdate"))
            {
                case "agent_message_chunk":
                    if (!update.TryGetProperty("content", out var content) || RelaisAcpClient.Text(content, "type") != "text") break;
                    if (firstWord == 0) firstWord = clock.Elapsed.TotalMilliseconds;
                    writing = true;
                    var piece = RelaisAcpClient.Text(content, "text");
                    text.Append(piece);
                    if (text.Length > limits.Answer) stop = RelaisHarnessStop.Incomplete;
                    else Show(piece);
                    break;
                case "tool_call":
                    Forget();
                    calls.Add(RelaisAcpClient.Text(update, "toolCallId"));
                    if (calls.Count > question.Calls) stop = RelaisHarnessStop.Calls;
                    break;
                case "session_info_update":
                    if (!update.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object || !meta.TryGetProperty("opencode/retry", out var retry) || retry.ValueKind != JsonValueKind.Object) break;
                    // What was written before the failure is written again.
                    Forget();
                    if (++retries > limits.Retries) stop = RelaisHarnessStop.Retries;
                    break;
            }
        }

        try
        {
            while (stop.Length == 0 && broken is null)
            {
                if (events.Reader.TryRead(out var item)) { await TakeAsync(item).ConfigureAwait(false); continue; }
                // Everything the component said before its answer was read before it.
                if (asked.IsCompleted) { if (events.Reader.TryPeek(out _)) continue; break; }
                ct.ThrowIfCancellationRequested();
                // The tools end with the component too: which of the two ended is seen a moment later.
                if (lost.IsCompleted) { stop = await Task.WhenAny(current.Acp.Closed, Task.Delay(500, ct)).ConfigureAwait(false) == current.Acp.Closed ? RelaisHarnessStop.Component : RelaisHarnessStop.Tools; break; }
                var silence = (writing ? limits.Frozen : limits.Reading) - (clock.Elapsed - active);
                var left = question.Turn - clock.Elapsed;
                if (left <= TimeSpan.Zero) { stop = RelaisHarnessStop.Time; break; }
                if (silence <= TimeSpan.Zero) { stop = writing ? RelaisHarnessStop.Frozen : RelaisHarnessStop.Silent; break; }
                if (more is null or { IsCompleted: true }) more = events.Reader.WaitToReadAsync(CancellationToken.None).AsTask();
                using var pause = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await Task.WhenAny(asked, more, lost, Task.Delay(silence < left ? silence : left, pause.Token)).ConfigureAwait(false);
                pause.Cancel();
            }
        }
        finally
        {
            current.Updated = null;
            events.Writer.TryComplete();
            while (events.Reader.TryRead(out var item)) if (item is Asked late) late.Answer.TrySetResult(new("La question est terminée.", Failed: true));
            // A question that did not end by itself is cancelled; a component that does not end it is stopped.
            if (!asked.IsCompleted && !await EndAsync(current, session, asked).ConfigureAwait(false)) StopComponent();
        }
        if (broken is { SourceException: RelaisScopeChangedException }) broken.Throw();
        if (broken is not null) stop = RelaisHarnessStop.Reading;
        var answered = "";
        bool claimed = false;
        if (stop.Length == 0)
            try
            {
                var ended = RelaisAcpClient.Text(await asked.ConfigureAwait(false), "stopReason");
                (answered, claimed) = RelaisHarnessText.Clean(text.ToString(), tools.Tickets);
                stop = ended is "max_tokens" or "max_turn_requests" ? RelaisHarnessStop.Incomplete : ended != "end_turn" ? RelaisHarnessStop.Refused : answered.Length == 0 ? RelaisHarnessStop.Empty
                    : RelaisHarnessText.Invented(answered, tools.Knows).Count > 0 ? RelaisHarnessStop.Invented
                    : !tools.Rests(RelaisHarnessText.Numbered(answered, tools.Tickets.Select(t => t.Id).ToList()).Cited.Count) ? RelaisHarnessStop.Reading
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
        var unverified = stop.Length == 0 ? RelaisHarnessText.Unverified(answered, tools.Told + "\n" + known) : [];
        return new(stop, stop.Length == 0 ? answered : "", unverified, Math.Max(served, calls.Count), retries, current.Acp.Refused - refusedBefore, started, firstWord, started + clock.Elapsed.TotalMilliseconds) { Claimed = claimed };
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
        await one.WaitAsync(ct).ConfigureAwait(false);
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
