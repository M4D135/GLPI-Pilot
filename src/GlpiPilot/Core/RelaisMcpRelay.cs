using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>The application started again by the component as its server of tools. It holds nothing and decides nothing: what comes on
/// its standard input goes to the application by a private pipe, and back.</summary>
internal static class RelaisMcpRelay
{
    internal const string Switch = "--relais-mcp";
    internal const string PipeVariable = "GLPIPILOT_MCP_PIPE", TokenVariable = "GLPIPILOT_MCP_TOKEN", OwnerVariable = "GLPIPILOT_MCP_OWNER";
    internal const string Greeting = "relais-mcp/1 ";
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(10);

    internal static bool TryRunBundled(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length != 1 || args[0] != Switch) return false;
        exitCode = Serve();
        return true;
    }

    /// <summary>How the component starts it: the application, or the assembly of a check run by dotnet.</summary>
    internal static IReadOnlyList<string> Command()
    {
        var executable = Environment.ProcessPath ?? throw new IOException("Exécutable de l’application introuvable.");
        return string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? [executable, Path.GetFullPath(Environment.GetCommandLineArgs()[0]), Switch] : [executable, Switch];
    }

    private static int Serve()
    {
        if (OperatingSystem.IsWindows()) RelaisDecisionWorker.SetErrorMode(0x0001 | 0x0002); // No crash dialog in this child.
        using var owner = RelaisDecisionWorker.WatchOwner(OwnerVariable);
        var name = Environment.GetEnvironmentVariable(PipeVariable);
        var token = Environment.GetEnvironmentVariable(TokenVariable);
        if (owner is null || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(token)) return 67;
        try { return RelayAsync(name, token).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return 64; }
    }

    private static async Task<int> RelayAsync(string name, string token)
    {
        // The application may not impersonate this process either.
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync((int)ConnectLimit.TotalMilliseconds).ConfigureAwait(false);
        if (OperatingSystem.IsWindows() && !SameOwner(pipe)) return 65;
        await pipe.WriteAsync(Encoding.ASCII.GetBytes(Greeting + token + "\n")).ConfigureAwait(false);
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        await Task.WhenAny(input.CopyToAsync(pipe), pipe.CopyToAsync(output)).Unwrap().ConfigureAwait(false);
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static bool SameOwner(NamedPipeClientStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User is { } user && user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }
}

/// <summary>The end of that pipe in the application: one start of the component has one name and one token, and its processes alone may
/// come. A tool is served only while a question is open, for the session of that question.</summary>
internal sealed class RelaisMcpHub : IDisposable
{
    private static readonly TimeSpan GreetingLimit = TimeSpan.FromSeconds(5);
    private readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly CancellationTokenSource stopped = new();
    private readonly IReadOnlyList<RelaisToolDefinition> tools;
    private readonly Lock gate = new();
    private Func<int, bool> owns = _ => true;
    private TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously), lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string session = "";
    private Func<RelaisMcpCall, Task<RelaisToolOutput>>? serve;
    private int refused;

    internal string PipeName { get; }
    /// <summary>Connections and calls that were refused: another process, another token, no open question.</summary>
    internal int Refused => Volatile.Read(ref refused);

    internal RelaisMcpHub(IReadOnlyList<RelaisToolDefinition> tools)
    {
        this.tools = tools;
        var name = "glpi-pilot-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        // Elsewhere than on Windows, for the checks: a socket whose path does not depend on the folders given to the component.
        PipeName = OperatingSystem.IsWindows() ? name : Path.Combine(Path.GetTempPath(), name[..22]);
        // Listening before the component starts.
        _ = ListenAsync(Create());
    }

    internal Dictionary<string, string> Environment()
    {
        var environment = new Dictionary<string, string> { [RelaisMcpRelay.PipeVariable] = PipeName, [RelaisMcpRelay.TokenVariable] = token };
        using (var owner = System.Diagnostics.Process.GetCurrentProcess())
            environment[RelaisMcpRelay.OwnerVariable] = FormattableString.Invariant($"{owner.Id}/{owner.StartTime.ToUniversalTime().Ticks}");
        // The application in one file unpacks its libraries once: not again in the folder of the component.
        environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = System.Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") is { Length: > 0 } folder ? folder : Path.Combine(Path.GetTempPath(), ".net");
        return environment;
    }

    /// <summary>From now on, only a process of this child may come.</summary>
    internal void Only(Func<int, bool> member) => owns = member;

    /// <summary>Whether the component has its tools: the relay is connected and listed them.</summary>
    internal async Task<bool> ReadyAsync(TimeSpan limit, CancellationToken ct)
    {
        Task waited;
        lock (gate) waited = ready.Task;
        try { await waited.WaitAsync(limit, ct).ConfigureAwait(false); return true; }
        catch (TimeoutException) { return false; }
    }
    internal bool Ready { get { lock (gate) return ready.Task.IsCompleted; } }
    /// <summary>Completes when the connection that had the tools ends.</summary>
    internal Task Lost { get { lock (gate) return lost.Task; } }

    /// <summary>The calls of this session are served until the returned object is disposed. Every other one is refused.</summary>
    internal IDisposable Open(string sessionId, Func<RelaisMcpCall, Task<RelaisToolOutput>> call)
    {
        lock (gate) (session, serve) = (sessionId, call);
        return new Closing(this);
    }
    private sealed class Closing(RelaisMcpHub hub) : IDisposable
    {
        public void Dispose() { lock (hub.gate) (hub.session, hub.serve) = ("", null); }
    }

    private NamedPipeServerStream Create() => OperatingSystem.IsWindows() ? RelaisLocalModel.CreateLocalInputPipe(PipeName, duplex: true)
        : new(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream first)
    {
        await Task.Yield();
        NamedPipeServerStream? next = first;
        try
        {
            while (!stopped.IsCancellationRequested)
            {
                // One connection at a time. The component starts the relay again when it lost it.
                await using (var pipe = next ?? Create())
                {
                    next = null;
                    await pipe.WaitForConnectionAsync(stopped.Token).ConfigureAwait(false);
                    try { await ServeAsync(pipe).ConfigureAwait(false); }
                    catch (Exception e) when (e is IOException or InvalidDataException || e is OperationCanceledException && !stopped.IsCancellationRequested) { }
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { next?.Dispose(); }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        var lines = new RelaisLineReader(pipe, RelaisMcpServer.MaximumLine);
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token))
        {
            limit.CancelAfter(GreetingLimit);
            var greeting = await lines.ReadAsync(limit.Token).ConfigureAwait(false);
            bool known = !OperatingSystem.IsWindows() || RelaisLocalModel.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) && owns((int)client);
            if (!known || greeting is null || !CryptographicOperations.FixedTimeEquals(greeting, Encoding.ASCII.GetBytes(RelaisMcpRelay.Greeting + token)))
            {
                Interlocked.Increment(ref refused);
                return;
            }
        }
        using var server = new RelaisMcpServer(tools, CallAsync, () => { lock (gate) ready.TrySetResult(); });
        try { await server.ServeAsync(lines, pipe, stopped.Token).ConfigureAwait(false); }
        finally
        {
            lock (gate)
            {
                lost.TrySetResult();
                ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
                lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    private Task<RelaisToolOutput> CallAsync(RelaisMcpCall call)
    {
        Func<RelaisMcpCall, Task<RelaisToolOutput>>? open;
        lock (gate) open = session.Length > 0 && call.Session == session ? serve : null;
        if (open is not null) return open(call);
        Interlocked.Increment(ref refused);
        return Task.FromResult(new RelaisToolOutput("Appel refusé : aucune question n’est en cours.", Failed: true));
    }

    public void Dispose()
    {
        stopped.Cancel();
        lock (gate) (session, serve) = ("", null);
    }
}
