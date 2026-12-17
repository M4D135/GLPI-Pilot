using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>One private child per active native classifier. Only numeric features and scores cross the pipes.</summary>
internal sealed class RelaisDecisionWorker : IDisposable
{
    private const string Switch = "--relais-decision-worker";
    private const string ParentLifetime = "GLPIPILOT_DECISION_OWNER";
    private const int MaximumDeviceBytes = 8192;
    private static readonly TimeSpan ResponseLimit = TimeSpan.FromSeconds(15);
    private static bool hostReady;
    private readonly Process process;
    private bool disposed;
    internal string[] Devices { get; private set; } = [];

    private RelaisDecisionWorker(Process process) => this.process = process;

    internal static bool TryRunBundled(string[] args, out int exitCode)
    {
        hostReady = true;
        exitCode = 0;
        if (args.Length != 1 || args[0] != Switch) return false;
        string folder = Path.Combine(AppContext.BaseDirectory, "wad", "relais", "decision");
        exitCode = ServeNative(folder, Path.Combine(folder,"runtime","openvino_c.dll"), "NPU");
        return true;
    }

    internal static RelaisDecisionWorker? ForPack(string folder, CancellationToken ct)
    {
        if (!hostReady || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wad", "relais", "decision")), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(Path.Combine(folder, "runtime", "openvino_c.dll"))) return null;
        return Start([Switch], ct);
    }

    internal static RelaisDecisionWorker Start(string[] arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = Environment.ProcessPath ?? throw new IOException("Exécutable de décision introuvable.");
        var start = new ProcessStartInfo(exe) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false) // The binary pipe must have no preamble even on a UTF-16 console.
        };
        // Framework-dependent test hosts can be invoked as 'dotnet assembly.dll'.
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        using (var owner = Process.GetCurrentProcess())
            start.Environment[ParentLifetime] = FormattableString.Invariant($"{owner.Id}/{RelaisWorkerLifetime.Stamp(owner)}");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var child = Process.Start(start) ?? throw new IOException("Le processus de décision n’a pas démarré.");
        var worker = new RelaisDecisionWorker(child);
        try
        {
            _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            worker.Devices = worker.ReadDevicesAsync(ct).GetAwaiter().GetResult();
            return worker;
        }
        catch { worker.Dispose(); throw; }
    }

    private async Task<string[]> ReadDevicesAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Status probes have no caller token. Only a cancellable interactive turn
        // may wait for a cold native driver without a fixed deadline.
        if (!RelaisTurnFacts.WaitForModel || !ct.CanBeCanceled) limit.CancelAfter(ResponseLimit);
        using var killOnTimeout = limit.Token.Register(Kill);
        try
        {
            byte[] length = new byte[4];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(length, limit.Token).ConfigureAwait(false);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (bytes is < 2 or > MaximumDeviceBytes) throw new InvalidDataException("Inventaire de périphériques invalide.");
            byte[] json = new byte[bytes];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(json, limit.Token).ConfigureAwait(false);
            var devices = JsonSerializer.Deserialize<string[]>(json);
            if (devices is null || devices.Length > 128 || devices.Any(id => id is null || id.Length > 128)) throw new InvalidDataException("Périphériques invalides.");
            return devices;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException)
        { ct.ThrowIfCancellationRequested(); throw Failure("détection", e); }
    }

    internal float[] Infer(float[] features, CancellationToken ct)
    {
        if (features.Length != RelaisDecisionEngine.Width) throw new InvalidDataException("Vecteur de décision invalide.");
        return InferAsync(features, ct).GetAwaiter().GetResult();
    }

    private async Task<float[]> InferAsync(float[] features, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!RelaisTurnFacts.WaitForModel || !ct.CanBeCanceled) limit.CancelAfter(ResponseLimit);
        using var killOnTimeout = limit.Token.Register(Kill);
        try
        {
            byte[] input = MemoryMarshal.AsBytes(features.AsSpan()).ToArray();
            await process.StandardInput.BaseStream.WriteAsync(input, limit.Token).ConfigureAwait(false);
            await process.StandardInput.BaseStream.FlushAsync(limit.Token).ConfigureAwait(false);
            var output = new byte[RelaisDecisionEngine.Labels.Length * sizeof(float)];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(output, limit.Token).ConfigureAwait(false);
            var scores = MemoryMarshal.Cast<byte,float>(output).ToArray();
            if (scores.Any(s => !float.IsFinite(s))) throw new InvalidDataException("Scores de décision invalides.");
            return scores;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        { ct.ThrowIfCancellationRequested(); throw Failure("inférence", e); }
    }

    private IOException Failure(string phase, Exception error)
    {
        // A pipe can reach EOF just before Windows reports the exit code.
        bool exited = process.WaitForExit(200);
        string reason = exited ? $"code 0x{unchecked((uint)process.ExitCode):X8}" : error is OperationCanceledException ? "délai dépassé" : "réponse interrompue";
        return new IOException($"Le processus OpenVINO a échoué pendant la {phase} ({reason}).", error);
    }

    internal static int ServeNative(string folder, string library, string device)
    {
        try
        {
            if (OperatingSystem.IsWindows()) SetErrorMode(0x0001 | 0x0002); // No critical-error or crash-dialog UI in this child.
            using var owner = WatchOwner();
            if (owner is null) return 67;
            using var native = new RelaisDecisionOpenVino(library, enumerateDevices: device != "CPU");
            return Serve(device == "CPU" ? ["CPU"] : native.Devices, input => native.Infer(folder, device, input));
        }
        catch (Exception error) when (RelaisDecisionOpenVino.IsRuntimeError(error)) { return 64; }
    }

    [DllImport("kernel32.dll")]
    internal static extern uint SetErrorMode(uint mode);

    internal static Process? WatchOwner(string variable = ParentLifetime)
    {
        var identity = Environment.GetEnvironmentVariable(variable)?.Split('/');
        if (identity is not [var pid, var ticks] || !int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var born) || id == Environment.ProcessId) return null;
        try
        {
            var owner = Process.GetProcessById(id);
            if (RelaisWorkerLifetime.Stamp(owner) != born) { owner.Dispose(); return null; }
            // A parent crash must also terminate a worker stuck inside a native driver.
            owner.Exited += (_, _) => Environment.Exit(0);
            owner.EnableRaisingEvents = true;
            return owner;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or IOException) { return null; }
    }

    // The parent owns both anonymous pipes. Closing its input ends an idle worker even on an abrupt parent exit.
    internal static int Serve(string[] devices, Func<float[],float[]> infer)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(devices);
        if (json.Length > MaximumDeviceBytes) return 65;
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, json.Length);
        output.Write(length); output.Write(json); output.Flush();
        var vector = new byte[RelaisDecisionEngine.Width * sizeof(float)];
        while (true)
        {
            int read = input.Read(vector, 0, vector.Length);
            if (read == 0) return 0;
            input.ReadExactly(vector.AsSpan(read));
            var scores = infer(MemoryMarshal.Cast<byte,float>(vector).ToArray());
            if (scores.Length != RelaisDecisionEngine.Labels.Length || scores.Any(s => !float.IsFinite(s))) return 66;
            output.Write(MemoryMarshal.AsBytes(scores.AsSpan())); output.Flush();
        }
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
