// Compile alongside the exact pinned PilotApplication.RelaisSleep.cs.
// Do not create real engines, indexes, services or browser sessions.
using System.Text.Json;
using GlpiPilot.Core;
namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private bool _disposed = false, SessionLocked, IsTestMode;
    private static bool IsSimulationInstance => true;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _relaisWarmGate = new(1,1);
    private readonly object _relaisHarnessGate = new();
    private RelaisHarness? _relaisHarness = null;
    private IDisposable? _relaisDecision;
    private sealed class Placeholder
    {
        internal RelaisDecisionStatus Status() => throw new NotSupportedException();
    }
    private static Placeholder RelaisDecision => new();
    private static IDisposable QuietRelais() => new CancellationTokenSource();
    private static Task<IDisposable> PauseTicketSearchIndexAsync(CancellationToken _) =>
        Task.FromResult<IDisposable>(new CancellationTokenSource());
    private static Task StopKbzaAsync() => Task.CompletedTask;
    private static Task CloseRelaisHarnessAsync() => Task.CompletedTask;
    private static void WakeRelaisIndex() {}
    private static void Publish(string _, object value) {}
    private readonly Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>> handlers = new();
    private void Register(string key, Func<JsonElement,CancellationToken,Task<object?>> fn) => handlers.Add(key,fn);
    private PilotApplication()
    {
        _relaisBackgroundLifetime = new(_lifetime.Token);
        RegisterRelaisSleepOperations();
    }
    public static async Task Main(string[] args)
    {
        var app = new PilotApplication();
        var rows = new List<object>();
        async Task Run(string action, bool demo=false, bool locked=false, bool cancelled=false)
        {
            app.IsTestMode = demo;
            app.SessionLocked = locked;
            var old = app.RelaisBackgroundToken;
            string result = "ok";
            try {
                if (app.handlers.TryGetValue(action,out var fn))
                    await fn(default,new CancellationToken(cancelled));
                else if (UsesAssistantEngine(action)) app.ResumeRelais();
            }
            catch(OperationCanceledException){result="cancel";}
            catch(InvalidOperationException ex){result=ex.Message;}
            rows.Add(new { action,demo,locked,cancelled,result,sleeping=app.RelaisSleeping,
                stopped = old.IsCancellationRequested, renewed = old != app.RelaisBackgroundToken });
        }
        const string pause="relais.agent.unload", resume="relais.agent.resume";
        await Run(resume);
        await Run(pause,demo:true);
        await Run(pause,cancelled:true);
        await Run(pause);
        await Run(pause);
        await Run(resume,cancelled:true);
        await Run(resume,locked:true);
        await Run(resume,demo:true);
        await Run("relais.agent.status");
        await Run("relais.warm");
        await Run(resume);
        foreach (var name in new[]{"assistant.ask","library.relais.ask","relais.documents.query","relais.files.assist","relais.bench.next"}) {
            await Run(pause);
            await Run(name);
        }
        File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(rows));
    }
}
