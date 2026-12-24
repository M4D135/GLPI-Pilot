using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private void RegisterBackupOperations()
    {
        Register("backup.list", (_, _) => Task.FromResult<object?>(BackupState()));
        Register("backup.create", async (_, ct) =>
        {
            RequireRealBackups();
            var made = await Task.Run(() => StartupBackupService.Create(AppPaths.DataRoot, AppPaths.ApplicationVersion, WorkspaceAddition()), ct).ConfigureAwait(false);
            StartupBackupService.MarkReady(AppPaths.DataRoot, AppPaths.ApplicationVersion);
            return new { made.Message, state = BackupState() };
        });
        Register("backup.preview", async (a, ct) =>
        {
            RequireRealBackups();
            var files = StartupBackupService.Read(AppPaths.DataRoot, Text(a, "name", 200));
            var plan = await BackupPlanAsync(files, ct).ConfigureAwait(false);
            static object Rows(IReadOnlyList<TeamWorkspaceItem> items) => items.Take(50).Select(item => new { item.Id, item.Title, item.Kind }).ToArray();
            return new
            {
                hasWorkspace = files.ContainsKey(StartupBackupService.WorkspaceEntry), hasSettings = files.ContainsKey("settings.json"),
                missing = plan.Missing.Count, deleted = plan.Deleted.Count, changed = plan.Changed.Count, plan.Same, plan.Unknown, plan.Newer,
                missingRows = Rows(plan.Missing), deletedRows = Rows(plan.Deleted), changedRows = Rows(plan.Changed)
            };
        });
        Register("backup.restore", async (a, ct) =>
        {
            RequireRealBackups();
            if (!Flag(a, "confirmed")) throw new InvalidOperationException("Affichez ce que la sauvegarde contient, puis confirmez la reprise.");
            var files = StartupBackupService.Read(AppPaths.DataRoot, Text(a, "name", 200));
            var plan = await BackupPlanAsync(files, ct).ConfigureAwait(false);
            IEnumerable<TeamWorkspaceItem> chosen = Flag(a, "missing", true) ? plan.Missing : [];
            if (Flag(a, "deleted")) chosen = chosen.Concat(plan.Deleted);
            if (Flag(a, "changed")) chosen = chosen.Concat(plan.Changed);
            var (restored, left) = await WorkspaceBackup.RestoreAsync(chosen, TeamWorkspace, ct).ConfigureAwait(false);
            Publish("calendar.changed", new { restored }); Publish("library.changed", new { restored });
            return new { restored, left };
        });
        Register("backup.settings", (a, _) =>
        {
            RequireRealBackups();
            if (!Flag(a, "confirmed")) throw new InvalidOperationException("Confirmez la reprise des réglages.");
            StartupBackupService.RequestRestore(AppPaths.DataRoot, Text(a, "name", 200));
            return Task.FromResult<object?>(BackupState());
        });
    }
    private void RequireRealBackups()
    { if (IsTestMode) throw new InvalidOperationException("La démonstration ne touche pas aux sauvegardes du poste."); }
    private IReadOnlyList<(string, byte[])> WorkspaceAddition()
        => WorkspaceBackup.Read(LibrarySettings.DatabasePath) is { } content ? [(StartupBackupService.WorkspaceEntry, content)] : [];
    private Task<WorkspaceRestorePlan> BackupPlanAsync(IReadOnlyDictionary<string, byte[]> files, CancellationToken ct)
        => WorkspaceBackup.PlanAsync(files.TryGetValue(StartupBackupService.WorkspaceEntry, out var content) ? content : [], TeamWorkspace, ct);
    private static object BackupState()
    {
        var copies = StartupBackupService.List(AppPaths.DataRoot);
        return new
        {
            copies, maximum = StartupBackupService.MaximumBackups, requested = StartupBackupService.RequestedRestore(AppPaths.DataRoot), refused = StartupBackupService.RefusedRestore(AppPaths.DataRoot),
            upToDate = StartupBackupService.PreviousVersion(AppPaths.DataRoot) == AppPaths.ApplicationVersion
        };
    }
}
