using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

/// <summary>The engine of the harness: a process of llama.cpp that serves one model to the component on this workstation only, under a key
/// of its own. It holds its own copy of the model: it takes the place of the resident engine, which takes it back before it
/// generates.</summary>
internal sealed class RelaisHarnessServer : IDisposable
{
    internal const int Context = 8192;
    // Nothing of the session reaches llama.cpp: no proxy, no cache of models, no option of another use of it.
    private static readonly HttpClient Local = new(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(5) };
    private readonly object gate = new();
    private readonly Action stop;
    private RelaisHarnessEngineDiagnostics? diagnostics;
    private bool cuda;
    private RelaisHarnessChild? child;
    private bool stopped;

    private RelaisHarnessServer() => stop = Stop;

    internal int Port { get; private set; }
    internal string Key { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    internal string Weights { get; private init; } = "";
    internal RelaisSamplingProfile? Sampling { get; private init; }
    internal static RelaisSamplingProfile? Profile(string weights) => RelaisModelCatalog.LanguageForWeights(weights) is { } model
        ? RelaisGenerationSettings.Capture(model) : null;
    internal bool SameSettings(string weights) => (Sampling?.Identity ?? "") == (Profile(weights)?.Identity ?? "");
    /// <summary>False once it was stopped, or ended by itself.</summary>
    private static RelaisHarnessServer? activeCuda;
    internal static bool CudaActive => Volatile.Read(ref activeCuda) is { Alive: true };
    internal long? CpuMilliseconds { get { lock (gate) return child?.CpuMilliseconds; } }
    internal bool Alive { get { lock (gate) return !stopped && child is { Alive: true }; } }

    internal static string ExecutablePath(string packRoot) => Path.GetFullPath(Path.Combine(packRoot, "bin", OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server"));

    /// <summary>Numerical timings only, for the explicit diagnostic over invented questions. No question, tool argument or engine text
    /// leaves the reader. A running server captures this scope at its start; normal conversations do not enable it.</summary>
    internal static IDisposable Observe(Action<RelaisHarnessEngineMeasure> observer) => RelaisHarnessEngineDiagnostics.Observe(observer);

    internal static List<string> Arguments(string weights, int port, int threads, bool diagnostics = false, RelaisSamplingProfile? sampling = null, bool cuda = false, bool? tiles = null)
    {
        List<string> arguments = ["-m", weights, "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture),
            "-c", Context.ToString(CultureInfo.InvariantCulture), "-np", "1", "-ngl", cuda ? "auto" : "0", "-t", threads.ToString(CultureInfo.InvariantCulture), "--jinja", "--no-webui", "--offline", "--no-slots",
            "--reasoning", sampling?.Thinks == true ? "on" : "off", "--cache-ram", "256", "-a", RelaisHarnessConfig.Model];
        if (cuda) arguments.AddRange(["--device", RelaisCudaRuntime.Device, .. RelaisCudaRuntime.FitArguments]);
        RelaisGenerationSettings.AddSamplingArguments(arguments, sampling);
        if (sampling is not null)
        {
            arguments.AddRange(["--reasoning-budget", sampling.ThoughtTokens.ToString(CultureInfo.InvariantCulture),
                "--reasoning-format", "deepseek", "--no-reasoning-preserve"]);
            if (sampling.Qwen4) arguments.AddRange(["--reasoning-effort", sampling.Thinking]);
        }
        // b12921 exposes cache counts at level 4. Level 5 also writes requests and is never enabled, even in the diagnostic.
        if (diagnostics) arguments.AddRange(["-lv", "4"]);
        if (tiles ?? RelaisDecisionHardware.MatrixTiles) arguments.Add("--no-repack");
        return arguments;
    }

    /// <summary>Starts it on a free port, in place of the resident engine, and waits until it answers.</summary>
    /// <remarks>The checks name another executable, whose first arguments come before those of the engine.</remarks>
    internal static async Task<RelaisHarnessServer> StartAsync(string executable, IReadOnlyList<string> first, string weights, TimeSpan limit, CancellationToken ct)
    {
        bool bundled = first.Count == 0 && executable == ExecutablePath(RelaisModelCatalog.PackDirectory);
        bool tryCuda = bundled;
        for (int attempt = 1; ; attempt++)
        {
            string? selected = null;
            var server = new RelaisHarnessServer() { Weights = weights, Sampling = Profile(weights) };
            // From here the resident engine is stopped, and one that starts again ends this one first.
            await RelaisLocalModel.HandOverAsync(server.stop, ct, weights).ConfigureAwait(false);
            try
            {
                selected = tryCuda ? await RelaisCudaRuntime.SelectedAsync(RelaisModelCatalog.PackDirectory, ct) : null;
                if (server.stopped) throw Taken();
                server.cuda = selected != null;
                server.diagnostics = RelaisHarnessEngineDiagnostics.Capture(server.cuda);
                await server.OpenAsync(selected is null ? executable : ExecutablePath(selected), first, limit, ct).ConfigureAwait(false);
                if (selected is not null) Volatile.Write(ref activeCuda, server);
                if (bundled) RelaisCudaRuntime.Used(selected != null, "serveur OpenCode");
                return server;
            }
            catch (Exception e) when (selected != null && !server.stopped && !ct.IsCancellationRequested && e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                server.Dispose();
                tryCuda = false;
                RelaisCudaRuntime.Fallback("Le serveur OpenCode CUDA0 n’a pas confirmé le chargement du modèle sur la carte.");
            }
            // Another program took the port meanwhile: once more, on another one.
            catch (IOException) when (attempt == 1 && !server.stopped && !ct.IsCancellationRequested) { server.Dispose(); }
            catch { server.Dispose(); throw; }
        }
    }

    private async Task OpenAsync(string executable, IReadOnlyList<string> first, TimeSpan limit, CancellationToken ct)
    {
        Port = FreePort();
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["LLAMA_API_KEY"] = Key };
        foreach (var name in new[] { "SystemRoot", "SystemDrive", "TEMP", "TMP", "TMPDIR" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) environment[name] = value;
        environment["PATH"] = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/usr/bin:/bin";
        var directory = Path.GetDirectoryName(executable)!;
        var started = RelaisHarnessChild.Start(executable, [.. first, .. Arguments(Weights, Port, RelaisEngineTuning.DefaultThreads, diagnostics?.CaptureTimings == true, Sampling, cuda)], directory, environment, drained: true, diagnostics: diagnostics);
        lock (gate)
        {
            if (!stopped) child = started;
        }
        if (child is null) { started.Dispose(); throw Taken(); }
        var clock = Stopwatch.StartNew();
        while (!await AnswersAsync("/health", null, HttpStatusCode.OK, ct).ConfigureAwait(false))
        {
            if (stopped) throw Taken();
            if (!Alive) throw new IOException("Le moteur local d’OpenCode s’est arrêté au démarrage.");
            if (limit != Timeout.InfiniteTimeSpan && clock.Elapsed > limit) throw new TimeoutException("Le moteur local d’OpenCode n’a pas démarré à temps.");
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        if (cuda)
        {
            // Health and the startup log travel on independent pipes. Wait for the bounded reader before accepting the backend.
            var proof = Stopwatch.StartNew();
            while (diagnostics?.Offloaded != true)
            {
                if (stopped) throw Taken();
                if (!Alive || proof.Elapsed > TimeSpan.FromSeconds(2))
                    throw new IOException("Le moteur OpenCode n’a confirmé aucune couche sur CUDA0.");
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
        }
        // The process on this port is this one: it refuses a request without the key, accepts the key, and is still running.
        if (!await AnswersAsync("/v1/models", "", HttpStatusCode.Unauthorized, ct).ConfigureAwait(false) || !await AnswersAsync("/v1/models", Key, HttpStatusCode.OK, ct).ConfigureAwait(false) || !Alive)
            throw stopped ? Taken() : new IOException("Le moteur local d’OpenCode n’est pas protégé par sa clé.");
    }

    private static IOException Taken() => new("Le moteur local a été repris par une autre demande.");

    /// <summary>Whether it still answers: one that is stuck is as good as stopped.</summary>
    internal async Task<bool> HealthyAsync(CancellationToken ct) => Alive && await AnswersAsync("/health", null, HttpStatusCode.OK, ct).ConfigureAwait(false);

    private async Task<bool> AnswersAsync(string path, string? key, HttpStatusCode expected, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{Port}{path}");
            if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Local.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return response.StatusCode == expected;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private void Stop()
    {
        RelaisHarnessChild? ended;
        lock (gate) { stopped = true; ended = child; }
        Interlocked.CompareExchange(ref activeCuda, null, this);
        ended?.Dispose();
    }

    public void Dispose() { Stop(); RelaisLocalModel.TakenBack(stop); }
}
