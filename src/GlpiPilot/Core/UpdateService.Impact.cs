using System.IO;
using System.Text.Json;

namespace GlpiPilot.Core;

public static partial class UpdateService
{
    internal sealed record UpdateVolume(string Drive, long Required, long? Available)
    {
        public bool Insufficient => Available is { } available && available < Required;
    }

    internal sealed record UpdateImpact(long BackupBytes, long IncomingBytes, long HelperBytes, UpdateVolume[] Volumes,
        string[] ChangedComponents, int Added, int Removed, int Changed, int Unchanged, bool ExecutableOnly,
        int ReplacedWeights, bool EmbeddingsChanged, string RollbackVersion, int Unknown, string[] UnknownSample)
    {
        public bool Insufficient => Volumes.Any(volume => volume.Insufficient);
    }

    // The verified payload already occupies its staging volume. The installation still needs an incoming copy,
    // and the update volume needs both the complete outgoing inventory and the short-lived updater executable.
    internal static UpdateImpact InspectImpact(PreparedUpdate value)
    {
        ValidatePrepared(value);
        static long Size(string root, string name)
        {
            var path = Combine(root, name);
            EnsureNoLinks(path);
            return new FileInfo(path).Length;
        }
        var backup = value.PreviousFiles.Keys.Sum(name => Size(value.InstallRoot, name));
        var incoming = Staged(value).Keys.Sum(name => Size(value.StageRoot, name)) + value.Reused.Sum(name => Size(value.InstallRoot, name));
        var helper = Size(value.InstallRoot, value.CurrentExecutable);
        var required = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var installDrive = Path.GetPathRoot(value.InstallRoot)!;
        var updateDrive = Path.GetPathRoot(value.WorkRoot)!;
        required[installDrive] = incoming;
        required[updateDrive] = checked(required.GetValueOrDefault(updateDrive) + backup + helper);
        static long? Available(string root)
        {
            try { return new DriveInfo(root).AvailableFreeSpace; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
        var volumes = required.Select(row => new UpdateVolume(row.Key, row.Value, Available(row.Key))).ToArray();
        var previous = value.PreviousFiles;
        var added = value.Files.Keys.Except(previous.Keys, StringComparer.OrdinalIgnoreCase).ToArray();
        var removed = previous.Keys.Except(value.Files.Keys, StringComparer.OrdinalIgnoreCase).ToArray();
        var changed = value.Files.Where(row => previous.TryGetValue(row.Key, out var old)
            && !string.Equals(old, row.Value, StringComparison.OrdinalIgnoreCase)).Select(row => row.Key).ToArray();
        // Files of wad that no pack declares: the new version leaves them out and the backup keeps them.
        var declared = DeclaredFiles(value.InstallRoot); string[] unknown = declared.Count == 0 ? [] : removed.Where(name => !declared.ContainsKey(name)).ToArray();
        var affected = added.Concat(removed).Concat(changed).Select(name => name.ToLowerInvariant()).ToArray();
        static bool Weight(string name) => name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
        static bool Embedding(string name) => Weight(name) &&
            (name.StartsWith("wad/knowledge/embeddings/", StringComparison.Ordinal) || name.Contains("bge-m3", StringComparison.Ordinal));
        static string Component(string name) => name switch
        {
            "glpi-pilot.exe" or "glpi-pilot-admin.exe" => "Programme",
            "wad/sha256sums.txt" or "wad/version.json" => "Inventaire et version",
            _ when Weight(name) => "Poids fournis dans le pack",
            _ when name.StartsWith("wad/web/", StringComparison.Ordinal) => "Interface",
            _ when name.StartsWith("wad/runtime/", StringComparison.Ordinal) => "WebView2",
            _ when name.StartsWith("wad/.playwright/", StringComparison.Ordinal) => "Pilote du navigateur",
            _ when name.StartsWith("wad/components/kbza", StringComparison.Ordinal) => "Moteur de mémoire KBZA",
            _ when name.StartsWith("wad/relais/", StringComparison.Ordinal) => "Moteur de l’assistant",
            _ => "Autres fichiers du pack"
        };
        var components = affected.Select(Component).Distinct().Order().ToArray();
        var executableOnly = components.Contains("Programme") && components.All(name => name is "Programme" or "Inventaire et version");
        return new(backup, incoming, helper, volumes, components, added.Length, removed.Length, changed.Length,
            value.Files.Count - added.Length - changed.Length, executableOnly, removed.Concat(changed).Count(Weight),
            affected.Any(Embedding), RollbackVersion(value), unknown.Length, [.. unknown.Take(3)]);
    }

    // Check an inverse inventory using the same acceptance rules as PrepareRollback. No files are copied or installed.
    private static string RollbackVersion(PreparedUpdate value)
    {
        try
        {
            if (!value.PreviousFiles.ContainsKey("wad/version.json")) return "";
            var manifest = Combine(value.InstallRoot, "wad/version.json");
            if (new FileInfo(manifest).Length > 32768) return "";
            var old = JsonSerializer.Deserialize<UpdatePackageMetadata>(File.ReadAllBytes(manifest), JsonOptions);
            if (old is null) return "";
            var reverse = new PreparedUpdate
            {
                InstallRoot = value.InstallRoot, WorkRoot = value.WorkRoot, ArchiveSha256 = value.PreviousFiles["GLPI-Pilot.exe"],
                Package = old, Files = value.PreviousFiles, PreviousFiles = value.Files, IsRollback = true
            };
            ValidatePrepared(reverse);
            return old.Version;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return ""; }
    }
}
