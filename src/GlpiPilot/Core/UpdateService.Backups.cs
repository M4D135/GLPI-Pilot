using System.IO;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>Every update keeps the whole previous version, several gibibytes for the public pack, and the rollback only uses the last one.
/// The older ones leave the workstation once the new version has opened its window, never before.</summary>
public static partial class UpdateService
{
    /// <summary>Replaces the installed version, then keeps the backup just made and erases the older ones.</summary>
    internal static UpdateOutcome ApplyAndKeepLastBackup(PreparedUpdate value, Func<PreparedUpdate, bool> verifyStartup, CancellationToken ct = default)
    {
        // Listed before the new version runs: what it prepares as soon as it opens is not an older update.
        var older = OlderUpdates(value); var outcome = ApplyPrepared(value, verifyStartup, ct);
        if (outcome.State == "installed") Quietly(() =>
        {
            // The rollback must already find the backup just made.
            if (FindRollback(Path.GetDirectoryName(value.WorkRoot)!, value.InstallRoot)?.Id != value.Id) return;
            DeleteOwnDirectory(value.StageRoot); foreach (var update in older) Quietly(() => Erase(update));
        });
        return outcome;
    }

    /// <summary>The finished or abandoned updates of the same installation. An interrupted one may hold the only good copy of its version: it stays.</summary>
    private static List<PreparedUpdate> OlderUpdates(PreparedUpdate value)
    {
        var older = new List<PreparedUpdate>();
        Quietly(() =>
        {
            foreach (var path in Directory.GetDirectories(Path.GetDirectoryName(value.WorkRoot)!)) Quietly(() =>
            {
                var update = ReadPrepared(Path.Combine(path, "transaction.json"));
                if (update.Id != value.Id && update.InstallRoot.Equals(value.InstallRoot, StringComparison.OrdinalIgnoreCase) && update.State is "prepared" or "installed" or "rolled-back") older.Add(update);
            });
        });
        return older;
    }

    private static void Erase(PreparedUpdate update)
    {
        // Renamed in one step before anything is erased: the rollback never finds half a backup.
        var retired = Path.Combine(update.WorkRoot, "old");
        if (Directory.Exists(update.BackupRoot)) Directory.Move(update.BackupRoot, retired);
        foreach (var path in new[] { retired, update.StageRoot, Path.Combine(update.WorkRoot, "helper") }) DeleteOwnDirectory(path);
        // The transaction goes last: as long as it is there, the next update finishes the work.
        if (Directory.GetDirectories(update.WorkRoot).Length == 0) DeleteOwnDirectory(update.WorkRoot);
    }

    /// <summary>The new version is already open: a file still in use must not turn its update into a failure.</summary>
    private static void Quietly(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException) { }
    }
}
