using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

internal enum RelaisHarnessEnginePhase { Prompt, Generate, Total, PromptProgress, GenerationProgress, Cached, CacheSave, CacheRestore, CacheUpdate }

/// <summary>Only measurements may leave the engine's diagnostic pipe. No prompt, path, key, line or exception is retained.</summary>
internal readonly record struct RelaisHarnessEngineMeasure(RelaisHarnessEnginePhase Phase, double ElapsedMs, int Slot, int Task,
    int Tokens, double Milliseconds, double TokensPerSecond, double Progress, int Instance);

/// <summary>Optional observation of the exact numeric log forms of llama.cpp b12921. Ordinary runs still discard the pipe.</summary>
internal sealed class RelaisHarnessEngineDiagnostics
{
    // ggml-org/llama.cpp 08dc1cea9e96f2f6fab5ba0dcb29d5f2b802090d:
    // tools/server/server-context.cpp:750-812,383,1894,4298-4333; server-slot-sched.cpp:271;
    // server-common.h:29-38; common/log.cpp:125-155. LOG_TRC uses INFO (I), with verbosity 4, not a T prefix.
    private const int MaximumLine = 320, MaximumCachedTasks = 256;
    private const string Decimal = @"[0-9]{1,12}\.[0-9]{2}";
    private const string Count = @"[0-9]{1,10}";
    private const string Begin = @"\A(?:(?:[0-9]{1,6}\.[0-5][0-9]\.[0-9]{3}\.[0-9]{3} )?I )?";
    private const string End = @"\r?\z";
    private const string Time = @"(?<ms>" + Decimal + ")";
    private const string Tokens = @"(?<tokens>" + Count + ")";
    private const string Rate = @"(?<rate>" + Decimal + ")";
    private const string Evaluation = " time = +" + Time + " ms / +" + Tokens + @" tokens \( *" + Decimal
        + " ms per token, +" + Rate + @" tokens per second\)";
    private static string Slot(string function) => Begin + "slot +" + function + ": id +(?<slot>" + Count + @") \| task (?<task>-1|" + Count + @") \| ";
    private static Regex Form(string body) => new(body + End, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(50));
    private static readonly (RelaisHarnessEnginePhase Phase, Regex Pattern)[] Forms =
    [
        (RelaisHarnessEnginePhase.Prompt, Form(Slot("print_timing") + "prompt eval" + Evaluation)),
        (RelaisHarnessEnginePhase.Generate, Form(Slot("print_timing") + " +eval" + Evaluation)),
        (RelaisHarnessEnginePhase.Total, Form(Slot("print_timing") + " +total time = +" + Time + " ms / +" + Tokens + " tokens")),
        (RelaisHarnessEnginePhase.PromptProgress, Form(Slot("print_timing") + "prompt processing, n_tokens = +" + Tokens
            + ", progress = (?<progress>" + Decimal + "), t = +(?<seconds>" + Decimal + ") s / " + Rate + " tokens per second")),
        (RelaisHarnessEnginePhase.GenerationProgress, Form(Slot("print_timing") + "n_gen = +" + Tokens
            + ", tg = +" + Rate + " t/s, tg_3s = +" + Decimal + " t/s")),
        (RelaisHarnessEnginePhase.Cached, Form(Slot("update_slots") + "cached n_tokens = " + Tokens
            + @", memory_seq_rm \[(?<position>-?" + Count + @"), end\)")),
        (RelaisHarnessEnginePhase.CacheSave, Form(Slot("prompt_save") + "prompt cache save took " + Time + " ms")),
        (RelaisHarnessEnginePhase.CacheRestore, Form(Begin + "srv +load: slot (?<slot>" + Count + "): prompt cache restore took " + Time + " ms")),
        (RelaisHarnessEnginePhase.CacheUpdate, Form(Begin + "srv +update_promp: prompt cache update took " + Time + " ms"))
    ];

    private static readonly AsyncLocal<Observation?> Current = new();
    private static int nextInstance;
    private readonly Observation? observation;
    private readonly bool observeCuda;
    private readonly RelaisCudaRuntime.OffloadEvidence evidence = new();
    private volatile bool offloaded;
    internal bool Offloaded => offloaded;
    internal bool CaptureTimings => observation is not null;
    private readonly int instance = Interlocked.Increment(ref nextInstance);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly HashSet<(int Slot, int Task)> cached = [];

    private RelaisHarnessEngineDiagnostics(Observation? observation, bool cuda) => (this.observation, observeCuda) = (observation, cuda);

    internal static IDisposable Observe(Action<RelaisHarnessEngineMeasure> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var scope = new Observation(observer, Current.Value);
        Current.Value = scope;
        return scope;
    }

    /// <summary>A captured process remains attached to this scope only; disposal also revokes inherited async flows.</summary>
    internal static RelaisHarnessEngineDiagnostics? Capture(bool cuda = false) => Active(Current.Value) is { } scope ? new(scope, cuda) : cuda ? new(null, true) : null;

    private static Observation? Active(Observation? scope)
    {
        while (scope is not null && !scope.Alive) scope = scope.Previous;
        return scope;
    }

    private sealed class Observation(Action<RelaisHarnessEngineMeasure> observer, Observation? previous) : IDisposable
    {
        private readonly object gate = new();
        private Action<RelaisHarnessEngineMeasure>? callback = observer;
        internal Observation? Previous { get; } = previous;
        internal bool Alive { get { lock (gate) return callback is not null; } }

        internal void Send(RelaisHarnessEngineMeasure measure)
        {
            // Disposal waits for an in-flight callback; none may begin once it has returned.
            lock (gate)
            {
                try { callback?.Invoke(measure); }
                catch { /* Diagnostics cannot fail or expose an exception to the child process. */ }
            }
        }

        public void Dispose()
        {
            lock (gate) callback = null;
            if (ReferenceEquals(Current.Value, this)) Current.Value = Active(Previous);
        }
    }

    /// <summary>Always drains the pipe, including after observation ends. Its only persistent state consists of numbers.</summary>
    internal async Task DrainAsync(Stream stream)
    {
        var buffer = new byte[1024];
        var line = new char[MaximumLine];
        int length = 0;
        bool ignored = false;
        void Close()
        {
            if (!ignored && length > 0 && (observeCuda && !offloaded || observation?.Alive == true))
            {
                try
                {
                    var text = new string(line, 0, length);
                    if (observeCuda && !offloaded) { evidence.Read(text); offloaded = evidence.Confirmed; }
                    if (observation?.Alive == true) Parse(text);
                }
                catch (RegexMatchTimeoutException) { }
            }
            Array.Clear(line);
            length = 0;
            ignored = false;
        }

        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                if (observation?.Alive != true && (!observeCuda || offloaded))
                {
                    Array.Clear(line);
                    Array.Clear(buffer);
                    length = 0;
                    ignored = true;
                    continue;
                }
                for (int i = 0; i < read; i++)
                {
                    byte value = buffer[i];
                    if (value == '\n') Close();
                    else if (ignored) continue;
                    else if (length == MaximumLine || value > 126 || value < 32 && value != '\r')
                    {
                        Array.Clear(line);
                        length = 0;
                        ignored = true; // Never attempt the suffix of a long or non-ASCII line, even after a CR.
                    }
                    else line[length++] = (char)value;
                }
                Array.Clear(buffer);
            }
            Close();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally
        {
            Array.Clear(buffer);
            Array.Clear(line);
            cached.Clear();
        }
    }

    private void Parse(string line)
    {
        foreach (var (phase, pattern) in Forms)
        {
            var match = pattern.Match(line);
            if (!match.Success) continue;
            if (!Integer(match, "slot", -1, out int slot) || !Integer(match, "task", -1, out int task)
                || !Integer(match, "tokens", 0, out int tokens) || !Integer(match, "position", 0, out _)
                || !Number(match, "ms", out double ms) || !Number(match, "seconds", out double seconds)
                || !Number(match, "rate", out double rate) || !Number(match, "progress", out double progress)
                || progress > 1 || tokens < 0) return;
            if (phase is RelaisHarnessEnginePhase.Prompt or RelaisHarnessEnginePhase.Generate or RelaisHarnessEnginePhase.Total
                or RelaisHarnessEnginePhase.PromptProgress or RelaisHarnessEnginePhase.GenerationProgress or RelaisHarnessEnginePhase.Cached)
                if (slot < 0 || task < 0) return;

            // Later iterations include the tokens just evaluated. Only the first value is n_prompt_cached.
            // Saturation stops collecting cache counts instead of evicting and accidentally accepting an old duplicate.
            if (phase == RelaisHarnessEnginePhase.Cached && (cached.Count >= MaximumCachedTasks || !cached.Add((slot, task)))) return;
            observation?.Send(new(phase, clock.Elapsed.TotalMilliseconds, slot, task, tokens,
                phase == RelaisHarnessEnginePhase.PromptProgress ? seconds * 1000 : ms, rate, progress, instance));
            return;
        }
    }

    private static bool Integer(Match match, string name, int missing, out int value)
    {
        var group = match.Groups[name];
        value = missing;
        return !group.Success || int.TryParse(group.ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool Number(Match match, string name, out double value)
    {
        var group = match.Groups[name];
        value = 0;
        return !group.Success || double.TryParse(group.ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value) && value >= 0;
    }
}
