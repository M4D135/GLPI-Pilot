using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;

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
        // One whole backup on the workstation: the one that the rollback uses.
        void OnlyBackup(PreparedUpdate kept, Dictionary<string, string> files)
        {
            UpdateService.VerifyInventory(kept.BackupRoot, files, _deadline.Token);
            Require(Directory.GetDirectories(updates).Single(path => File.Exists(Path.Combine(path, "transaction.json"))) == kept.WorkRoot && !Directory.Exists(kept.StageRoot)
                && UpdateService.FindRollback(updates, install)?.Id == kept.Id, "An older backup or the extracted files are still on the disk.");
        }

        var changed = Path.Combine(install, Reused); var original = File.ReadAllBytes(changed); File.AppendAllText(changed, "// changed on this workstation"); var refusal = "";
        try { PreparePatch("patch-refused", install, updates); } catch (InvalidDataException error) { refusal = error.Message; }
        Require(refusal.Contains("modifiés ou supprimés sur ce poste") && refusal.Contains(Reused) && (!Directory.Exists(updates) || !Directory.EnumerateDirectories(updates).Any()),
            "A changed program file must be named and nothing prepared: " + refusal);
        File.WriteAllBytes(changed, original); Installed(before);
        Pass("The patch refuses a program file changed on the workstation, names it and prepares nothing.");

        BeginCheck("installation du correctif", 20);
        var plan = InstallFromPageAsync(install, updates).GetAwaiter().GetResult();
        Installed(plan.Files); OnlyBackup(plan, before);
        using (var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(plan.WorkRoot, "health.json"))))
            Require(receipt.RootElement.GetProperty("Version").GetString() == plan.Package.Version, "The new version did not confirm its own window.");
        Pass("From the page of the installed program, the patch of the shared folder becomes the new version; its window opens, the backup is complete, models and other files are untouched.");

        StopOwnedProcesses(); CopyDiagnostics(); // The rollback erases this update, with its receipt.
        _settingsHash = UpdateService.HashFile(Path.Combine(_state, "settings.json")); // The application saved its settings before it closed.
        BeginCheck("retour arrière demandé", 20);
        var rollback = UpdateService.PrepareRollback(UpdateService.ReadPrepared(plan.TransactionPath), updates, _deadline.Token); _plans.Add(("patch-rollback", rollback));
        Finish(rollback, LaunchRealHelper(rollback), 0, "installed"); Installed(before); OnlyBackup(rollback, plan.Files);
        Pass("The rollback asked for gives back every file of the previous version, which opens its window. Only the backup of the version it replaces is left.");

        StopOwnedProcesses(); BeginCheck("nouvelle version arrêtée au démarrage", 20);
        plan = PreparePatch("patch-stopped", install, updates);
        // A directory at the receipt path forbids the confirmation, then the new version is stopped as soon as it appears.
        Directory.CreateDirectory(Path.Combine(plan.WorkRoot, "health.json")); var helper = LaunchRealHelper(plan);
        using (var next = FindOwnedApplication(install, plan.LaunchExecutable, TimeSpan.FromSeconds(HelperBudgetSeconds))) next.Kill(entireProcessTree: true);
        Finish(plan, helper, 1, "rolled-back"); Installed(before); UpdateService.VerifyInventory(rollback.BackupRoot, plan.Files, _deadline.Token);
        Require(UpdateService.FindRollback(updates, install)?.Id == rollback.Id, "A failed update changed the backup that the rollback uses.");
        using (var restarted = FindOwnedApplication(install, plan.CurrentExecutable, TimeSpan.FromSeconds(20))) WaitForWindow(restarted, TimeSpan.FromSeconds(60));
        Pass("A new version which stops at startup is replaced by the previous one, verified and reopened. The last backup stays.");
        CleanupCompletedPlans();
    }

    /// <summary>What a person does: choose the shared folder, check the patch, confirm. The application closes itself and its helper replaces it.</summary>
    private async Task<PreparedUpdate> InstallFromPageAsync(string install, string updates)
    {
        var share = Path.Combine(_sandbox, "diffusion"); Directory.CreateDirectory(share); var published = $"GLPI-Pilot_5.9.11-vers-{_nextVersion}_Windows-x64.zip";
        File.Copy(_archive, Path.Combine(share, published)); File.WriteAllText(Path.Combine(share, "SHA256SUMS.txt"), $"{_archiveHash}  {published}\n");
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var application = Start(Path.Combine(install, "GLPI-Pilot.exe"), "--test-port", port.ToString());
        using var playwright = await Playwright.CreateAsync(); IPage page = await OpenedPageAsync(playwright, application, port);
        page.SetDefaultTimeout(60_000); await page.Locator("body[data-ready=true]").WaitForAsync();
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        if (!await page.Locator(".sidebar").IsVisibleAsync()) await Button("Navigation").ClickAsync();
        foreach (var step in new[] { ".nav-item[data-page='settings']", "[data-settings-nav=entretien]", "[data-open-panel=updates]" }) await page.Locator(step).ClickAsync();
        await page.GetByLabel("Dossier de diffusion", new() { Exact = true }).FillAsync(share);
        await Button("Enregistrer le dossier").ClickAsync(); await page.GetByText("Dossier de diffusion enregistré.").First.WaitForAsync();
        foreach (var name in new[] { "Rechercher le pack réseau", "Copier et vérifier le pack réseau", "Copier et vérifier" }) await Button(name).ClickAsync();
        await Assertions.Expect(page.GetByText("Copie du pack partagé, puis vérification")).ToBeInViewportAsync();
        var confirm = Button("Fermer GLPI Pilot et installer cette version"); await Assertions.Expect(confirm).ToBeEnabledAsync(new() { Timeout = 600_000 });
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Pack préparé", Exact = true })).ToBeInViewportAsync();
        await page.ScreenshotAsync(new() { Path = Path.Combine(_output, "correctif-verifie.png") });
        var plan = UpdateService.ReadPrepared(Directory.EnumerateFiles(updates, "transaction.json", SearchOption.AllDirectories).Single()); _plans.Add(("patch-installed", plan));
        foreach (var button in new[] { confirm, Button("Je l’ai comparée, continuer"), Button("Fermer et installer") }) await button.ClickAsync();
        var helper = FindOwnedApplication(Path.Combine(plan.WorkRoot, "helper"), plan.CurrentExecutable, TimeSpan.FromSeconds(HelperBudgetSeconds)); _ = helper.SafeHandle;
        Finish(plan, helper, 0, "installed"); Require(application.HasExited, "The installed application is still open."); return plan;
    }

    private async Task<IPage> OpenedPageAsync(IPlaywright playwright, System.Diagnostics.Process application, int port)
    {
        while (true)
        {
            Require(!application.HasExited, "The installed application closed before its page opened."); await Task.Delay(500, _deadline.Token);
            try
            {
                var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{port}", new() { Timeout = 5000 });
                if (browser.Contexts.SelectMany(context => context.Pages).FirstOrDefault(page => page.Url.StartsWith("https://glpi-pilot.local/", StringComparison.Ordinal)) is { } opened) return opened;
            }
            catch (Exception error) when (error is PlaywrightException or TimeoutException) { /* The window is still opening. */ }
        }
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
        var outcome = UpdateService.ReadLastOutcome(Path.GetDirectoryName(plan.WorkRoot)!); Log($"RESULT: {applied.State}; the helper left {(DateTimeOffset.UtcNow - outcome?.At)?.TotalSeconds:F1} s later.");
        Require(helper.ExitCode == exitCode && applied.State == state, $"Expected {state}, got {applied.State} (exit {helper.ExitCode}). " + outcome?.Detail);
    }
}
