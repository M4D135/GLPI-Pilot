using System.Text.Json;

namespace GlpiPilot.Runtime;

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
