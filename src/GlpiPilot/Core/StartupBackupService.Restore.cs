using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

public static partial class StartupBackupService
{
    public const string WorkspaceEntry = "workspace.jsonl";
    private const string RequestName = "restore-request.txt", RefusedName = "restore-refused.txt";
    private sealed record ManifestFile(string Name, long Bytes, string Sha256);
    private sealed record Manifest(int Version, string BeforeApplicationVersion, string PreviousApplicationVersion, DateTimeOffset CreatedAt, ManifestFile[] Files);
    private static readonly JsonSerializerOptions ManifestJson = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<StartupBackupCopy> List(string root)
    {
        var folder = Path.Combine(Path.GetFullPath(root), "Backups");
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "before-*.zip").Select(path => Describe(new FileInfo(path))).OrderByDescending(copy => copy.CreatedAt).ToArray();
    }
    private static StartupBackupCopy Describe(FileInfo file)
    {
        try
        {
            using var archive = ZipFile.OpenRead(file.FullName);
            var manifest = ReadManifest(archive);
            return new(file.Name, manifest.CreatedAt, manifest.BeforeApplicationVersion, manifest.PreviousApplicationVersion, manifest.Files.Length, file.Length,
                manifest.Files.Any(entry => entry.Name == WorkspaceEntry), true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { return new(file.Name, new(file.LastWriteTimeUtc, TimeSpan.Zero), "", "", 0, file.Length, false, false); }
    }
    /// <summary>Every byte is checked against the manifest before anything is given back.</summary>
    public static IReadOnlyDictionary<string, byte[]> Read(string root, string name)
    {
        // A name comes from the page: it must be one of the listed copies, never a path.
        var path = List(root).Any(copy => copy.Name == name) ? Path.Combine(Path.GetFullPath(root), "Backups", name) : throw new InvalidDataException("Cette sauvegarde n’existe plus.");
        using var archive = ZipFile.OpenRead(path);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var expected in ReadManifest(archive).Files)
        {
            if (archive.GetEntry(expected.Name) is not { } entry || entry.Length != expected.Bytes || entry.Length > MaximumBackupBudgetBytes)
                throw new InvalidDataException("La sauvegarde est incomplète : " + expected.Name);
            using var input = entry.Open(); using var content = new MemoryStream(); input.CopyTo(content);
            var bytes = content.ToArray();
            if (Convert.ToHexString(SHA256.HashData(bytes)) != expected.Sha256) throw new InvalidDataException("La sauvegarde est abîmée : " + expected.Name);
            files[expected.Name] = bytes;
        }
        return files;
    }
    private static Manifest ReadManifest(ZipArchive archive)
    {
        if (archive.GetEntry("manifest.json") is not { Length: > 0 and <= 1024 * 1024 } entry) throw new InvalidDataException("La sauvegarde n’a pas de catalogue.");
        using var stream = entry.Open();
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, ManifestJson);
        return manifest is { Version: 1, Files.Length: <= 200 } ? manifest : throw new InvalidDataException("Le catalogue de la sauvegarde n’est pas reconnu.");
    }
    /// <summary>Settings are held in memory while the application runs: they are put back at the next opening, before anything reads them.</summary>
    public static void RequestRestore(string root, string name)
    {
        if (!Read(root, name).Keys.Any(Names.Contains)) throw new InvalidDataException("Cette sauvegarde ne contient aucun réglage.");
        File.WriteAllText(Path.Combine(root, RequestName), name, new UTF8Encoding(false));
        File.Delete(Path.Combine(root, RefusedName));
    }
    public static string RequestedRestore(string root) => Named(root, RequestName);
    /// <summary>The copy whose settings were asked for and did not come back.</summary>
    public static string RefusedRestore(string root) => Named(root, RefusedName);
    private static string Named(string root, string note)
    {
        var path = Path.Combine(root, note);
        return File.Exists(path) && new FileInfo(path).Length <= 400 ? File.ReadAllText(path).Trim() : "";
    }
    /// <summary>The present state is saved first, so that a restoration can itself be undone. A refused restoration changes nothing.</summary>
    public static string ApplyRequest(string root, string version, IReadOnlyList<(string Name, byte[] Content)>? additions = null)
    {
        var name = RequestedRestore(root);
        if (name.Length == 0) return "";
        // One attempt: a damaged copy must not come back at every opening. Until the settings are back, the page says that they are not.
        File.Move(Path.Combine(root, RequestName), Path.Combine(root, RefusedName), true);
        var files = Read(root, name).Where(file => Names.Contains(file.Key)).ToArray();
        Create(root, version, additions);
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(root, file); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temporary, content); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        File.Delete(Path.Combine(root, RefusedName));
        return "Réglages repris de la sauvegarde " + name + " : " + files.Length + " fichier(s).";
    }
}
