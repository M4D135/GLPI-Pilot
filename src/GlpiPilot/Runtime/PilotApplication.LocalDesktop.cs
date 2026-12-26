using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // This is a host capability. The page never supplies a profile or the target workstation.
    internal bool CanAssistLocalDesktop => ReadLocalDesktopAccess(0) is not null;

    internal LocalDesktopAccess? ReadLocalDesktopAccess(long sessionVersion)
    {
        if (_disposed || SessionLocked || IsTestMode || AppPaths.SimulationRoot is not null
            || CurrentOperation is "app.demo" or "records.test.import" or "records.test.exit" or "profile.select" or "profile.configure"
            || Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE") == "1"
            || Result?.Provenance?.SourceKind == "demo" || !LocalConsole()) return null;

        var role = CurrentAudience;
        if (role is not ("tech" or "admin")
            || !AdministrationCapabilities.Choices(AdministrationCapabilities.Deployment().Ceiling).Contains(role)) return null;
        return new(role, Revision, sessionVersion);
    }

    private static bool LocalConsole()
    {
#if GLPI_AIPILOT_DESKTOP
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive || System.Windows.Forms.SystemInformation.TerminalServerSession)
            return false;
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        return WTSGetActiveConsoleSessionId() == (uint)current.SessionId;
#else
        return false;
#endif
    }

#if GLPI_AIPILOT_DESKTOP
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();
#endif
}
