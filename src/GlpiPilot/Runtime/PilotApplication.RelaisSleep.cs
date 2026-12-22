using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // One background lifetime per awake period. The business queue serializes sleep,
    // resumption and foreground use. A cancelled question cannot rearm the warmers.
    private volatile bool _relaisSleeping;
    private bool RelaisSleeping => _relaisSleeping || _disposed;
    // Keep the token readable by late workers even after a subsequent resume disposed the source.
    private sealed class RelaisBackgroundPeriod : IDisposable
    {
        private readonly CancellationTokenSource _source;
        internal CancellationToken Token { get; }
        internal RelaisBackgroundPeriod(CancellationToken lifetime)
        {
            _source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Token = _source.Token;
        }
        internal void Cancel() => _source.Cancel();
        public void Dispose() => _source.Dispose();
    }

    private volatile RelaisBackgroundPeriod _relaisBackgroundLifetime;
    private CancellationToken RelaisBackgroundToken => _relaisBackgroundLifetime.Token;
    private IDisposable? _sleepingVectors, _sleepingTitles;

    // Finish independent releases even if one cancellation callback or native worker fails.
    private sealed class ShutdownSteps
    {
        private readonly List<Exception> _errors = [];
        internal void Run(Action release)
        {
            try { release(); }
            catch (Exception error) { _errors.Add(error); }
        }
        internal async Task WaitAsync(Func<Task> release)
        {
            try { await release().ConfigureAwait(false); }
            catch (Exception error) { _errors.Add(error); }
        }
        internal void Check()
        {
            if (_errors.Count > 0) throw new AggregateException("L’arrêt n’a pas pu être entièrement confirmé.", _errors);
        }
    }

    private RelaisDecisionStatus DecisionStatus() => RelaisSleeping
        ? new("Moteurs déchargés. Le routeur redémarrera à la prochaine demande.", [], "En veille")
        : RelaisDecision.Status();

    private static bool UsesAssistantEngine(string operation) => operation is
        "assistant.ask" or "relais.agent.ask" or "library.relais.ask" or "library.relais.action.prepare"
        or "relais.bench.next" or "relais.ranking.check" or "relais.files.assist"
        or "relais.pilot.navigate" or "relais.documents.query" or "relais.journal.replay";

    private void RegisterRelaisSleepOperations()
    {
        Register("relais.agent.unload", async (_, ct) =>
        {
            if (IsTestMode) throw new InvalidOperationException("Quittez la démonstration pour décharger les moteurs du poste.");
            ct.ThrowIfCancellationRequested();
            _relaisSleeping = true;
            // Do not abandon shutdown halfway if the view is closed during cleanup.
            var steps = new ShutdownSteps();
            steps.Run(_relaisBackgroundLifetime.Cancel);
            steps.Run(() => _sleepingVectors ??= QuietRelais());
            await steps.WaitAsync(async () =>
            {
                _sleepingTitles ??= await PauseTicketSearchIndexAsync(CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await ReleaseEnginesAsync(steps, closing: false).ConfigureAwait(false);
            steps.Check();
            Publish("relais.power", new { sleeping = true });
            return new { sleeping = true };
        });
        Register("relais.agent.resume", (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            ResumeRelais();
            return Task.FromResult<object?>(new { sleeping = RelaisSleeping });
        });
    }

    private void ResumeRelais()
    {
        if (!_relaisSleeping || _disposed || SessionLocked || IsTestMode) return;
        var previous = _relaisBackgroundLifetime;
        _relaisBackgroundLifetime = new(_lifetime.Token);
        previous.Dispose();
        _relaisSleeping = false;
        Interlocked.Exchange(ref _sleepingTitles, null)?.Dispose();
        Interlocked.Exchange(ref _sleepingVectors, null)?.Dispose();
        WakeRelaisIndex();
        Publish("relais.power", new { sleeping = false });
    }

    private async Task ReleaseEnginesAsync(ShutdownSteps steps, bool closing)
    {
        await steps.WaitAsync(StopKbzaAsync).ConfigureAwait(false);
        await steps.WaitAsync(() => ReleaseHarnessAsync(closing)).ConfigureAwait(false);
        steps.Run(() => Interlocked.Exchange(ref _relaisDecision, null)?.Dispose());
        if (!IsSimulationInstance)
            await steps.WaitAsync(() => RelaisLocalModel.UnloadAsync()).ConfigureAwait(false);
    }

    private async Task ReleaseHarnessAsync(bool closing)
    {
        // Drain any OpenCode startup that was already verifying its executable.
        await _relaisWarmGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (closing) await CloseRelaisHarnessAsync().ConfigureAwait(false);
            else
            {
                RelaisHarness? harness;
                lock (_relaisHarnessGate) harness = _relaisHarness;
                if (harness is null) return;
                try { await harness.StopAsync().ConfigureAwait(false); }
                catch
                {
                    // Retire a failed host. A later explicit request must construct a fresh one.
                    lock (_relaisHarnessGate) if (ReferenceEquals(_relaisHarness, harness)) _relaisHarness = null;
                    harness.Dispose();
                    throw;
                }
            }
        }
        finally { _relaisWarmGate.Release(); }
    }
}
