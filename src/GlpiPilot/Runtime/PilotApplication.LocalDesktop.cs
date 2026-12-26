using System.Text.Json;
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

internal sealed record LocalDesktopAccess(string Role, long Revision, long SessionVersion);
internal sealed record LocalDesktopResult(bool Executed, string Message);

/// <summary>Closed host commands. A page chooses a task, never an address, arguments or confirmation text.</summary>
internal sealed class LocalDesktopCommand
{
    internal string Label { get; }
    internal string? Destination { get; }

    private LocalDesktopCommand(string label, string? destination)
    {
        Label = label;
        Destination = destination;
    }

    private static LocalDesktopCommand? Read(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Count() != 1
            || !args.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.String) return null;
        return task.GetString() switch
        {
            "sound" => new("Son", "ms-settings:sound"),
            "display" => new("Affichage", "ms-settings:display"),
            "printers" => new("Imprimantes et scanners", "ms-settings:printers"),
            "network" => new("Réseau et Internet", "ms-settings:network-status"),
            "bluetooth" => new("Bluetooth et appareils", "ms-settings:bluetooth"),
            "storage" => new("Stockage", "ms-settings:storagesense"),
            "updates" => new("Windows Update", "ms-settings:windowsupdate"),
            "diagnostic" => new("Diagnostic local", null),
            _ => null
        };
    }

    internal static LocalDesktopResult Run(JsonElement args, CancellationToken ct, Func<LocalDesktopAccess?> access,
        Func<LocalDesktopCommand, bool> confirm, Func<LocalDesktopCommand, LocalDesktopResult> execute)
    {
        var command = Read(args);
        if (command is null) return new(false, "Cette tâche Windows est inconnue.");
        if (ct.IsCancellationRequested) return new(false, "Demande annulée.");
        if (access() is not { Role: "tech" or "admin" } before)
            return new(false, "Cette assistance nécessite un profil technique sur le poste local déverrouillé.");
        if (ct.IsCancellationRequested || !confirm(command)) return new(false, "Demande annulée.");
        // The native dialog pumps Windows messages. The session, profile or source may have changed.
        if (access() != before || ct.IsCancellationRequested)
            return new(false, "Demande annulée ou session modifiée.");
        return execute(command);
    }
}
