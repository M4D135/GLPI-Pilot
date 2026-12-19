namespace GlpiPilot.Core;

/// <summary>The worker is checked alone, outside any conversation: no turn may lift its time limit.</summary>
internal static class RelaisTurnFacts
{
    internal static bool WaitForModel => false;
}
