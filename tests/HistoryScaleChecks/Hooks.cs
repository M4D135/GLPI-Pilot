using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Read-only access to the application's own store for direct index measurements.
    internal TicketLibraryStore ScaleLibrary => TicketLibrary;
}
