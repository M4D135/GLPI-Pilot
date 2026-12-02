using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>What llama-completion reads from its command line and prompt file for one generation of <see cref="RelaisLocalModel"/>.
/// A null suffix formats the prompt with the template of the weights, as without --jinja. Stable is the head of Prompt that the
/// application declares constant: the only text whose engine state may outlive the request.</summary>
internal sealed record RelaisLlamaRequest(string Weights, string System, string Prompt, string? Suffix, string? Grammar, string? Stop,
    int Tokens, int Threads, int BatchThreads, int Batch, int MicroBatch, string? Stable = null);

/// <summary>"ok" with the bytes llama-completion would print, "declined" for a request the short process must answer, or
/// "unsupported" for weights it must always answer. Besides the output, numbers only: ReusedTokens came from a snapshot of the
/// constant head, SnapshotBytes and SnapshotHash describe that snapshot, and Leftover counts the tokens found in the working
/// sequence when the request arrived.</summary>
internal sealed record RelaisLlamaReply(string Status, byte[] Output, bool Loaded = false, double LoadMs = 0, int PromptTokens = 0,
    double PromptMs = 0, int GeneratedTokens = 0, double GenerationMs = 0, double FirstOutputMs = 0, int ReusedTokens = 0,
    long SnapshotBytes = 0, long SnapshotHash = 0, int Leftover = 0, double CacheMs = 0);

internal interface IRelaisLlamaEngine
{
    RelaisLlamaReply Generate(RelaisLlamaRequest request);
    /// <summary>Forgets the last request, answered or failed, before the next one. Snapshots of constant heads stay.</summary>
    void Clear();
}

/// <summary>A private child of the application that keeps one llama.cpp model loaded between generations. Requests and outputs
/// cross its inherited anonymous pipes only; it ends with the application.</summary>
internal sealed class RelaisLlamaWorker : IDisposable
{
    internal const string Switch = "--relais-llama-worker";
    private const string ParentLifetime = "GLPIPILOT_LLAMA_OWNER";
    internal const int MaximumFrame = 4 * 1024 * 1024;
    private static readonly byte[] Ready = "relais-llama/1"u8.ToArray();
    private static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(30);
    private static bool hostReady;
    private readonly Process process;
    private bool disposed;

    private RelaisLlamaWorker(Process process) => this.process = process;
    // For the checks: the two pipes that carry requests and outputs, whose access lists the Windows CI reads.
    internal Stream[] Pipes => [process.StandardInput.BaseStream, process.StandardOutput.BaseStream];

    internal static bool TryRunBundled(string[] args, out int exitCode)
    {
        hostReady = true;
        exitCode = 0;
        if (args.Length != 2 || args[0] != Switch) return false;
        exitCode = ServeOwned(() => new RelaisLlamaNative(args[1]));
        return true;
    }

    /// <summary>Null when this host or this pack cannot run the resident engine: the short process answers.</summary>
    internal static Task<RelaisLlamaWorker?> ForPackAsync(string packRoot, CancellationToken ct) => ForPackAsync(packRoot, Stream.Null, ct);

    /// <summary>The checks pass their error stream, for synthetic requests only, to show why an engine stopped, and may name another
    /// host executable: the application as the pack publishes it.</summary>
    internal static async Task<RelaisLlamaWorker?> ForPackAsync(string packRoot, Stream diagnostics, CancellationToken ct, string? host = null)
    {
        string bin = Path.GetFullPath(Path.GetDirectoryName(RelaisModelCatalog.ExecutablePath(packRoot))!);
        if (!(hostReady || host is not null) || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || !File.Exists(Path.Combine(bin, "llama.dll")) || !File.Exists(Path.Combine(bin, "ggml.dll"))) return null;
        return await StartAsync([Switch, bin], bin, ct, diagnostics, host).ConfigureAwait(false);
    }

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
        using (var owner = Process.GetCurrentProcess())
            start.Environment[ParentLifetime] = FormattableString.Invariant($"{owner.Id}/{owner.StartTime.ToUniversalTime().Ticks}");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var child = Process.Start(start) ?? throw new IOException("Le moteur résident n’a pas démarré.");
        var worker = new RelaisLlamaWorker(child);
        try
        {
            // Diagnostics of the engine may quote the request: drained, never kept outside the checks.
            _ = child.StandardError.BaseStream.CopyToAsync(diagnostics ?? Stream.Null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ReadyLimit);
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
        catch { worker.Dispose(); throw; }
    }

    /// <summary>Cancellation kills the worker at once: a native generation is not interrupted otherwise yet.</summary>
    internal async Task<RelaisLlamaReply> GenerateAsync(RelaisLlamaRequest request, CancellationToken ct)
    {
        using var kill = ct.Register(Kill);
        try
        {
            var stream = process.StandardInput.BaseStream;
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request);
            if (payload.Length > MaximumFrame) throw new InvalidDataException("Demande trop longue pour le moteur résident.");
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
            await stream.WriteAsync(length, ct).ConfigureAwait(false);
            await stream.WriteAsync(payload, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            Array.Clear(payload);
            var reply = JsonSerializer.Deserialize<RelaisLlamaReply>(await ReadAsync(ct).ConfigureAwait(false));
            if (reply is null || reply.Status is not ("ok" or "declined" or "unsupported") || reply.Output is null)
                throw new InvalidDataException("Réponse du moteur résident invalide.");
            return reply;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or InvalidDataException)
        { ct.ThrowIfCancellationRequested(); throw Failure(e); }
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
        catch (Exception error) when (RelaisLlamaNative.IsRuntimeError(error))
        {
            // Fixed texts of the engine and of .NET, never the request. The application discards them, the checks show them.
            try { Console.Error.WriteLine("Moteur résident arrêté : " + error.GetType().Name + " · " + error.Message); } catch (IOException) { }
            return 64;
        }
    }

    // The parent owns both anonymous pipes. Closing its input ends an idle worker even on an abrupt parent exit.
    internal static int Serve(IRelaisLlamaEngine engine)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        Write(output, Ready);
        var length = new byte[4];
        while (true)
        {
            int read = input.ReadAtLeast(length, length.Length, throwOnEndOfStream: false);
            if (read == 0) return 0;
            int bytes = read == length.Length ? BinaryPrimitives.ReadInt32LittleEndian(length) : -1;
            if (bytes is < 2 or > MaximumFrame) return 65;
            var frame = new byte[bytes];
            RelaisLlamaReply reply;
            try
            {
                input.ReadExactly(frame);
                var request = JsonSerializer.Deserialize<RelaisLlamaRequest>(frame);
                if (request?.Weights is null || request.System is null || request.Prompt is null) return 65;
                reply = engine.Generate(request);
            }
            catch (Exception e) when (e is JsonException or EndOfStreamException) { return 65; }
            finally
            {
                // Nothing of this request reaches the next one: engine state and the received bytes are wiped.
                Array.Clear(frame);
                engine.Clear();
            }
            Write(output, JsonSerializer.SerializeToUtf8Bytes(reply));
        }
    }

    private static void Write(Stream output, byte[] payload)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        output.Write(length); output.Write(payload); output.Flush();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
            if (!process.WaitForExit(300)) { Kill(); process.WaitForExit(1000); }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Win32Exception) { }
        finally { process.Dispose(); }
    }

    private void Kill()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }
}
