using System.Text.Json;
using GlpiPilot.Core;

// The published patch on an installed pack. Both versions are real builds of the application, and the installed one does the replacement.
internal sealed partial class WindowsUpdateFixture
{
    private string _installed = "";

    private void CheckPatch()
    {
        const string Reused = "wad/.playwright/package/cli.js";
        var install = Path.Combine(_sandbox, "patched"); var updates = Path.Combine(_state, "Updates");
        BeginCheck("correctif refusé", 20);
        foreach (var path in Directory.EnumerateFiles(_installed, "*", SearchOption.AllDirectories))
        {
            _deadline.Token.ThrowIfCancellationRequested();
            var copy = Path.Combine(install, Path.GetRelativePath(_installed, path)); Directory.CreateDirectory(Path.GetDirectoryName(copy)!); File.Copy(path, copy);
        }
        Directory.CreateDirectory(Path.Combine(install, "models")); File.WriteAllText(Path.Combine(install, "models", "fixture.bin"), "Local model");
        File.WriteAllText(Path.Combine(install, "personal-export.csv"), "Unrelated fixture file");
        var before = UpdateService.Inventory(install, _deadline.Token);
        void Installed(Dictionary<string, string> files)
        {
            UpdateService.VerifyInventory(install, files, _deadline.Token);
            Require(File.ReadAllText(Path.Combine(install, "models", "fixture.bin")) == "Local model" && File.ReadAllText(Path.Combine(install, "personal-export.csv")) == "Unrelated fixture file",
                "The models or an unrelated root file changed.");
        }

        var changed = Path.Combine(install, Reused); var original = File.ReadAllBytes(changed); File.AppendAllText(changed, "// changed on this workstation"); var refusal = "";
        try { PreparePatch("patch-refused", install, updates); } catch (InvalidDataException error) { refusal = error.Message; }
        Require(refusal.Contains("modifiés ou supprimés sur ce poste") && refusal.Contains(Reused) && (!Directory.Exists(updates) || !Directory.EnumerateDirectories(updates).Any()),
            "A changed program file must be named and nothing prepared: " + refusal);
        File.WriteAllBytes(changed, original); Installed(before);
        Pass("The patch refuses a program file changed on the workstation, names it and prepares nothing.");

        BeginCheck("installation du correctif", 20);
        var plan = PreparePatch("patch-installed", install, updates); Finish(plan, LaunchRealHelper(plan), 0, "installed");
        Installed(plan.Files); UpdateService.VerifyInventory(plan.BackupRoot, before, _deadline.Token);
        using (var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(plan.WorkRoot, "health.json"))))
            Require(receipt.RootElement.GetProperty("Version").GetString() == plan.Package.Version, "The new version did not confirm its own window.");
        Pass("The installed program rebuilds the new version from the patch and its own files; the new window opens, the backup is complete, models and other files are untouched.");

        StopOwnedProcesses(); BeginCheck("retour arrière demandé", 20);
        var rollback = UpdateService.PrepareRollback(UpdateService.ReadPrepared(plan.TransactionPath), updates, _deadline.Token); _plans.Add(("patch-rollback", rollback));
        Finish(rollback, LaunchRealHelper(rollback), 0, "installed"); Installed(before);
        Pass("The rollback asked for gives back every file of the previous version, which opens its window.");

        StopOwnedProcesses(); BeginCheck("nouvelle version arrêtée au démarrage", 20);
        plan = PreparePatch("patch-stopped", install, updates);
        // A directory at the receipt path forbids the confirmation, then the new version is stopped as soon as it appears.
        Directory.CreateDirectory(Path.Combine(plan.WorkRoot, "health.json")); var helper = LaunchRealHelper(plan);
        using (var next = FindOwnedApplication(install, plan.LaunchExecutable, TimeSpan.FromSeconds(HelperBudgetSeconds))) next.Kill(entireProcessTree: true);
        Finish(plan, helper, 1, "rolled-back"); Installed(before);
        using (var restarted = FindOwnedApplication(install, plan.CurrentExecutable, TimeSpan.FromSeconds(20))) WaitForWindow(restarted, TimeSpan.FromSeconds(60));
        Pass("A new version which stops at startup is replaced by the previous one, verified and reopened.");
        CleanupCompletedPlans();
    }

    private PreparedUpdate PreparePatch(string name, string install, string updates)
    {
        var version = JsonSerializer.Deserialize<UpdatePackageMetadata>(File.ReadAllText(Path.Combine(install, "wad", "version.json")))!.Version;
        var plan = UpdateService.PrepareAsync(_archive, _archiveHash, "", install, updates, version, new UpdatePolicy(), ct: _deadline.Token).GetAwaiter().GetResult();
        _plans.Add((name, plan)); Log($"PREPARED: {name}; {version} -> {plan.Package.Version}; {plan.Files.Count} files, {plan.Reused.Count} from the installed pack.");
        Require(plan.Reused.Count > 0, "This archive is not a patch."); return plan;
    }

    private void Finish(PreparedUpdate plan, System.Diagnostics.Process helper, int exitCode, string state)
    {
        WaitForExit(helper, TimeSpan.FromSeconds(HelperBudgetSeconds), "L’assistant de maintenance"); var applied = UpdateService.ReadPrepared(plan.TransactionPath);
        Require(helper.ExitCode == exitCode && applied.State == state, $"Expected {state}, got {applied.State} (exit {helper.ExitCode}). " + UpdateService.ReadLastOutcome(Path.GetDirectoryName(plan.WorkRoot)!)?.Detail);
    }
}
