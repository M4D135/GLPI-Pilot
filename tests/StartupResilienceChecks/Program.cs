using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using GlpiPilot.Core;

var checks = 0;
void Check(string name, bool condition) { if (!condition) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
void Reject(string name, Action action)
{
    try { action(); } catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException) { Check(name, true); return; }
    throw new Exception(name + " should be rejected");
}
var root = Path.Combine(Path.GetTempPath(), "glpi-startup-resilience-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var fresh = StartupBackupService.Prepare(root, "2.0.0");
    Check("Clean first startup has no archive", fresh.VersionChanged && fresh.Files == 0 && fresh.Path == "");
    Check("Preparing startup never marks the version ready", !File.Exists(Path.Combine(root, "last-ready-version.txt")));
    StartupBackupService.MarkReady(root, "1.9.0");
    var settings = Encoding.UTF8.GetBytes("{\"Theme\":\"dark\",\"PortalUrl\":\"https://example.invalid/front/ticket.php\"}");
    var notes = Encoding.UTF8.GetBytes("{\"Notes\":\"Préserver mon travail personnel\"}");
    File.WriteAllBytes(Path.Combine(root, "settings.json"), settings);
    File.WriteAllBytes(Path.Combine(root, "workplace.json"), notes);
    Directory.CreateDirectory(Path.Combine(root, "Browser")); File.WriteAllText(Path.Combine(root, "Browser", "session.json"), "DO-NOT-COPY");
    File.WriteAllText(Path.Combine(root, "unknown.json"), "DO-NOT-COPY");
    var backup = StartupBackupService.Prepare(root, "2.0.0");
    Check("New version backs up recognized preferences", backup.PreviousVersion == "1.9.0" && backup.Files == 2 && File.Exists(backup.Path));
    Check("Preparing new version preserves exact source bytes", File.ReadAllBytes(Path.Combine(root, "settings.json")).SequenceEqual(settings) && File.ReadAllBytes(Path.Combine(root, "workplace.json")).SequenceEqual(notes));
    Check("Ready marker not advanced before first render", File.ReadAllText(Path.Combine(root, "last-ready-version.txt")) == "1.9.0");
    using (var archive = ZipFile.OpenRead(backup.Path))
    {
        Check("Archive allowlist excludes browser sessions and unknown files", archive.Entries.Select(entry => entry.FullName).Order().SequenceEqual(new[] { "manifest.json", "settings.json", "workplace.json" }));
        using var saved = archive.GetEntry("workplace.json")!.Open(); using var memory = new MemoryStream(); saved.CopyTo(memory);
        Check("Archive preserves personal notes exactly", memory.ToArray().SequenceEqual(notes));
        using var manifest = new StreamReader(archive.GetEntry("manifest.json")!.Open());
        Check("Manifest records per-file integrity digest", manifest.ReadToEnd().Contains(Convert.ToHexString(SHA256.HashData(notes))));
    }
    var repeat = StartupBackupService.Prepare(root, "2.0.0");
    Check("Repeated failed launch reuses verified same-state backup", repeat.Path == backup.Path && Directory.GetFiles(Path.Combine(root, "Backups"), "*.zip").Length == 1);
    File.WriteAllBytes(Path.Combine(root, "settings.json"), Encoding.UTF8.GetBytes("changed"));
    var changed = StartupBackupService.Prepare(root, "2.0.0");
    Check("A changed preference gets a separate snapshot", changed.Path != backup.Path && File.Exists(backup.Path));
    File.WriteAllText(changed.Path, "broken archive");
    Reject("Corrupted existing backup is not trusted or overwritten", () => StartupBackupService.Prepare(root, "2.0.0"));
    Check("Backup failure preserves source preference", File.ReadAllText(Path.Combine(root, "settings.json")) == "changed");
    StartupBackupService.MarkReady(root, "2.0.0");
    Check("Same successful version skips backup work", !StartupBackupService.Prepare(root, "2.0.0").VersionChanged);
    Reject("Reject path characters in version marker", () => StartupBackupService.Prepare(root, "../next"));
    Check("Invalid version did not change ready marker", File.ReadAllText(Path.Combine(root, "last-ready-version.txt")) == "2.0.0");
    using (var huge = File.Create(Path.Combine(root, "settings.json"))) huge.SetLength(StartupBackupService.MaximumFileBytes + 1L);
    Reject("Oversized local preference cannot trigger unbounded backup", () => StartupBackupService.Prepare(root, "2.1.0"));
    File.WriteAllText(Path.Combine(root, "settings.json"), "small");
    for (var index = 0; index < StartupBackupService.MaximumBackups; index++) File.WriteAllText(Path.Combine(root, "Backups", "before-synthetic-" + index + ".zip"), "synthetic");
    var rotated = StartupBackupService.Prepare(root, "2.1.0"); var kept = StartupBackupService.List(root);
    Check("The thirteenth copy replaces the oldest instead of stopping", File.Exists(rotated.Path) && !File.Exists(backup.Path) && kept.Count == StartupBackupService.MaximumBackups);
    Check("The new copy is readable, an unreadable one stays listed", kept.Any(copy => copy.Name == Path.GetFileName(rotated.Path) && copy.Readable) && kept.Any(copy => !copy.Readable));
    var extendedRoot = Path.Combine(root, "extended"); Directory.CreateDirectory(extendedRoot);
    foreach (var name in new[] { "scheduled-tours.json", "table-layouts.json", "selection-basket.json", "site-populations.json", "language-assistant.local.json", "ticket-action-adapters.json", "update-policy.json" })
        File.WriteAllText(Path.Combine(extendedRoot, name), "{\"synthetic\":true}");
    var extended = StartupBackupService.Prepare(extendedRoot, "2.1.0");
    using (var archive = ZipFile.OpenRead(extended.Path))
        Check("New workspace preferences remain recoverable before migration", extended.Files == 7 && archive.Entries.Count == 8 && archive.GetEntry("update-policy.json") != null && archive.GetEntry("language-assistant.local.json") != null);
    var restoreRoot = Path.Combine(root, "restore"); Directory.CreateDirectory(restoreRoot); string At(string name) => Path.Combine(restoreRoot, name);
    File.WriteAllText(At("settings.json"), "first"); File.WriteAllText(At("workplace.json"), "notes"); var work = Encoding.UTF8.GetBytes("{\"id\":1}\n");
    var first = StartupBackupService.Prepare(restoreRoot, "3.0.0", [(StartupBackupService.WorkspaceEntry, work)]); var firstName = Path.GetFileName(first.Path);
    Check("The interventions are part of the copy and read back exactly", StartupBackupService.List(restoreRoot).Single().HasWorkspace && StartupBackupService.Read(restoreRoot, firstName)[StartupBackupService.WorkspaceEntry].SequenceEqual(work));
    File.WriteAllText(At("settings.json"), "second"); File.Delete(At("workplace.json")); StartupBackupService.RequestRestore(restoreRoot, firstName);
    Check("Nothing changes before the next opening", File.ReadAllText(At("settings.json")) == "second" && StartupBackupService.RequestedRestore(restoreRoot) == firstName);
    Check("The next opening gives the settings and notes back", StartupBackupService.ApplyRequest(restoreRoot, "3.1.0").Length > 0 && File.ReadAllText(At("settings.json")) == "first" && File.ReadAllText(At("workplace.json")) == "notes" && !File.Exists(At(StartupBackupService.WorkspaceEntry)));
    Check("The state before the restoration was saved too", StartupBackupService.List(restoreRoot).Any(copy => Encoding.UTF8.GetString(StartupBackupService.Read(restoreRoot, copy.Name)["settings.json"]) == "second"));
    Check("A restoration is done once", StartupBackupService.ApplyRequest(restoreRoot, "3.1.0") == "" && StartupBackupService.RefusedRestore(restoreRoot) == "");
    Reject("A path is not a copy", () => StartupBackupService.Read(restoreRoot, "../settings.json"));
    using (var damaged = ZipFile.Open(first.Path, ZipArchiveMode.Update))
    { damaged.GetEntry("settings.json")!.Delete(); using var output = damaged.CreateEntry("settings.json").Open(); output.Write("wrong"u8); }
    File.WriteAllText(At("restore-request.txt"), firstName); File.WriteAllText(At("settings.json"), "present");
    Reject("A damaged copy is refused before anything is replaced", () => StartupBackupService.ApplyRequest(restoreRoot, "3.1.0"));
    Check("The refused restoration changed nothing and does not come back", File.ReadAllText(At("settings.json")) == "present" && StartupBackupService.RequestedRestore(restoreRoot) == "");
    Check("The refused restoration is told until another one is asked for", StartupBackupService.RefusedRestore(restoreRoot) == firstName);
    StartupBackupService.RequestRestore(restoreRoot, StartupBackupService.List(restoreRoot).First(copy => copy.Readable && copy.Name != firstName).Name);
    Check("Another request takes its place", StartupBackupService.RefusedRestore(restoreRoot) == "");
    using (var alerts = File.Create(Path.Combine(extendedRoot, "alerts.json"))) alerts.SetLength(17 * 1024 * 1024);
    var larger = StartupBackupService.Prepare(extendedRoot, "2.1.0");
    using (var archive = ZipFile.OpenRead(larger.Path))
        Check("Valid alert history above sixteen MiB is preserved before migration", archive.GetEntry("alerts.json")?.Length == 17 * 1024 * 1024 && File.Exists(extended.Path));
    Check("Permission failure advice identifies local write locations", StartupDiagnostics.RecoveryAdvice(new UnauthorizedAccessException()).Contains("%LOCALAPPDATA%"));
    Check("Missing dependency advice requests complete autonomous pack", StartupDiagnostics.RecoveryAdvice(new FileNotFoundException()).Contains("runtime"));
    Check("Advice follows nested loader failure", StartupDiagnostics.RecoveryAdvice(new Exception("outer", new BadImageFormatException())).Contains("x64"));
    Check("Memory failure advice is distinct", StartupDiagnostics.RecoveryAdvice(new OutOfMemoryException()).Contains("mémoire"));
    Check("IO failure advice does not recommend deleting settings", StartupDiagnostics.RecoveryAdvice(new IOException()).Contains("Conserver les préférences"));
    Console.WriteLine($"{checks} startup resilience checks passed.");
}
finally { Directory.Delete(root, true); }
