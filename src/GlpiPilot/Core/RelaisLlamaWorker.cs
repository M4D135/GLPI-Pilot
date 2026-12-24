using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>What llama-completion reads from its command line and prompt file for one generation of <see cref="RelaisLocalModel"/>.
/// A null suffix formats the prompt with the template of the weights, as without --jinja. Stable is the head of Prompt that the
/// application declares constant: the only text whose engine state may outlive the request.
/// Plain asks for what the model writes and nothing else, without the output of llama-completion to reproduce: the head is then read
/// again from its exact length, and an empty Stable declares the instructions alone. No token to write reads that head and keeps it.
/// Streamed sends each piece of the answer as soon as it is written.
/// Thought lets the model write that many tokens of reflection first, in the block that the suffix opens. No grammar holds them, the reply
/// never returns them, and Close ends the block where the model did not. Reflected sends each piece of them, apart from those of the answer.
/// Choices are the two words between which the answer is one: the reply tells how much the model prefers the first.
/// Texts asks for their vectors instead, with Weights as the model of the search by meaning: one vector of signed bytes per text.</summary>
internal sealed record RelaisLlamaRequest(string Weights, string System, string Prompt, string? Suffix, string? Grammar, string? Stop,
    int Tokens, int Threads, int BatchThreads, int Batch, int MicroBatch, string? Stable = null, bool Plain = false, bool Streamed = false,
    string[]? Texts = null, RelaisSamplingProfile? Sampling = null, string? ReasoningEffort = null,
    // Passages asks for the score of one question against each of them, with Weights as the reranker. Four bytes per score, in
    // the order of the passages: the reranker never writes.
    string? Question = null, string[]? Passages = null, int Thought = 0, string Close = "",
    string[]? Choices = null,
    // The turns of Gemma 4 around the instructions and the request, in place of ChatML.
    bool Gemma = false, bool Reflected = false);

/// <summary>"ok" with the bytes llama-completion would print, those the model wrote for a plain request, the vectors asked for or the scores of a reranking,
/// "context-full" or "token-limit" for an incomplete answer (the second holds what was written until then), "declined" for a refusal (AllocationFailed when memory may return),
/// "unsupported" for incompatible weights, or "cancelled" when the
/// parent asked the engine to stop. Besides the output, numbers only: NeededBytes and FreeBytes tell why the model does not fit on the
/// chip, ReusedTokens came from a snapshot of the constant head,
/// SnapshotBytes and SnapshotHash describe that snapshot, and Leftover counts the tokens found in the working sequence when the
/// request arrived.</summary>
internal sealed record RelaisLlamaReply(string Status, byte[] Output, bool Loaded = false, double LoadMs = 0, int PromptTokens = 0,
    double PromptMs = 0, int GeneratedTokens = 0, double GenerationMs = 0, double FirstOutputMs = 0, int ReusedTokens = 0,
    long SnapshotBytes = 0, long SnapshotHash = 0, int Leftover = 0, double CacheMs = 0, bool Cuda = false, bool Graphics = false,
    int ThoughtTokens = 0, bool ThoughtCut = false, double? Preference = null, bool AllocationFailed = false,
    long NeededBytes = 0, long FreeBytes = 0);

internal interface IRelaisLlamaEngine
{
    /// <summary>The token is cancelled when the parent asks to stop: the engine then answers "cancelled" and keeps its model.
    /// The pieces of a streamed answer, and those of a reflection to show, are given as they are written, before the reply.</summary>
    RelaisLlamaReply Generate(RelaisLlamaRequest request, Action<byte[]> piece, Action<byte[]> thought, CancellationToken cancel);
    /// <summary>Forgets the last request, answered or failed, before the next one. Snapshots of constant heads stay.</summary>
    void Clear();
}

/// <summary>The graphics chip of this computer would write more slowly than its processor.</summary>
internal sealed class RelaisSlowChipException(Exception inner) : IOException("La puce graphique ne convient pas.", inner);

/// <summary>A private child of the application that keeps one llama.cpp model loaded between generations. Requests and outputs
/// cross its inherited anonymous pipes only; it ends with the application.</summary>
internal sealed class RelaisLlamaWorker : IDisposable
{
    internal const string Switch = "--relais-llama-worker";
    private const string ParentLifetime = "GLPIPILOT_LLAMA_OWNER";
    internal const int MaximumFrame = 4 * 1024 * 1024;
    private const int SlowChip = 69; // the exit code of an engine started on such a chip
    internal static readonly byte[] Ready = "relais-llama/1"u8.ToArray();
    // Written by the parent while it waits for a reply. Never JSON, so never taken for a request.
    private static readonly byte[] CancelFrame = "annuler"u8.ToArray();
    // The first byte of a frame that carries a piece of a streamed answer or of a reflection, in UTF-8. A reply is JSON and never starts with either.
    private const byte PieceMark = 1, ThoughtMark = 2;
    private static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(30);
    /// <summary>How long a cancelled engine has to answer before it is killed.</summary>
    internal static readonly TimeSpan CancelLimit = TimeSpan.FromMilliseconds(500);
    // A graphics chip stops between two groups of tokens only. Loading its model again would take far longer than this.
    private static readonly TimeSpan ChipCancelLimit = TimeSpan.FromSeconds(4);
    private TimeSpan cancelLimit = CancelLimit;
    private static bool hostReady;
    private readonly Process process;
    private bool disposed;
    private volatile bool killed;
    /// <summary>Completes once a cancelled request has its reply or the engine was killed. The next request waits for it.</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;
    /// <summary>False once the engine was killed or stopped: it cannot serve another request.</summary>
    internal bool Alive => !killed && !disposed && !process.HasExited;
    /// <summary>For the checks: how the last cancelled request ended, the status the engine answered or "killed".</summary>
    internal string? Stopped { get; private set; }
    /// <summary>For the checks: the peak working set of the engine process so far, zero once it stopped.</summary>
    internal long PeakMemory
    {
        get
        {
            try { process.Refresh(); return process.HasExited ? 0 : process.PeakWorkingSet64; }
            catch (InvalidOperationException) { return 0; }
        }
    }

    private RelaisLlamaWorker(Process process) => this.process = process;
    // For the checks: the two pipes that carry requests and outputs, whose access lists the Windows CI reads.
    internal Stream[] Pipes => [process.StandardInput.BaseStream, process.StandardOutput.BaseStream];

    internal static bool TryRunBundled(string[] args, out int exitCode)
    {
        hostReady = true;
        exitCode = 0;
        bool chip = args.Length is 4 or 5 && args[2] == RelaisGraphicsRuntime.Device;
        if (args.Length is not (2 or 3) && !chip || args[0] != Switch || args.Length == 3 && args[2] != RelaisCudaRuntime.Device) return false;
        exitCode = ServeOwned(() => new RelaisLlamaNative(args[1], cuda: args.Length == 3, graphics: chip ? args[3] : null, anyChip: args.Length == 5));
        return true;
    }

    /// <summary>Null when this host or this pack cannot run the resident engine: the short process answers.</summary>
    internal static Task<RelaisLlamaWorker?> ForPackAsync(string packRoot, CancellationToken ct) => ForPackAsync(packRoot, Stream.Null, ct);

    /// <summary>The checks pass their error stream, for synthetic requests only, to show why an engine stopped, and may name another
    /// host executable: the application as the pack publishes it.</summary>
    internal static async Task<RelaisLlamaWorker?> ForPackAsync(string packRoot, Stream diagnostics, CancellationToken ct, string? host = null, bool cuda = false, bool graphics = false)
    {
        string bin = Path.GetFullPath(Path.GetDirectoryName(RelaisModelCatalog.ExecutablePath(packRoot))!);
        if (!(hostReady || host is not null) || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || !File.Exists(Path.Combine(bin, "llama.dll")) || !File.Exists(Path.Combine(bin, "ggml.dll"))) return null;
        string[] device = cuda ? [RelaisCudaRuntime.Device] : graphics ? [RelaisGraphicsRuntime.Device, Path.GetFullPath(RelaisGraphicsRuntime.Folder(packRoot)),
            .. RelaisGraphicsRuntime.Use == RelaisGraphicsRuntime.Always ? new[] { RelaisGraphicsRuntime.Always } : []] : [];
        var worker = await StartAsync([Switch, bin, .. device], bin, ct, diagnostics, host).ConfigureAwait(false);
        if (graphics) worker.cancelLimit = ChipCancelLimit;
        return worker;
    }

    /// <summary>The same engine on the graphics chip of this computer.</summary>
    internal static Task<RelaisLlamaWorker?> ForGraphicsAsync(string packRoot, CancellationToken ct) => ForPackAsync(packRoot, Stream.Null, ct, graphics: true);

    internal static async Task<RelaisLlamaWorker> StartAsync(string[] arguments, string workingDirectory, CancellationToken ct, Stream? diagnostics = null, string? host = null)
    {
        ct.ThrowIfCancellationRequested();
        var exe = host ?? Environment.ProcessPath ?? throw new IOException("Exécutable du moteur résident introuvable.");
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false) // The binary pipe must have no preamble even on a UTF-16 console.
        };
        // Framework-dependent test hosts can be invoked as 'dotnet assembly.dll'.
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        // As for the short process, no LLAMA_* or GGML_* variable of the session changes the engine.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        if (arguments.Length == 3 && arguments[0] == Switch && arguments[2] == RelaisCudaRuntime.Device) RelaisCudaRuntime.Isolate(start);
        using (var owner = Process.GetCurrentProcess())
            start.Environment[ParentLifetime] = FormattableString.Invariant($"{owner.Id}/{RelaisWorkerLifetime.Stamp(owner)}");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var child = Process.Start(start) ?? throw new IOException("Le moteur résident n’a pas démarré.");
        var worker = new RelaisLlamaWorker(child);
        try
        {
            // Diagnostics of the engine may quote the request: drained, never kept outside the checks.
            _ = child.StandardError.BaseStream.CopyToAsync(diagnostics ?? Stream.Null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!RelaisLocalModel.WaitForModel || !ct.CanBeCanceled) limit.CancelAfter(ReadyLimit);
            using var kill = limit.Token.Register(worker.Kill);
            try
            {
                if (!(await worker.ReadAsync(limit.Token).ConfigureAwait(false)).AsSpan().SequenceEqual(Ready))
                    throw new InvalidDataException("Le moteur résident n’a pas confirmé son démarrage.");
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException)
            { ct.ThrowIfCancellationRequested(); throw worker.Failure(e); }
            return worker;
        }
        catch { worker.Close(AbortGraceMs); throw; }
    }

    /// <summary>Cancellation returns at once. The engine is asked to stop its generation and keeps its model if it answers within
    /// <see cref="CancelLimit"/>; otherwise it is killed. <see cref="Settled"/> tells when either happened. The pieces of a streamed
    /// answer are given in order on the reading thread, none after the cancellation.</summary>
    internal async Task<RelaisLlamaReply> GenerateAsync(RelaisLlamaRequest request, CancellationToken ct, Action<byte[]>? piece = null, Action<byte[]>? thought = null)
    {
        ct.ThrowIfCancellationRequested();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request);
        Task<byte[]> answer;
        try
        {
            if (payload.Length > MaximumFrame) throw new InvalidDataException("Demande trop longue pour le moteur résident.");
            // Frames are written whole: a cancellation is a frame of its own, after the request. Until the request is written, an
            // engine that does not drain its pipe can only be killed: that alone ends the write.
            using (ct.Register(Kill)) await WriteAsync(payload).ConfigureAwait(false);
            answer = ReplyAsync(piece, thought, ct);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { ct.ThrowIfCancellationRequested(); throw Failure(e); }
        finally { Array.Clear(payload); }
        return await FinishAsync(answer, ct).ConfigureAwait(false);
    }

    internal async Task<RelaisLlamaReply> FinishAsync(Task<byte[]> answer, CancellationToken ct)
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => cancelled.TrySetResult()))
            if (await Task.WhenAny(answer, cancelled.Task).ConfigureAwait(false) != answer)
            {
                Settled = StopAsync(answer);
                throw new OperationCanceledException(ct);
            }
        try
        {
            var reply = JsonSerializer.Deserialize<RelaisLlamaReply>(await answer.ConfigureAwait(false));
            if (reply is null || reply.Status is not ("ok" or "context-full" or "token-limit" or "declined" or "unsupported") || reply.Output is null)
                throw new InvalidDataException("Réponse du moteur résident invalide.");
            ct.ThrowIfCancellationRequested();
            return reply;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException) { throw Failure(e); }
    }

    // The reply, after the pieces of a streamed answer. A cancelled caller no longer receives them; they are read all the same, so
    // the reply that ends them is found.
    private async Task<byte[]> ReplyAsync(Action<byte[]>? piece, Action<byte[]>? thought, CancellationToken cancelled)
    {
        while (true)
        {
            var frame = await ReadAsync(CancellationToken.None).ConfigureAwait(false);
            if (frame[0] is not (PieceMark or ThoughtMark)) return frame;
            if (!cancelled.IsCancellationRequested) (frame[0] == PieceMark ? piece : thought)?.Invoke(frame[1..]);
        }
    }

    // The engine stops at its next step and answers; without that answer in time it is killed as before.
    private async Task StopAsync(Task<byte[]> answer)
    {
        using var limit = new CancellationTokenSource(cancelLimit);
        Task asked = Task.CompletedTask;
        try
        {
            asked = WriteAsync(CancelFrame);
            await asked.WaitAsync(limit.Token).ConfigureAwait(false);
            var reply = JsonSerializer.Deserialize<RelaisLlamaReply>(await answer.WaitAsync(limit.Token).ConfigureAwait(false));
            // A reply that crossed the cancellation leaves a healthy engine too.
            if (reply?.Status is "cancelled" or "ok" or "context-full" or "token-limit" or "declined" or "unsupported") { Stopped = reply.Status; return; }
        }
        // Anything but a valid reply in time: a live engine could still answer the cancelled request to the next one.
        catch (Exception) { }
        Stopped = "killed";
        Kill();
        // Both fail once the pipes close; nothing waits for them any more.
        _ = asked.ContinueWith(write => write.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _ = answer.ContinueWith(read => read.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task WriteAsync(byte[] payload)
    {
        var stream = process.StandardInput.BaseStream;
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await stream.WriteAsync(length).ConfigureAwait(false);
        await stream.WriteAsync(payload).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        var stream = process.StandardOutput.BaseStream;
        var length = new byte[4];
        await stream.ReadExactlyAsync(length, ct).ConfigureAwait(false);
        int bytes = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (bytes is < 2 or > MaximumFrame) throw new InvalidDataException("Réponse du moteur résident invalide.");
        var payload = new byte[bytes];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return payload;
    }

    private IOException Failure(Exception error)
    {
        // A pipe can reach EOF just before Windows reports the exit code.
        bool exited = process.WaitForExit(200);
        if (exited && process.ExitCode == SlowChip) return new RelaisSlowChipException(error);
        string reason = exited ? $"code 0x{unchecked((uint)process.ExitCode):X8}" : error is OperationCanceledException ? "délai dépassé" : "réponse interrompue";
        return new IOException($"Le moteur résident s’est interrompu ({reason}).", error);
    }

    /// <summary>The child side: no UI on a native fault, ends with its owner, then answers one framed request at a time.</summary>
    internal static int ServeOwned(Func<IRelaisLlamaEngine> create)
    {
        try
        {
            if (OperatingSystem.IsWindows()) RelaisDecisionWorker.SetErrorMode(0x0001 | 0x0002);
            using var owner = RelaisDecisionWorker.WatchOwner(ParentLifetime);
            if (owner is null) return 67;
            var engine = create();
            try { return Serve(engine); }
            finally { (engine as IDisposable)?.Dispose(); }
        }
        catch (PlatformNotSupportedException) { return SlowChip; }
        catch (Exception error) when (RelaisLlamaNative.IsRuntimeError(error))
        {
            // Fixed texts of the engine and of .NET, never the request. The application discards them, the checks show them.
            try { Console.Error.WriteLine("Moteur résident arrêté : " + error.GetType().Name + " · " + error.Message); } catch (IOException) { }
            return 64;
        }
    }

    // The parent owns both anonymous pipes. Closing its input ends an idle worker even on an abrupt parent exit, and stops a
    // generation in progress. A reader thread takes each frame as it arrives, so a cancellation reaches the engine mid-generation.
    internal static int Serve(IRelaisLlamaEngine engine)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        // Not disposed: after a broken request the worker returns while its reader thread may still post the end of the pipe.
        var requests = new BlockingCollection<(byte[]? Frame, CancellationToken Cancel, int End)>();
        var reader = new Thread(() => Read(input, requests)) { IsBackground = true, Name = "Relais moteur résident" };
        Write(output, Ready);
        reader.Start();
        while (true)
        {
            var (frame, cancel, end) = requests.Take();
            if (frame is null) return end;
            RelaisLlamaReply reply;
            try
            {
                var request = JsonSerializer.Deserialize<RelaisLlamaRequest>(frame);
                if (request?.Weights is null || request.System is null || request.Prompt is null) return 65;
                Action<byte[]> Sent(byte mark) => piece => { if (piece.Length > 0) Write(output, [mark, .. piece]); };
                reply = engine.Generate(request, Sent(PieceMark), Sent(ThoughtMark), cancel);
            }
            catch (JsonException) { return 65; }
            finally
            {
                // Nothing of this request reaches the next one: engine state and the received bytes are wiped.
                Array.Clear(frame);
                engine.Clear();
            }
            Write(output, JsonSerializer.SerializeToUtf8Bytes(reply));
        }
    }

    // The parent writes a request, then at most one cancellation before the reply. Each request gets its own token, created here
    // in the order of the pipe, so a late cancellation of a finished request never reaches the next one.
    private static void Read(Stream input, BlockingCollection<(byte[]? Frame, CancellationToken Cancel, int End)> requests)
    {
        CancellationTokenSource? current = null;
        var length = new byte[4];
        int end = 65;
        try
        {
            while (true)
            {
                int read = input.ReadAtLeast(length, length.Length, throwOnEndOfStream: false);
                if (read == 0) { end = 0; return; }
                int bytes = read == length.Length ? BinaryPrimitives.ReadInt32LittleEndian(length) : -1;
                if (bytes is < 2 or > MaximumFrame) return;
                var frame = new byte[bytes];
                input.ReadExactly(frame);
                if (frame.AsSpan().SequenceEqual(CancelFrame)) { current?.Cancel(); continue; }
                current = new CancellationTokenSource();
                requests.Add((frame, current.Token, 0));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally
        {
            // The end of the parent, or a broken frame: the generation in progress stops and the worker exits.
            current?.Cancel();
            requests.Add((null, default, end));
        }
    }

    private static void Write(Stream output, byte[] payload)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        output.Write(length); output.Write(payload); output.Flush();
    }

    private const int AbortGraceMs = 300;
    // The mini took 548 ms to unload and exit on the Intel Windows pack. Leave scheduling margin on a normal stop.
    private const int UnloadGraceMs = 1500;

    public void Dispose() => Close(killed ? AbortGraceMs : UnloadGraceMs);

    private void Close(int graceMs)
    {
        if (disposed) return;
        disposed = true;
        try
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
            if (!process.WaitForExit(graceMs)) { Kill(); process.WaitForExit(1000); }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Win32Exception) { }
        finally { process.Dispose(); }
    }

    private void Kill()
    {
        killed = true;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }
}
