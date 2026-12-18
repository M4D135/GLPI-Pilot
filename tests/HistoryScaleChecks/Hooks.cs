using GlpiPilot.Core;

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
