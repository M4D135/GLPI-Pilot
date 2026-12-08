using GlpiPilot.Runtime;

internal static class RelaisMeaningRuntimeChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais meaning: the first question holds a delayed index wake until the last foreground pause ends", async () =>
        {
            await using var fixture = new SessionFixture();
            await fixture.App.CheckFirstRelaisPauseFixtureAsync();
        })
    ];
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
