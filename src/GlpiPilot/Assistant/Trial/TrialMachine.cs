using System.Runtime.InteropServices;

namespace GlpiPilot.Assistant.Trial;

/// <summary>What Windows says of the power, and the request not to fall asleep while a question is being answered.</summary>
internal static class TrialMachine
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte Line, Battery, Percent, Saver; public int Life, FullLife; }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    internal static string Power() => !OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var status) ? "inconnue" : status.Line switch { 1 => "secteur", 0 => "batterie", _ => "inconnue" };

    /// <summary>Puts the sleep timer back to zero, once. The screen and the lock of the session keep their own rules, and a battery is left alone.</summary>
    internal static void StayAwake()
    {
        const uint systemRequired = 1;
        if (OperatingSystem.IsWindows() && Power() == "secteur") SetThreadExecutionState(systemRequired);
    }
}
