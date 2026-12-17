using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisMeaningRuntimeChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais meaning: unload survives status and warm until explicit resume releases the pending index", SleepAsync),
        ("Relais meaning: the first question holds a delayed index wake until the last foreground pause ends", async () =>
        {
            await using var fixture = new SessionFixture();
            await fixture.App.CheckFirstRelaisPauseFixtureAsync();
        }),
        ("Relais meaning: simulation holds the normal index across replacement and cancellation until every pause ends", SimulationAsync),
        ("Relais meaning: closing a simulation releases its pause without restarting the normal index", SimulationCloseAsync)
    ];

    private static async Task SleepAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        using var background = new SimulationBackgroundProbe(f.App);
        Require(!(await f.Call("relais.agent.status")).GetProperty("sleeping").GetBoolean(), "A new assistant session started asleep.");
        Require((await f.Call("relais.agent.unload")).GetProperty("sleeping").GetBoolean(), "The unload operation did not confirm sleep.");
        background.Held("explicit unload");
        var asleep = await f.Call("relais.agent.status");
        Require(asleep.GetProperty("sleeping").GetBoolean() && asleep.GetProperty("vectors").GetProperty("paused").GetBoolean(),
            "The status must expose sleep and keep the vector index paused.");
        await f.Call("relais.warm", new { useModel = true });
        Require((await f.Call("relais.agent.status")).GetProperty("sleeping").GetBoolean(),
            "Opening the assistant must not resume engines after an explicit unload.");
        background.Held("status and warm while asleep");
        Require(!(await f.Call("relais.agent.resume")).GetProperty("sleeping").GetBoolean(), "Explicit resume left the assistant asleep.");
        await background.ResumedAsync();
        var awake = await f.Call("relais.agent.status");
        Require(!awake.GetProperty("sleeping").GetBoolean() && !awake.GetProperty("vectors").GetProperty("paused").GetBoolean(),
            "The status must expose the resumed index.");
    }

    private static async Task SimulationAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        using var background = new SimulationBackgroundProbe(f.App);
        using (f.App.QuietKbzaFixture())
        {
            await f.Call("app.demo");
            Require(f.App.IsTestMode, "The real demo operation did not activate its isolated application.");
            background.Held("entry with an existing foreground pause");
        }
        background.Held("active simulation after the preceding foreground pause ends");

        var first = f.App.Result;
        await f.Call("app.demo");
        Require(f.App.IsTestMode && !ReferenceEquals(first, f.App.Result), "The second demo did not replace the isolated application.");
        background.Held("successful replacement");

        var previous = f.App.Result;
        using (f.App.QuietKbzaFixture())
        using (var cancellation = new CancellationTokenSource())
        {
            // Pause() notifies synchronously, before initialization can pass its
            // cancellation checks. No timer races the real app.demo operation.
            background.CancelNextPause(cancellation);
            try
            {
                await f.Call("app.demo", ct: cancellation.Token);
                throw new InvalidOperationException("The replacement ignored cancellation during its own background pause.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally { background.CancelNextPause(null); }
            Require(f.App.IsTestMode && ReferenceEquals(previous, f.App.Result), "A cancelled replacement discarded the previous simulation.");
            background.Held("cancelled replacement with an existing foreground pause");
        }
        background.Held("previous simulation after cancelled replacement and foreground release");

        using (f.App.QuietKbzaFixture())
        {
            await f.Call("records.test.exit");
            Require(!f.App.IsTestMode && f.App.Result is null, "Exiting the simulation did not restore the original empty session.");
            background.Held("exit must leave the independent foreground pause held");
        }
        await background.ResumedAsync();
    }

    private static async Task SimulationCloseAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        using var background = new SimulationBackgroundProbe(f.App);
        await f.Call("app.demo");
        background.Held("simulation before shutdown");
        await f.App.DisposeAsync();
        background.Closed();
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class SimulationBackgroundProbe : IDisposable
    {
        private readonly PilotApplication _app;
        private readonly TaskCompletionSource _embedded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly RelaisVectorIndex _index;
        private CancellationTokenSource? _cancelOnPause;
        private int _calls, _unpausedInSimulation;

        internal SimulationBackgroundProbe(PilotApplication app)
        {
            _app = app;
            _index = app.UseKbzaBackgroundFixture((texts, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref _calls);
                _embedded.TrySetResult();
                return Task.FromResult<byte[][]?>(texts.Select(_ => new byte[] { 1, 2, 3 }).ToArray());
            });
            _index.Changed += Changed;
        }

        private void Changed()
        {
            if (_index.Paused)
            {
                _index.Wake(); // The normal profile's delayed wake arrives during preparation.
                Interlocked.Exchange(ref _cancelOnPause, null)?.Cancel();
            }
            else if (_app.IsTestMode) Interlocked.Increment(ref _unpausedInSimulation);
        }

        internal void CancelNextPause(CancellationTokenSource? cancellation) => Interlocked.Exchange(ref _cancelOnPause, cancellation);
        internal void Held(string stage) => Require(_index.Paused && !_index.Working && !_index.Observed
            && Volatile.Read(ref _calls) == 0 && Volatile.Read(ref _unpausedInSimulation) == 0
            && _app.KbzaDocumentPausesFixture > 0, "Normal background work escaped its pause: " + stage + ".");

        internal async Task ResumedAsync()
        {
            using var observation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _embedded.Task.WaitAsync(observation.Token);
            while (_index.Working) await Task.Delay(10, observation.Token);
            Require(!_index.Paused && _index.Observed && _index.Total == 0 && _index.Problem == ""
                && Volatile.Read(ref _calls) == 1 && Volatile.Read(ref _unpausedInSimulation) == 0
                && _app.KbzaDocumentPausesFixture == 0,
                "The pending normal sheet batch must resume once after simulation and the last foreground pause end.");
        }

        internal void Closed() => Require(!_app.IsTestMode && !_index.Paused && !_index.Working && !_index.Observed
            && Volatile.Read(ref _calls) == 0 && Volatile.Read(ref _unpausedInSimulation) == 0
            && _app.KbzaDocumentPausesFixture == 0, "Closing a simulation leaked its pause or restarted a closed index.");

        public void Dispose() => _index.Changed -= Changed;
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal async Task CheckFirstRelaisPauseFixtureAsync()
        {
            if (_relaisIndex is not null) throw new InvalidOperationException("The scenario must start before the first index exists.");
            using (QuietRelais())
            {
                var index = _relaisIndex ?? throw new InvalidOperationException("The first question has no index pause to hold a later wake.");
                using (QuietRelais()) index.Wake(); // The delayed startup or a completed collection wakes it during the question.
                if (index.Working || index.Observed || !index.Paused)
                    throw new InvalidOperationException("A delayed index wake started before the first question finished.");
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (_relaisIndex!.Working) await Task.Delay(10, limit.Token);
            if (!_relaisIndex.Observed || _relaisIndex.Paused)
                throw new InvalidOperationException("The pending index pass did not resume after the last foreground pause.");
        }
    }
}
