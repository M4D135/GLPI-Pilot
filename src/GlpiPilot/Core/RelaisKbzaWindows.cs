using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>Before the KBZA process starts: its official Python is the approved one, and the private folder belongs to this Windows
/// account alone. The process then reads these rights again at every operation. Nothing is copied, installed or registered.</summary>
internal static class RelaisKbzaWindows
{
    // Written from build-tools/python_embarque.py. An absent or different pin fails closed; the bundle never approves its own manifest.
    internal const string ApprovedRuntimeManifestSha256 = "2f14321ad067d249a3629e8b366d08046ca063141b09fe3c1a316f17ac4568dd";
    private const string Python = "python";
    private sealed record Entry(string Path, string Sha256);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The Python to start. `verified` skips only the hashes this run of the application already checked.</summary>
    [SupportedOSPlatform("windows")]
    internal static async Task<string> PrepareAsync(string componentRoot, string dataRoot, bool verified, CancellationToken ct)
    {
        var drive = new DriveInfo(Path.GetPathRoot(dataRoot) ?? throw new InvalidDataException("Racine privée KBZA absente."));
        if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La mémoire KBZA demande un dossier local NTFS privé de ce compte.");
        if (!verified) await VerifyRuntimeAsync(componentRoot, ct).ConfigureAwait(false);
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Le compte Windows de la mémoire n’est pas établi.");
        PrivateDirectory(Whole(dataRoot), sid);
        CloseContents(Whole(dataRoot), sid, ct);
        return CheckedFile(componentRoot, Python + "/python.exe");
    }

    /// <summary>The form of a local path that has no length limit: KBZA writes names of 167 characters under this folder, and Windows stops
    /// at 259 without a setting of the computer.</summary>
    internal static string Whole(string path) => @"\\?\" + path;

    private static async Task VerifyRuntimeAsync(string componentRoot, CancellationToken ct)
    {
        using var settings = JsonDocument.Parse(await ReadAsync(CheckedFile(componentRoot, "runtime.json"), ct).ConfigureAwait(false));
        var launcher = settings.RootElement;
        if (launcher.GetProperty("schema").GetString() != "glpi-kbza-runtime/2" || launcher.GetProperty("pathStyle").GetString() != "windows"
            || launcher.GetProperty("python").GetString() != Python + "/python.exe" || launcher.GetProperty("inventorySha256").GetString() != ApprovedRuntimeManifestSha256)
            throw new InvalidDataException("Le moteur KBZA du pack n’est pas celui approuvé pour cette version de l’application.");
        var manifest = await ReadAsync(CheckedFile(componentRoot, "qualification-manifest.json"), ct).ConfigureAwait(false);
        if (Hex(SHA256.HashData(manifest)) != ApprovedRuntimeManifestSha256)
            throw new InvalidDataException("L’inventaire du moteur KBZA ne correspond plus au pack approuvé.");
        using var inventory = JsonDocument.Parse(manifest);
        var entries = inventory.RootElement.GetProperty("files").Deserialize<List<Entry>>(Json) ?? [];
        // Python loads any library it finds beside itself: the folder must hold these files and no other.
        if (Directory.EnumerateFileSystemEntries(Path.Combine(componentRoot, Python)).Count() != entries.Count)
            throw new InvalidDataException("Le dossier du moteur KBZA contient un fichier inattendu. Réparez le pack.");
        foreach (var entry in entries)
        {
            await using var stream = new FileStream(CheckedFile(componentRoot, Python + "/" + entry.Path), FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (Hex(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)) != entry.Sha256)
                throw new InvalidDataException("Un fichier du moteur KBZA a changé. Réparez le pack.");
        }
    }

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();
    private static async Task<byte[]> ReadAsync(string path, CancellationToken ct) =>
        new FileInfo(path).Length <= 64 * 1024 ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)
            : throw new InvalidDataException("Un fichier de réglage du moteur KBZA est trop volumineux.");

    private static string CheckedFile(string root, string name)
    {
        var path = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) throw new InvalidDataException("Un fichier du moteur KBZA manque. Réparez le pack.");
        RefuseLink(path); RefuseLink(Path.GetDirectoryName(path)!); RefuseLink(root);
        return path;
    }

    private static void RefuseLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Un lien de fichiers ne peut pas remplacer un dossier privé KBZA.");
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

    private static void RefuseAncestorLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current.Length > 0; current = Path.GetDirectoryName(current) ?? "")
            if (File.Exists(current) || Directory.Exists(current)) RefuseLink(current);
    }

    /// <summary>What a file of the memory allows: everything to this account but its execution, and nothing to anyone else. The Cygwin runtime
    /// of the versions before 6.0 reads the right to execute as an opening and refuses the whole memory: with it, a person who goes back
    /// to the former folder would lose their conversations.</summary>
    [SupportedOSPlatform("windows")]
    private const FileSystemRights Kept = FileSystemRights.FullControl & ~FileSystemRights.ExecuteFile;

    /// <summary>Gives each folder the rights of the private one, and each file its own list, which a former version cannot widen again by
    /// inheritance. No content is read, copied or rewritten. An entry that already has its rights is left alone.</summary>
    [SupportedOSPlatform("windows")]
    private static void CloseContents(string root, SecurityIdentifier sid, CancellationToken ct)
    {
        var folders = new Stack<DirectoryInfo>([new(root)]);
        while (folders.TryPop(out var folder))
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                RefuseLink(item.FullName);
                const AccessControlSections parts = AccessControlSections.Access | AccessControlSections.Owner;
                if (item is DirectoryInfo directory)
                {
                    if (!Closed(directory.GetAccessControl(parts), sid)) directory.SetAccessControl(Inherited(sid));
                    folders.Push(directory);
                }
                else if (item is FileInfo file && !Closed(file.GetAccessControl(parts), sid)) file.SetAccessControl(Own(sid));
            }
    }

    /// <summary>After the process has ended: the files it created have the rights of their folder until now.</summary>
    internal static void Settle(string dataRoot)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(dataRoot) || WindowsIdentity.GetCurrent().User is not { } sid) return;
        try { CloseContents(Whole(dataRoot), sid, CancellationToken.None); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { } // The next start does it again, and says why it cannot.
    }

    [SupportedOSPlatform("windows")]
    private static bool Closed(DirectorySecurity acl, SecurityIdentifier sid) => Allowed(acl, sid, isProtected: false) is { Length: > 0 } rules && rules.All(rule => rule.IsInherited);

    [SupportedOSPlatform("windows")]
    private static bool Closed(FileSecurity acl, SecurityIdentifier sid) => Allowed(acl, sid, isProtected: true) is [{ FileSystemRights: Kept }];

    /// <summary>The entries of this account when it owns the item and no entry names another one or denies anything. Nothing otherwise.</summary>
    [SupportedOSPlatform("windows")]
    private static FileSystemAccessRule[] Allowed(FileSystemSecurity acl, SecurityIdentifier sid, bool isProtected)
    {
        FileSystemAccessRule[] rules = [.. acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];
        return acl.AreAccessRulesProtected == isProtected && sid.Equals(acl.GetOwner(typeof(SecurityIdentifier)))
            && rules.All(rule => rule.AccessControlType == AccessControlType.Allow && sid.Equals(rule.IdentityReference)) ? rules : [];
    }

    [SupportedOSPlatform("windows")]
    private static DirectorySecurity Inherited(SecurityIdentifier sid)
    {
        var acl = new DirectorySecurity();
        acl.SetOwner(sid);
        acl.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        return acl;
    }

    [SupportedOSPlatform("windows")]
    private static FileSecurity Own(SecurityIdentifier sid)
    {
        var acl = new FileSecurity();
        acl.SetOwner(sid);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new(sid, Kept, AccessControlType.Allow));
        return acl;
    }

    /// <summary>The former runtime copied 1.3 GB beside the memory. It is only removed once the memory has been read without it.</summary>
    internal static void RemoveFormerRuntime(string dataRoot)
    {
        try { Remove(dataRoot.TrimEnd(Path.DirectorySeparatorChar) + "-runtime"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // The next start tries again.
    }

    /// <summary>The component of an earlier version stays in a pack that was updated over itself, 1.3 GB for the first. It goes the same way:
    /// after the memory has been read without it, and only when the folder says it is that component.</summary>
    internal static void RemoveFormerComponents(string componentRoot)
    {
        var current = Path.GetFullPath(componentRoot).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetFileName(current) != RelaisKbza.Folder || Path.GetDirectoryName(current) is not { } shelf) return;
        try
        {
            foreach (var folder in Directory.GetDirectories(shelf, "kbza*"))
                if (Earlier(Path.GetFileName(folder)) && IsComponent(folder)) Remove(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // The next start tries again.
    }

    private static bool Earlier(string name) => name.Equals("kbza", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("kbza-", StringComparison.OrdinalIgnoreCase) && Version.TryParse(name["kbza-".Length..], out var version)
            && version < Version.Parse(RelaisKbza.Version);

    private static bool IsComponent(string folder)
    {
        var receipt = new FileInfo(Path.Combine(folder, "component.json"));
        if (!receipt.Exists || receipt.Length > 1024 * 1024) return false;
        try
        {
            using var value = JsonDocument.Parse(File.ReadAllBytes(receipt.FullName));
            return value.RootElement.GetProperty("schema").GetString()?.StartsWith("glpi-kbza-component/", StringComparison.Ordinal) == true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }

    private static void Remove(string folder)
    {
        if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.IsReadOnly) file.IsReadOnly = false;
        // What says that this folder is a component sits at its root and goes last: a removal cut short is taken up at the next start.
        foreach (var child in Directory.GetDirectories(folder)) Directory.Delete(child, recursive: true);
        Directory.Delete(folder, recursive: true);
    }
}
