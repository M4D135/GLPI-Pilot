using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

internal sealed record RelaisKbzaRuntime(string Python, string? Cygpath, string RuntimeRoot = "", string ManifestSha256 = "");

/// <summary>Copy the verified Cygwin runtime into the current Windows account,
/// close its NTFS ACL, and configure the private data mount. It never changes a
/// machine installation, a service, the registry or the upstream source pack.</summary>
internal static class RelaisKbzaWindows
{
    // Filled only from the independently reviewed runtime lock of this build.
    // An absent pin fails closed; the bundle never approves its own manifest.
    internal const string ApprovedRuntimeManifestSha256 = "438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33";
    private sealed record Entry(string Path, string Sha256, string Role);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [SupportedOSPlatform("windows")]
    internal static async Task<RelaisKbzaRuntime> PrepareAsync(string componentRoot, string dataRoot, CancellationToken ct,
        RelaisKbzaPreparation progress)
    {
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        preparation.CancelAfter(TimeSpan.FromMinutes(3));
        var token = preparation.Token;
        componentRoot = Path.GetFullPath(componentRoot); dataRoot = Path.GetFullPath(dataRoot);
        var drive = new DriveInfo(Path.GetPathRoot(dataRoot) ?? throw new InvalidDataException("Racine privée KBZA absente."));
        if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La mémoire KBZA demande un dossier local NTFS privé de ce compte.");
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Le compte Windows de la mémoire n’est pas établi.");
        var configuration = CheckedFile(componentRoot, "runtime.json");
        if (new FileInfo(configuration).Length > 16384) throw new InvalidDataException("Configuration du runtime KBZA trop volumineuse.");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(configuration, token).ConfigureAwait(false));
        var settings = document.RootElement;
        if (settings.GetProperty("schema").GetString() != "glpi-kbza-runtime/1" || settings.GetProperty("pathStyle").GetString() != "cygwin")
            throw new InvalidDataException("Le pack ne déclare pas le runtime Windows KBZA attendu.");
        var approved = settings.GetProperty("inventorySha256").GetString() ?? "";
        if (!Hex(approved) || approved != ApprovedRuntimeManifestSha256)
            throw new InvalidDataException("L’inventaire du runtime KBZA n’est pas celui approuvé pour cette version de l’application.");
        var manifest = CheckedFile(componentRoot, "qualification-manifest.json");
        if (new FileInfo(manifest).Length > 16 * 1024 * 1024 || await HashAsync(manifest, token).ConfigureAwait(false) != approved)
            throw new InvalidDataException("L’inventaire du runtime KBZA ne correspond plus au pack approuvé.");
        using var inventory = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, token).ConfigureAwait(false));
        if (inventory.RootElement.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Inventaire du runtime KBZA inconnu.");
        var entries = inventory.RootElement.GetProperty("files").Deserialize<List<Entry>>(Json) ?? [];
        if (entries.Count is < 6 or > 50000 || entries.Any(entry => !Hex(entry.Sha256))
            || entries.Select(entry => entry.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            throw new InvalidDataException("L’inventaire du runtime KBZA est incomplet ou ambigu.");
        progress.Inventory(entries.Count);
        string Role(string role) => entries.Where(entry => entry.Role == role).Select(entry => entry.Path).SingleOrDefault()
            ?? throw new InvalidDataException("Le runtime KBZA ne désigne pas son composant " + role + ".");
        var python = Role("python"); var cygpath = Role("cygpath"); var identity = Role("id");
        _ = Role("cygwin"); _ = Role("git");
        if (settings.GetProperty("python").GetString() != "cygwin/" + python || settings.GetProperty("cygpath").GetString() != "cygwin/" + cygpath)
            throw new InvalidDataException("Le lanceur ne désigne pas les exécutables épinglés du runtime.");
        var source = Path.Combine(componentRoot, "cygwin");
        // Different data roots need separate mount tables. The usual installed
        // application creates one copy per account and runtime inventory.
        var parent = dataRoot.TrimEnd(Path.DirectorySeparatorChar) + "-runtime";
        PrivateDirectory(parent, sid);
        PrivateDirectory(dataRoot, sid);
        var target = Path.Combine(parent, approved);
        progress.Phase("lock");
        using var locked = await LockAsync(Path.Combine(parent, "prepare.lock"), token).ConfigureAwait(false);
        progress.Phase("current-check", resetFiles: true);
        if (!await CurrentAsync(target, entries, approved, sid.Value, token, progress).ConfigureAwait(false))
        {
            progress.Phase("copy", resetFiles: true);
            var stage = Path.Combine(parent, "preparation-" + Guid.NewGuid().ToString("N"));
            PrivateDirectory(stage, sid);
            try
            {
                var copies = new List<(Entry File, string Destination)>(entries.Count);
                var directories = new HashSet<string>(StringComparer.Ordinal) { stage };
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = Relative(stage, entry.Path);
                    var directory = Path.GetDirectoryName(destination)!;
                    if (directories.Add(directory)) Directory.CreateDirectory(directory);
                    copies.Add((entry, destination));
                }
                await Parallel.ForEachAsync(copies, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (copy, copyToken) =>
                {
                    copyToken.ThrowIfCancellationRequested();
                    var from = CheckedFile(source, copy.File.Path);
                    var copiedBytes = await RelaisKbzaFileCopy.CopyVerifiedAsync(from, copy.Destination, copy.File.Sha256, copyToken).ConfigureAwait(false);
                    progress.FileCompleted(copiedBytes);
                }).ConfigureAwait(false);
                // All workers have finished before either publication or stage cleanup.
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(target))
                {
                    RefuseLink(target);
                    Directory.Move(target, target + ".invalide-" + Guid.NewGuid().ToString("N"));
                }
                Directory.Move(stage, target);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
        }
        PrivateDirectory(target, sid);
        var runtimePython = CheckedFile(target, python);
        var runtimeCygpath = CheckedFile(target, cygpath);
        progress.Phase("identity");
        var account = (await RunAsync(CheckedFile(target, identity), ["-un"], target, token).ConfigureAwait(false)).Trim();
        if (account.Length is 0 or > 256 || account is "." or ".." || account.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || account.Contains('\n') || account.Contains('\r'))
            throw new InvalidDataException("Le nom du compte Cygwin ne permet pas de préparer son montage privé.");
        var fstab = Path.Combine(target, "etc", "fstab.d");
        Directory.CreateDirectory(fstab);
        RefuseLink(fstab);
        var mountFile = Path.Combine(fstab, account);
        if (File.Exists(mountFile)) RefuseLink(mountFile);
        var mount = dataRoot.Replace('\\', '/').Replace(" ", "\\040", StringComparison.Ordinal).Replace("\t", "\\011", StringComparison.Ordinal)
            + " /kbza-home ntfs binary,acl,user 0 0\n";
        await File.WriteAllTextAsync(mountFile, mount, new UTF8Encoding(false), token).ConfigureAwait(false);
        progress.Phase("cygpath");
        var converted = (await RunAsync(runtimeCygpath, ["-a", "-u", dataRoot], target, token).ConfigureAwait(false)).Trim();
        if (converted != "/kbza-home") throw new InvalidDataException("Le runtime du compte n’a pas confirmé le montage privé KBZA.");
        const string initialize = "import os,stat,sys; assert sys.platform.startswith('cygwin'); os.chmod('/',0o700); os.chmod('/kbza-home',0o700); os.makedirs('/kbza-home/tmp',mode=0o700,exist_ok=True); os.chmod('/kbza-home/tmp',0o700); "
            + "assert os.stat('/kbza-home',follow_symlinks=False).st_uid==os.getuid(); assert stat.S_IMODE(os.stat('/kbza-home',follow_symlinks=False).st_mode)==0o700; "
            + "fd=os.open('/kbza-home',os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW); os.close(fd); print('private_mount_ready')";
        progress.Phase("initialize");
        if ((await RunAsync(runtimePython, ["-I", "-B", "-c", initialize], target, token).ConfigureAwait(false)).Trim() != "private_mount_ready")
            throw new InvalidDataException("Le runtime n’a pas confirmé les protections privées de la mémoire.");
        await File.WriteAllTextAsync(Path.Combine(target, ".glpi-private-runtime.json"), JsonSerializer.Serialize(new {
            schema = 1, manifestSha256 = approved, userSid = sid.Value, mountFile = "etc/fstab.d/" + account }), new UTF8Encoding(false), token).ConfigureAwait(false);
        return new(runtimePython, runtimeCygpath, target, approved);
    }

    private static bool Hex(string value) => value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Relative(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') || Path.IsPathRooted(name)
            || name.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ')))
            throw new InvalidDataException("Chemin non relatif dans le runtime KBZA.");
        var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Chemin hors du runtime KBZA.");
        return target;
    }
    private static string CheckedFile(string root, string name)
    {
        var path = Relative(root, name);
        if (!File.Exists(path)) throw new InvalidDataException("Un fichier du runtime KBZA manque.");
        for (var current = path; current.Length >= root.Length; current = Path.GetDirectoryName(current) ?? "")
        {
            RefuseLink(current);
            if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }
    private static void RefuseLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Un lien de fichiers ne peut pas remplacer un dossier privé KBZA.");
    }
    private static void RefuseAncestorLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current.Length > 0; current = Path.GetDirectoryName(current) ?? "")
            if (File.Exists(current) || Directory.Exists(current)) RefuseLink(current);
    }
    [SupportedOSPlatform("windows")]
    private static void PrivateDirectory(string path, SecurityIdentifier sid)
    {
        RefuseAncestorLinks(path);
        Directory.CreateDirectory(path);
        RefuseAncestorLinks(path);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(sid);
        acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(acl);
    }
    private static async Task<FileStream> LockAsync(string path, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(path)) RefuseLink(path);
            try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(150, ct).ConfigureAwait(false); }
        }
    }
    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
    private static async Task<bool> CurrentAsync(string root, IReadOnlyList<Entry> entries, string manifestHash, string sid, CancellationToken ct,
        RelaisKbzaPreparation progress)
    {
        if (!Directory.Exists(root)) return false;
        RefuseAncestorLinks(root);
        var expected = entries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var receipt = Path.Combine(root, ".glpi-private-runtime.json");
        if (File.Exists(receipt))
        {
            RefuseLink(receipt);
            if (new FileInfo(receipt).Length > 4096) return false;
            try
            {
                using var stamp = JsonDocument.Parse(await File.ReadAllTextAsync(receipt, ct).ConfigureAwait(false));
                if (stamp.RootElement.GetProperty("schema").GetInt32() != 1 || stamp.RootElement.GetProperty("manifestSha256").GetString() != manifestHash
                    || stamp.RootElement.GetProperty("userSid").GetString() != sid) return false;
                var mount = stamp.RootElement.GetProperty("mountFile").GetString() ?? "";
                if (!mount.StartsWith("etc/fstab.d/", StringComparison.Ordinal) || mount["etc/fstab.d/".Length..].IndexOfAny(['/', '\\']) >= 0) return false;
                _ = Relative(root, mount);
                expected.Add(mount); expected.Add(".glpi-private-runtime.json");
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or InvalidDataException)
            { return false; }
        }
        var directories = new Stack<string>(); directories.Push(root);
        while (directories.TryPop(out var directory))
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                ct.ThrowIfCancellationRequested(); RefuseLink(entry);
                if (Directory.Exists(entry)) directories.Push(entry);
                else if (!expected.Contains(Path.GetRelativePath(root, entry).Replace('\\', '/'))) return false;
            }
        // Every start verifies the whole private runtime. Four readers, as for the copy, so that the
        // cost of opening each file is not paid one file after another (bench: 1.8 s instead of 5.2 s).
        var mismatch = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await Parallel.ForEachAsync(entries, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop.Token }, async (entry, token) =>
            {
                if (!File.Exists(Relative(root, entry.Path))
                    || await HashAsync(CheckedFile(root, entry.Path), token).ConfigureAwait(false) != entry.Sha256)
                {
                    Interlocked.Exchange(ref mismatch, 1);
                    stop.Cancel();
                    return;
                }
                progress.FileCompleted();
            }).ConfigureAwait(false);
        }
        // Only the stop requested by a mismatch is absorbed: the caller then prepares a new copy.
        catch (OperationCanceledException) when (Volatile.Read(ref mismatch) == 1 && !ct.IsCancellationRequested) { }
        return Volatile.Read(ref mismatch) == 0;
    }
    private static async Task<string> RunAsync(string executable, string[] arguments, string root, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var start = new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("KBZA", StringComparison.OrdinalIgnoreCase) || key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1"; start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["PATH"] = Path.Combine(root, "bin") + Path.PathSeparator + Environment.GetFolderPath(Environment.SpecialFolder.System);
        using var process = Process.Start(start) ?? throw new IOException("Le runtime privé KBZA n’a pas démarré.");
        using var killed = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } });
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var result = new StringBuilder(); var buffer = new char[512]; int count;
            while ((count = await process.StandardOutput.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                result.Append(buffer, 0, count);
                if (result.Length > 8192) throw new InvalidDataException("Réponse de préparation KBZA trop volumineuse.");
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("La préparation du runtime privé KBZA n’a pas été confirmée.");
            return result.ToString();
        }
        finally
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
        }
    }
}
