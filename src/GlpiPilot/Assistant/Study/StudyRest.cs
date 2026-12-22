using System.Runtime.InteropServices;

namespace GlpiPilot.Assistant;

/// <summary>When the application may study by itself: a person allowed it, a technician's session is open, the computer is on mains power, nobody is
/// touching it and nothing else is running. One of these missing is enough to wait, and the page says which one.</summary>
internal sealed record StudyRest(bool Allowed, bool Technician, bool Locked, bool Unloaded, bool Busy, bool? OnMains, TimeSpan? Idle)
{
    /// <summary>How long nobody touched the computer before it is free, and after which any gesture takes it back.</summary>
    internal static readonly TimeSpan Free = TimeSpan.FromMinutes(3);
    internal const string Off = "off", Account = "account", Lock = "locked", Asleep = "asleep", Battery = "battery", Used = "used", Occupied = "busy";

    /// <summary>What prevents it, from a closed list. Empty when the study may go on. What Windows does not tell counts as a no.</summary>
    internal string Waits => !Allowed ? Off : !Technician ? Account : Locked ? Lock : Unloaded ? Asleep : OnMains != true ? Battery : !(Idle >= Free) ? Used : Busy ? Occupied : "";
}

/// <summary>What Windows says of the computer. Null where it cannot be read.</summary>
internal static class Workstation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Power { public byte Mains, Battery, Percent, Saver; public int Left, Full; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out Power power);

    /// <summary>The time since the last key or the last move of the mouse, in this session.</summary>
    internal static TimeSpan? Idle()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        // Both counters go round after 49 days: their difference stays right.
        return OperatingSystem.IsWindows() && GetLastInputInfo(ref input) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time)) : null;
    }

    internal static bool? OnMains() => OperatingSystem.IsWindows() && GetSystemPowerStatus(out var power) ? power.Mains switch { 0 => false, 1 => true, _ => null } : null;
}
