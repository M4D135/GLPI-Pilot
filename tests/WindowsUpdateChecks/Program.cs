using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// This harness never targets an installed application or fetches a release. It runs
// the actual packaged EXE and its maintenance helper against disposable pack copies.
return new WindowsUpdateFixture().Run(args);

internal sealed partial class WindowsUpdateFixture
{
    private readonly string _owner = Guid.NewGuid().ToString("N");
    private readonly List<Process> _started = new();
    private readonly List<string> _messages = new();
    private readonly List<(string Name, PreparedUpdate Plan)> _plans = new();
    // Budget propre à chaque contrôle. Un seul sablier de 15 minutes pour les quatre laissait l'expiration
    // remonter depuis le premier appel venu — ici une simple vérification d'inventaire — alors que la phase
    // réellement lente était une autre, et un contrôle lent affamait tous les suivants.
    private const int CheckBudgetMinutes = 12;
    private CancellationTokenSource _deadline = new(TimeSpan.FromMinutes(CheckBudgetMinutes));
    private string _phase = "préparation du fixture";
    private int _budgetMinutes = CheckBudgetMinutes;
    private readonly Stopwatch _phaseWatch = new();
    private const string V4Sha256 = "601e94271257fdcaa9996f8d29f22c3da9eaa67f5ff5c4d133aa820833c95cd7";
    private string _sandbox = "", _output = "", _archive = "", _archiveHash = "", _state = "", _previousArchive = "", _nextCommit = "", _nextVersion = "";
    private string _settingsHash = "";
    private byte[]? _deploymentDefault;
    private string _deploymentHash = "";
    private bool _createdState, _createdSandbox;
    private int _passed;

    public int Run(string[] arguments)
    {
        var success = false;
        try
        {
            _installed = arguments is [_, _, "--patch", var folder] ? Path.GetFullPath(folder) : "";
            if (arguments.Length != 3 && _installed.Length == 0) throw new ArgumentException("Usage: WindowsUpdateChecks <PROD-LIGHT-or-PROD-pack.zip> <isolated-log-directory> <synthetic-deployment-default.json>, or WindowsUpdateChecks <patch.zip> <isolated-log-directory> --patch <installed-pack-directory>");
            Require(OperatingSystem.IsWindows(), "NOT RUN: this test requires real Windows process and file-lock behavior.");
            using (var current = Process.GetCurrentProcess()) Require(Environment.UserInteractive && current.SessionId != 0, "An interactive Windows desktop is required.");
            foreach (var existing in new[] { "GLPI-Pilot", "GLPI-Pilot-Admin" }.SelectMany(Process.GetProcessesByName))
                using (existing) Require(existing.HasExited, "An existing GLPI-Pilot process prevents an isolated update test.");
            _archive = Path.GetFullPath(arguments[0]); Require(File.Exists(_archive), "The already-built release pack does not exist.");
            _previousArchive = Environment.GetEnvironmentVariable("GLPI_TEST_V4_PACK") ?? "";
            var pinned = typeof(WindowsUpdateFixture).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>().SingleOrDefault(a => a.Key == "MigrationSha256")?.Value;
            Require(_installed.Length > 0 || File.Exists(_previousArchive) && UpdateService.HashFile(_previousArchive) == (pinned ?? V4Sha256),
                "GLPI_TEST_V4_PACK must match the v4.0.19 PROD-LIGHT digest pinned at build time.");
            using (var next = ZipFile.OpenRead(_archive))
            {
                Require(next.GetEntry(UpdateService.AdminExecutable) == null, "The v5 pack must have one launcher.");
                using var metadata = next.GetEntry("wad/version.json")!.Open();
                var package = JsonSerializer.Deserialize<UpdatePackageMetadata>(metadata)!; _nextCommit = package.SourceCommit; _nextVersion = package.Version;
            }
            if (arguments.Length == 3)
            {
                var deploymentPath = Path.GetFullPath(arguments[2]);
                Require(File.Exists(deploymentPath) && new FileInfo(deploymentPath).Length is > 0 and <= 8 * 1024 * 1024,
                    "The synthetic deployment fixture must exist and remain bounded.");
                _deploymentDefault = File.ReadAllBytes(deploymentPath); _deploymentHash = UpdateService.HashFile(deploymentPath);
                using var document = JsonDocument.Parse(_deploymentDefault);
                Require(document.RootElement.GetProperty("Schema").GetString() == "glpi-pilot.deployment"
                    && document.RootElement.GetProperty("SchemaVersion").GetInt32() == 1 && document.RootElement.TryGetProperty("Settings", out _),
                    "The native update fixture must be a real complete deployment envelope.");
            }
            _output = Path.GetFullPath(arguments[1]); UpdateService.EnsureNoLinks(_output); Directory.CreateDirectory(_output);
            _sandbox = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Update-" + _owner); UpdateService.EnsureNoLinks(_sandbox);
            Require(!Directory.Exists(_sandbox), "The unique fixture directory already exists.");
            Directory.CreateDirectory(_sandbox); _createdSandbox = true; File.WriteAllText(Path.Combine(_sandbox, "fixture-owner.txt"), _owner);
            _state = Path.Combine(_sandbox, "GLPI-Pilot-Checks-State");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", _state);
            Require(AppPaths.TestDataRoot == _state && AppPaths.DataRoot == _state, "The guarded isolated profile was not accepted.");
            UpdateService.EnsureNoLinks(_state); Directory.CreateDirectory(_state); _createdState = true;
            File.WriteAllText(Path.Combine(_state, "fixture-owner.txt"), _owner);
            UpdateService.WriteJson(Path.Combine(_state, "settings.json"), new
            {
                PortalUrl = "https://glpi.example.invalid/front/ticket.php", Theme = "dark", ExportFolder = Path.Combine(_sandbox, "exports"),
                Interface = new { OnboardingCompleted = true }, Automation = new { CollectOnStartup = false, ScheduledExtraction = false, ResumeAfterReconnect = false }
            });
            _settingsHash = UpdateService.HashFile(Path.Combine(_state, "settings.json"));
            _archiveHash = UpdateService.HashFile(_archive);
            Log("Fixture copies only. The guarded temporary profile isolates all state. No GLPI session or browser extraction is requested; the real WebView2 (Evergreen for PROD-LIGHT, embedded for PROD) renders locally.");

            if (_installed.Length > 0) CheckPatch(); else CheckRelease();
            Require(UpdateService.HashFile(Path.Combine(_state, "settings.json")) == _settingsHash, "Synthetic settings changed during the update tests.");
            Require(UpdateService.HashFile(_archive) == _archiveHash, "The original CI release archive changed.");
            success = true;
        }
        catch (OperationCanceledException error)
        {
            Log($"FAIL: délai de {_budgetMinutes} min dépassé pendant « {_phase} » après "
                + $"{_phaseWatch.Elapsed.TotalSeconds:F0} s : {error.Message}");
        }
        catch (Exception error) { Log("FAIL: " + error); }
        finally
        {
            try { StopOwnedProcesses(); }
            catch (Exception error) { success = false; Log("FAIL: fixture process cleanup: " + error.Message); }
            try { CopyDiagnostics(); }
            catch (Exception error) { success = false; Log("FAIL: diagnostic copy: " + error.Message); }
            try
            {
                if (_createdState) DeleteOwnedDirectory(_state);
                if (_createdSandbox) DeleteOwnedDirectory(_sandbox);
            }
            catch (Exception error) { success = false; Log("FAIL: fixture directory cleanup: " + error.Message); }
            foreach (var process in _started) process.Dispose();
            _deadline.Dispose();
            if (_output.Length > 0) File.WriteAllLines(Path.Combine(_output, "windows-update-fixture.log"), _messages, new UTF8Encoding(false));
        }
        if (!success) return 1;
        Console.WriteLine($"{_passed}/4 Windows {(_installed.Length > 0 ? "patch" : "update")} checks passed.");
        return _passed == 4 ? 0 : 1;
    }

    private void CheckRelease()
    {
        BeginCheck("application déjà en cours d’exécution"); CheckRunningProcess(); CleanupCompletedPlans();
        // Mesuré sur le runner qualifié : ce contrôle à lui seul a consommé 730 s (deux copies de pack de
        // 655 fichiers, deux vrais démarrages d'EXE et quatre ré-inventaires complets). Son budget propre
        // évite qu'il affame les trois autres, comme le faisait le sablier unique de 15 minutes.
        BeginCheck("exécutable verrouillé pendant le remplacement", 20); CheckLockedExecutable(); CleanupCompletedPlans();
        // Ces deux controles laissent l'assistant real faire son travail : leur budget doit depasser le
        // budget de l'assistant lui-meme (HelperBudgetSeconds), sinon c'est le controle qui lache le premier.
        BeginCheck("migration v4 Standard vers v5", 20); CheckHealthyReplacement(dual: false); CleanupCompletedPlans();
        BeginCheck("migration v4 double et restauration explicite des deux lanceurs", 20); CheckHealthyReplacement(dual: true); CleanupCompletedPlans();
        BeginCheck("retour arrière après démarrage raté", 20); CheckFailedStartupRollback(); CleanupCompletedPlans();
    }

    // Chaque contrôle repart avec son propre budget et sa propre horloge : une échéance est ainsi toujours
    // attribuée à la phase qui l'a consommée, jamais au hasard du premier appel qui la remarque.
    private void BeginCheck(string phase, int budgetMinutes = CheckBudgetMinutes)
    {
        _deadline.Dispose();
        _deadline = new CancellationTokenSource(TimeSpan.FromMinutes(budgetMinutes));
        _phase = phase;
        _budgetMinutes = budgetMinutes;
        _phaseWatch.Restart();
        // Sans cette trace, un controle long est indistinguable d'un controle bloque : on ne voyait que le
        // dernier PREPARED, des minutes apres, et rien n'indiquait lequel des quatre tournait vraiment.
        Log($"DEBUT: {phase} (budget {budgetMinutes} min)");
    }

    private void CheckRunningProcess()
    {
        var plan = Prepare("running-process");
        var app = Start(Path.Combine(plan.InstallRoot, UpdateService.AdminExecutable));
        WaitForWindow(app, TimeSpan.FromSeconds(30));
        try
        {
            var refused = false;
            try { UpdateService.ApplyPrepared(plan, _ => throw new InvalidOperationException("Health callback must not run."), _deadline.Token); }
            catch (IOException) { refused = true; }
            Require(refused, "A running application was not rejected before replacement.");
            UpdateService.VerifyInventory(plan.InstallRoot, plan.PreviousFiles, _deadline.Token);
            Require(!Directory.Exists(plan.BackupRoot), "Running-process rejection unexpectedly started a backup or replacement.");
            Pass("An actual running packaged Admin application prevents replacement; every original file remains unchanged.");
        }
        finally { StopOwnedProcesses(); }
    }

    private void CheckLockedExecutable()
    {
        var plan = Prepare("locked-executable"); var healthCalled = false;
        using (var held = new FileStream(Path.Combine(plan.InstallRoot, "GLPI-Pilot.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = UpdateService.ApplyPrepared(plan, _ => { healthCalled = true; return true; }, _deadline.Token);
            Require(result.State == "rolled-back" && !healthCalled, "A locked EXE must abort before launching the new application.");
            UpdateService.VerifyInventory(plan.InstallRoot, plan.PreviousFiles, _deadline.Token);
            UpdateService.VerifyInventory(plan.BackupRoot, plan.PreviousFiles, _deadline.Token);
        }
        CleanupCompletedPlans();
        var blockedRollback = Prepare("locked-rollback"); FileStream? heldNew = null;
        try
        {
            var result = UpdateService.ApplyPrepared(blockedRollback, _ =>
            {
                heldNew = new FileStream(Path.Combine(blockedRollback.InstallRoot, "GLPI-Pilot.exe"), FileMode.Open, FileAccess.Read, FileShare.Read);
                return false;
            }, _deadline.Token);
            Require(result.State == "recovery-needed", "A lock which prevents rollback must be reported explicitly, never as a successful restoration.");
            Require(result.Detail.Contains("Échec initial :") && result.Detail.Contains("Restauration :"), "Both the failed startup and blocked restoration must remain diagnosable.");
            UpdateService.VerifyInventory(blockedRollback.BackupRoot, blockedRollback.PreviousFiles, _deadline.Token);
            UpdateService.VerifyInventory(Path.Combine(blockedRollback.InstallRoot, ".glpi-previous-" + blockedRollback.Id), blockedRollback.PreviousFiles, _deadline.Token);
        }
        finally { heldNew?.Dispose(); }
        Pass("Windows file locks abort replacement safely; if restoration is itself blocked, exact old binaries and the independent backup remain available with an explicit recovery-needed result.");
    }

    private void CheckHealthyReplacement(bool dual)
    {
        var plan = Prepare(dual ? "healthy-migration-dual" : "healthy-migration-standard", omitAdmin: !dual, adminLauncher: dual);
        try
        {
            var helper = LaunchRealHelper(plan); WaitForExit(helper, TimeSpan.FromSeconds(HelperBudgetSeconds), "L’assistant de maintenance du remplacement sain");
            Require(helper.ExitCode == 0, "The real maintenance helper did not accept the rendered application window.");
            var applied = UpdateService.ReadPrepared(plan.TransactionPath);
            Require(!File.Exists(Path.Combine(plan.InstallRoot, UpdateService.AdminExecutable)) && !applied.Files.ContainsKey(UpdateService.AdminExecutable), "A Standard-only installation must not regain the removed Admin launcher.");
            Require(applied.State == "installed", "The transaction was not marked installed.");
            UpdateService.VerifyInventory(plan.InstallRoot, plan.Files, _deadline.Token);
            UpdateService.VerifyInventory(plan.BackupRoot, plan.PreviousFiles, _deadline.Token);
            Require(File.ReadAllText(Path.Combine(plan.InstallRoot, "personal-export.csv")) == "Unrelated fixture file", "An unrelated root file changed.");
            VerifyDeploymentDefault(plan.InstallRoot); VerifyDeploymentDefault(plan.BackupRoot, legacy: false);
            using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(plan.WorkRoot, "health.json")));
            Require(receipt.RootElement.GetProperty("Nonce").GetString() == plan.HealthNonce
                && receipt.RootElement.GetProperty("Version").GetString() == plan.Package.Version, "The real application's startup receipt is invalid.");
            using var app = Process.GetProcessById(receipt.RootElement.GetProperty("ProcessId").GetInt32());
            Require(IsOwned(app) && !app.HasExited, "The healthy application was not left running from its fixture installation.");
            if (dual)
            {
                // Starting with the real v4 Admin helper exercises its old transaction schema. The v5
                // helper must now restore both v4 launchers and start a verified v4 application.
                StopOwnedProcesses(); CopyDiagnostics(); // The rollback erases this update, with its receipt.
                BeginCheck("restauration manuelle des deux lanceurs v4",20);
                var rollback=UpdateService.PrepareRollback(applied,Path.Combine(_state,"Updates"),_deadline.Token);
                Require(rollback.Files.ContainsKey(UpdateService.AdminExecutable) && rollback.Package.Version=="4.0.19",
                    "The manual rollback must retain the previous v4 Admin launcher.");
                _plans.Add(("manual-v5-rollback",rollback));
                var back=LaunchRealHelper(rollback); WaitForExit(back,TimeSpan.FromSeconds(HelperBudgetSeconds),"L’assistant v5 de restauration v4");
                Require(back.ExitCode==0 && UpdateService.ReadPrepared(rollback.TransactionPath).State=="installed","The v5 helper did not restore the old release.");
                UpdateService.VerifyInventory(plan.InstallRoot,plan.PreviousFiles,_deadline.Token);
                VerifyDeploymentDefault(plan.InstallRoot);
                using var restored=FindOwnedApplication(plan.InstallRoot,rollback.LaunchExecutable,TimeSpan.FromSeconds(20));
                WaitForWindow(restored,TimeSpan.FromSeconds(30));
                Pass("Verified v4.0.19 dual and trimmed Standard migrate to the unified v5. The v5 helper restores the exact dual v4 pack and receives the old application's health receipt.");
            }
        }
        finally { StopOwnedProcesses(); }
    }

    private void CheckFailedStartupRollback()
    {
        var plan = Prepare("missing-health-receipt", adminLauncher: true);
        // A directory at the receipt path denies the app's atomic file write. The
        // real new window can open, but cannot acknowledge: the helper must stop it.
        Directory.CreateDirectory(Path.Combine(plan.WorkRoot, "health.json"));
        try
        {
            var helper = LaunchRealHelper(plan); WaitForExit(helper, TimeSpan.FromSeconds(HelperBudgetSeconds), "L’assistant de maintenance du refus de recu de sante");
            Require(helper.ExitCode == 1, "The missing receipt was incorrectly accepted.");
            var applied = UpdateService.ReadPrepared(plan.TransactionPath);
            Require(applied.State == "rolled-back", "The helper did not complete rollback: " + applied.State + ". " + UpdateService.ReadLastOutcome(Path.GetDirectoryName(plan.WorkRoot)!)?.Detail);
            UpdateService.VerifyInventory(plan.InstallRoot, plan.PreviousFiles, _deadline.Token);
            UpdateService.VerifyInventory(plan.BackupRoot, plan.PreviousFiles, _deadline.Token);
            Require(File.Exists(Path.Combine(plan.InstallRoot, "wad", "update-fixture.txt")), "A file unique to the original pack was not restored.");
            var restarted = FindOwnedApplication(plan.InstallRoot, plan.CurrentExecutable, TimeSpan.FromSeconds(20));
            using (restarted) WaitForWindow(restarted, TimeSpan.FromSeconds(30));
            Require(File.ReadAllText(Path.Combine(plan.InstallRoot, "personal-export.csv")) == "Unrelated fixture file", "An unrelated root file changed during rollback.");
            VerifyDeploymentDefault(plan.InstallRoot); VerifyDeploymentDefault(plan.BackupRoot, legacy: false);
            Pass("Missing startup acknowledgement stops the new process, restores both verified launchers and the exact wad deployment default, then reopens the previous Admin fixture pack.");
        }
        finally { StopOwnedProcesses(); }
    }

    private PreparedUpdate Prepare(string name, bool omitAdmin = false, bool adminLauncher = false)
    {
        _deadline.Token.ThrowIfCancellationRequested();
        var root = Path.Combine(_sandbox, name); Directory.CreateDirectory(root);
        // ZIP extraction is confined to the newly-created fixture root. The
        // production preparation below then verifies the entire release manifest.
        using (var stream = File.OpenRead(_previousArchive))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            Require(archive.Entries.Count <= UpdateService.MaximumFiles + 5000, "Too many fixture archive entries.");
            long bytes = 0;
            foreach (var entry in archive.Entries)
            {
                _deadline.Token.ThrowIfCancellationRequested();
                var directory = entry.FullName.EndsWith('/'); var relative = UpdateService.ValidRelativePath(directory ? entry.FullName.TrimEnd('/') : entry.FullName);
                Require(relative == "GLPI-Pilot.exe" || relative == UpdateService.AdminExecutable || relative == "wad" || relative.StartsWith("wad/", StringComparison.Ordinal), "Unexpected fixture archive root.");
                Require((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) == 0 && ((entry.ExternalAttributes >> 16) & 0xf000) != 0xa000, "Fixture links are forbidden.");
                var destination = UpdateService.Combine(root, relative);
                if (directory) { Directory.CreateDirectory(destination); continue; }
                Require(entry.Length <= UpdateService.MaximumFileBytes && (bytes += entry.Length) <= UpdateService.MaximumPayloadBytes, "Fixture archive exceeds its size bound.");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open(); using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[65536]; long written = 0; int count;
                while ((count = input.Read(buffer)) > 0) { _deadline.Token.ThrowIfCancellationRequested(); Require((written += count) <= entry.Length, "Fixture entry exceeds its declared size."); output.Write(buffer, 0, count); }
                Require(written == entry.Length, "Fixture archive entry is truncated.");
            }
        }
        if (omitAdmin) File.Delete(Path.Combine(root, UpdateService.AdminExecutable));
        if (_deploymentDefault is not null)
        {
            var deploymentPath = Path.Combine(root, UpdateService.DeploymentDefaultRelativePath);
            var legacyPath = Path.Combine(root, UpdateService.DeploymentDefaultFileName);
            Require(!File.Exists(deploymentPath) && !File.Exists(legacyPath), "The published pack must not contain an operator's deployment default.");
            File.WriteAllBytes(deploymentPath, _deploymentDefault);
            File.WriteAllText(legacyPath, "Legacy root fixture retained; the valid wad default takes precedence.", new UTF8Encoding(false));
        }
        var metadataPath = Path.Combine(root, "wad", "version.json");
        var metadata = JsonSerializer.Deserialize<UpdatePackageMetadata>(File.ReadAllText(metadataPath)) ?? throw new InvalidDataException("No fixture version metadata.");
        Require(metadata.Version == "4.0.19" && metadata.Edition == "PROD-LIGHT" &&
            metadata.SourceCommit == "1fccdf99977924f39853cdf9216826e58fbcfcd1" &&
            UpdateService.HashFile(Path.Combine(root,"GLPI-Pilot.exe"))==metadata.ExecutableSha256,
            "The previous fixture must originate from the verified v4.0.19 source commit.");
        if (!omitAdmin) Require(UpdateService.HashFile(Path.Combine(root,UpdateService.AdminExecutable))==metadata.AdminExecutableSha256,
            "The previous Admin launcher must be the exact v4 binary.");
        File.WriteAllText(Path.Combine(root, "wad", "update-fixture.txt"), "Only the previous fixture pack contains this file.");
        File.WriteAllText(Path.Combine(root, "personal-export.csv"), "Unrelated fixture file");
        var prepared = UpdateService.PrepareAsync(_archive, _archiveHash, _nextCommit, root, Path.Combine(_state, "Updates"), metadata.Version, new UpdatePolicy(), ct: _deadline.Token).GetAwaiter().GetResult();
        if (_deploymentDefault is not null)
        {
            Require(prepared.Files.TryGetValue(UpdateService.DeploymentDefaultRelativePath, out var hash) && hash == _deploymentHash,
                "The transaction must include the independently preserved default's exact hash.");
            VerifyDeploymentDefault(prepared.StageRoot, legacy: false); VerifyDeploymentDefault(root);
        }
        if (adminLauncher) { prepared.CurrentExecutable = UpdateService.AdminExecutable; UpdateService.WriteJson(prepared.TransactionPath, prepared); }
        Require(prepared.Signature.Status is "Valid" or "NotSigned", "The Windows Authenticode verifier did not return an explicit result.");
        _plans.Add((name, prepared)); Log("PREPARED: " + name + "; signature=" + prepared.Signature.Status + "; files=" + prepared.Files.Count);
        return prepared;
    }

    private void VerifyDeploymentDefault(string root, bool legacy = true)
    {
        if (_deploymentDefault is null) return;
        var path = Path.Combine(root, UpdateService.DeploymentDefaultRelativePath);
        Require(File.Exists(path) && UpdateService.HashFile(path) == _deploymentHash && File.ReadAllBytes(path).SequenceEqual(_deploymentDefault),
            "The native update or rollback changed the operator's wad deployment default.");
        if (legacy) Require(File.ReadAllText(Path.Combine(root, UpdateService.DeploymentDefaultFileName)) == "Legacy root fixture retained; the valid wad default takes precedence.",
            "The update changed the untouched legacy root default.");
    }

    private Process LaunchRealHelper(PreparedUpdate plan)
    {
        var executable = Path.Combine(plan.WorkRoot, "helper", "GLPI-Pilot.exe"); Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.Copy(Path.Combine(plan.InstallRoot, plan.CurrentExecutable), executable, false);
        // A real, already-terminated process models the original app's orderly
        // exit. The helper still checks the saved PID and process creation time.
        using (var parent = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
            { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "/d", "/c", "exit", "0" } }) ?? throw new IOException("Unable to create the closed-parent fixture."))
        {
            plan.ParentProcessId = parent.Id; plan.ParentStartedUtcTicks = parent.StartTime.ToUniversalTime().Ticks;
            Require(parent.WaitForExit(5000), "The parent fixture did not close.");
        }
        UpdateService.WriteJson(plan.TransactionPath, plan);
        return Start(executable, "--apply-update", plan.TransactionPath);
    }

    private Process Start(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var temporary = Path.Combine(_sandbox, "temporary"); Directory.CreateDirectory(temporary);
        start.Environment["GLPI_PILOT_TEST_MODE"] = "1"; start.Environment["GLPI_PILOT_TEST_ROOT"] = _state;
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(temporary, "bundles");
        var process = Process.Start(start) ?? throw new IOException("A fixture process did not start."); _started.Add(process); return process;
    }

    // L'assistant de maintenance emballe puis re-hache un pack PROD de 566 MB et garde une copie de retour
    // arriere verifiee. Sur un banc partage ou la memoire hote est rare, plus rien ne sort du cache disque et
    // 300 s ne suffisaient plus. Le nom et le temps ecoule sont exiges : sans eux l'echec ne disait ni quel
    // assistant avait lache, ni depuis combien de temps on l'attendait.
    public const int HelperBudgetSeconds = 900;

    private void WaitForExit(Process process, TimeSpan timeout, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!process.WaitForExit(100))
        {
            _deadline.Token.ThrowIfCancellationRequested();
            Require(watch.Elapsed < timeout,
                $"{what} n'a pas rendu la main apres {watch.Elapsed.TotalSeconds:F0} s (limite {timeout.TotalSeconds:F0} s) pendant « {_phase} ».");
        }
    }
    private void WaitForWindow(Process process, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            _deadline.Token.ThrowIfCancellationRequested(); Require(!process.HasExited, "The packaged fixture process exited before opening its window.");
            process.Refresh(); if (process.MainWindowHandle != IntPtr.Zero) return; Thread.Sleep(100);
        }
        throw new TimeoutException("The packaged fixture did not open a visible window.");
    }
    private Process FindOwnedApplication(string install, string launcher, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            _deadline.Token.ThrowIfCancellationRequested();
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(launcher)))
            {
                var selected = false;
                try { if (!process.HasExited && string.Equals(process.MainModule?.FileName, Path.Combine(install, launcher), StringComparison.OrdinalIgnoreCase)) { selected = true; return process; } }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { /* A process which starts or ends cannot be read yet. */ }
                finally { if (!selected) process.Dispose(); }
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("The previous fixture application was not reopened after rollback.");
    }
    private bool IsOwned(Process process)
    {
        try
        {
            var path = process.MainModule?.FileName;
            return path != null && (_createdSandbox && UpdateService.Within(path, _sandbox) || _createdState && UpdateService.Within(path, Path.Combine(_state, "Updates")));
        }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
    private void StopOwnedProcesses()
    {
        var watch = Stopwatch.StartNew();
        var owned = new Dictionary<int, (Process Process, bool Application)>();
        int Remaining(int maximum) => (int)Math.Clamp(40000 - watch.ElapsedMilliseconds, 0, maximum);
        void CaptureOwned()
        {
            foreach (var name in new[] { "GLPI-Pilot", "GLPI-Pilot-Admin", "msedgewebview2", "node", "notification_helper", "platform_experiences_helper" })
                foreach (var process in Process.GetProcessesByName(name))
                {
                    var retained = false;
                    try
                    {
                        if (!IsOwned(process) || process.HasExited || owned.ContainsKey(process.Id)) continue;
                        // Retain the process handle before stopping its host: MainModule
                        // can become inaccessible while a descendant is still exiting.
                        _ = process.Handle;
                        owned.Add(process.Id, (process, name is "GLPI-Pilot" or "GLPI-Pilot-Admin")); retained = true;
                    }
                    catch (InvalidOperationException) { }
                    finally { if (!retained) process.Dispose(); }
                }
        }
        void Stop(Process process, bool closeWindow)
        {
            if (process.HasExited) return;
            if (closeWindow)
            {
                var requested = false;
                try { process.Refresh(); requested = process.CloseMainWindow(); }
                catch (InvalidOperationException) when (process.HasExited) { return; }
                if (requested && process.WaitForExit(Remaining(25000))) return;
            }
            else if (process.WaitForExit(Remaining(5000))) return;
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { return; }
            Require(process.WaitForExit(Remaining(5000)), "An owned fixture process did not stop within the cleanup deadline.");
        }
        try
        {
            CaptureOwned();
            // Stop a directly started helper first so it cannot launch another app.
            // A visible app gets its normal close path, which disposes its WebView.
            foreach (var process in _started.AsEnumerable().Reverse()) Stop(process, closeWindow: true);
            while (true)
            {
                CaptureOwned();
                var pending = owned.Values.Where(item => !item.Process.HasExited).OrderByDescending(item => item.Application).ToArray();
                if (pending.Length == 0) return;
                Require(watch.Elapsed < TimeSpan.FromSeconds(40), "Fixture processes remained after the cleanup deadline.");
                foreach (var item in pending) Stop(item.Process, item.Application);
            }
        }
        finally { foreach (var item in owned.Values) item.Process.Dispose(); }
    }

    private void CleanupCompletedPlans()
    {
        StopOwnedProcesses(); CopyDiagnostics();
        // Each fixed runtime is ~700 MB. Release each completed case before preparing
        // another; keep only the small diagnostic evidence in the output directory.
        foreach (var (_, plan) in _plans)
            foreach (var root in new[] { plan.InstallRoot, plan.WorkRoot })
            {
                if (!Directory.Exists(root)) continue;
                Require(UpdateService.Within(root, _sandbox) && root != _sandbox && root != _state,
                    "An update fixture plan escaped its owned temporary root.");
                UpdateService.EnsureNoLinks(root);
                File.WriteAllText(Path.Combine(root, "fixture-owner.txt"), _owner);
                DeleteOwnedDirectory(root);
            }
    }

    private void CopyDiagnostics()
    {
        if (_output.Length == 0) return;
        foreach (var (name, plan) in _plans)
        {
            var folder = Path.Combine(_output, name); Directory.CreateDirectory(folder);
            foreach (var file in new[] { "transaction.json", "outcome.json", "health.json" })
                if (File.Exists(Path.Combine(plan.WorkRoot, file))) File.Copy(Path.Combine(plan.WorkRoot, file), Path.Combine(folder, file), true);
        }
        if (_createdState && Directory.Exists(Path.Combine(_state, "Logs")))
        {
            var logs = Path.Combine(_output, "application-logs"); Directory.CreateDirectory(logs);
            foreach (var file in Directory.EnumerateFiles(Path.Combine(_state, "Logs"), "*.log").Take(30)) File.Copy(file, Path.Combine(logs, Path.GetFileName(file)), true);
        }
    }
    private void DeleteOwnedDirectory(string root)
    {
        Require(_createdSandbox && (root == _sandbox || UpdateService.Within(root, _sandbox)), "Cleanup escaped its owned temporary root.");
        UpdateService.EnsureNoLinks(root);
        var marker = Path.Combine(root, "fixture-owner.txt");
        Require(File.Exists(marker) && new FileInfo(marker).Length == _owner.Length && File.ReadAllText(marker) == _owner, "Cleanup ownership marker was changed; the directory was left intact.");
        // Recursive deletion may remove the marker before encountering a locked
        // runtime DLL. Keep this validated ownership proof for this bounded call.
        var watch = Stopwatch.StartNew(); var retried = false;
        while (true)
        {
            UpdateService.EnsureNoLinks(root);
            if (!Directory.Exists(root)) return;
            var pending = new Stack<string>(); pending.Push(root);
            while (pending.Count > 0)
                foreach (var path in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var attributes = File.GetAttributes(path); Require((attributes & FileAttributes.ReparsePoint) == 0, "An unexpected link prevents recursive fixture cleanup.");
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(path);
                }
            try
            {
                Directory.Delete(root, true);
                if (retried) Log("CLEANUP: owned runtime files released after " + watch.ElapsedMilliseconds + " ms.");
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && (error is IOException or UnauthorizedAccessException)
                && (error.HResult & 0xffff) is 5 or 32 or 33 && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (!retried) Log("CLEANUP: waiting up to 10 seconds for owned runtime files to be released (Windows " + (error.HResult & 0xffff) + ").");
                retried = true; Thread.Sleep((int)Math.Min(100, Math.Max(1, 10000 - watch.ElapsedMilliseconds)));
            }
        }
    }
    private void Pass(string message) { _passed++; Log("PASS: " + message); }
    private void Log(string message) { _messages.Add(message); Console.WriteLine(message); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
