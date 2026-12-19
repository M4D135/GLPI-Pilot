using GlpiPilot.Core;

// What the local library did during one question: each operation, how many times, how long, and how much of the file it read.
internal sealed class LocalReads : IDisposable
{
    private readonly Dictionary<string, (int Calls, double Seconds, long Pages)> _calls = new(StringComparer.Ordinal);

    internal LocalReads() => TicketLibraryStore.Watched = (name, time, pages) =>
    {
        lock (_calls)
        {
            var (calls, seconds, read) = _calls.GetValueOrDefault(name);
            _calls[name] = (calls + 1, seconds + time.TotalSeconds, read + pages);
        }
    };

    internal object[] Told()
    {
        lock (_calls)
            return [.. _calls.OrderByDescending(call => call.Value.Seconds).Take(12)
                .Select(call => new { nom = call.Key, n = call.Value.Calls, secondes = Math.Round(call.Value.Seconds, 2), mo = Math.Round(call.Value.Pages * 4096 / 1e6, 1) })];
    }

    public void Dispose() => TicketLibraryStore.Watched = null;
}

namespace GlpiPilot.Core
{
    public sealed partial class TicketLibraryStore
    {
        // The passages that the application derives from one form, before any vector.
        internal static IReadOnlyList<HistoryPassage> ScalePassages(TicketLibraryDocument document) => [.. HistoryPassages(document, default)];
    }
}

namespace GlpiPilot.Runtime
{

    public sealed partial class PilotApplication
    {
        // Read-only access to the application's own store for direct index measurements.
        internal TicketLibraryStore ScaleLibrary => TicketLibrary;
        // The private history pack, exactly as the distribution screen writes it.
        internal Task<(int TitleCount, int CacheCount, int PassageCount)> ScaleExportAsync(string folder, CancellationToken ct) => ExportHistoryPackAsync(folder, ct);
    }
}
