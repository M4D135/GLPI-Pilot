using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

public sealed record StartupBackupResult(bool VersionChanged, string PreviousVersion, string Path, int Files, string Message);

/// <summary>One saved copy, as the manifest describes it. Unreadable copies stay listed: a silence would look like a loss.</summary>
public sealed record StartupBackupCopy(string Name, DateTimeOffset CreatedAt, string BeforeVersion, string PreviousVersion, int Files, long Bytes, bool HasWorkspace, bool Readable);

/// <summary>Copies a bounded allowlist of local preferences, and the work of the team, before the next version reads them. Never copies browser sessions.</summary>
public static partial class StartupBackupService
{
    public const int MaximumFileBytes = 32 * 1024 * 1024;
    public const long MaximumBackupBudgetBytes = 256L * 1024 * 1024;
    public const int MaximumBackups = 12;
    /// <summary>These copies outlive any budget: the state before the last two changes can always be found again.</summary>
    public const int KeptAlways = 2;
    private const string MarkerName = "last-ready-version.txt";
    private static readonly string[] Names = { "settings.json", "technician-preferences.json", "workplace.json", "dispatch-scenario.json", "tour-order.json",
        "preview-view.json", "table-views.json", "city-overrides.json", "alerts.json", "scheduled-tours.json",
        "table-layouts.json", "selection-basket.json", "site-populations.json", "collection-health.json",
        "language-assistant.local.json", "ticket-action-adapters.json", "ticket-enrichment.json", "update-policy.json", "workplace-action-receipts.json",
        "update-share.json", "terrain-services.json", "tour-drafts.json" };

    /// <param name="additions">Content read from elsewhere than a preference file: the interventions live in the library database.</param>
    public static StartupBackupResult Prepare(string root, string version, IReadOnlyList<(string Name, byte[] Content)>? additions = null)
    {
        RequireVersion(version);
        root = Path.GetFullPath(root);
        var previous = PreviousVersion(root);
        if (previous == version) return new(false, previous, "", 0, "Version déjà ouverte avec succès.");
        return Create(root, version, additions);
    }
    public static string PreviousVersion(string root)
    {
        var marker = Path.Combine(root, MarkerName);
        return File.Exists(marker) && new FileInfo(marker).Length <= 120 ? File.ReadAllText(marker).Trim() : "";
    }
    /// <summary>The new copy is written and read back first. Only then do the oldest ones make room for it.</summary>
    public static StartupBackupResult Create(string root, string version, IReadOnlyList<(string Name, byte[] Content)>? additions = null)
    {
        RequireVersion(version);
        root = Path.GetFullPath(root);
        var previous = PreviousVersion(root);
        var inputs = new List<(string Name, byte[] Content, string Digest)>();
        foreach (var name in Names)
        {
            var path = Path.Combine(root, name);
            if (!File.Exists(path)) continue;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Une préférence liée à un autre emplacement ne peut pas être sauvegardée automatiquement : " + name);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaximumFileBytes) throw new InvalidDataException("La préférence " + name + " dépasse 32 Mio ; la sauvegarde automatique n’a pas remplacé le fichier source.");
            var bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
            inputs.Add((name, bytes, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        foreach (var (name, content) in additions ?? []) inputs.Add((name, content, Convert.ToHexString(SHA256.HashData(content))));
        if (inputs.Count == 0) return new(true, previous, "", 0, "Premier lancement, aucune préférence existante à sauvegarder.");
        var manifest = string.Join("\n", inputs.Select(item => item.Name + "|" + item.Content.Length + "|" + item.Digest));
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest)))[..20];
        var folder = Path.Combine(root, "Backups");
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, "before-" + version + "-" + fingerprint + ".zip");
        if (File.Exists(destination))
        {
            Verify(destination, inputs);
            return new(true, previous, destination, inputs.Count, "Sauvegarde identique déjà vérifiée avant cette version.");
        }
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (var input in inputs)
                {
                    using var output = zip.CreateEntry(input.Name, CompressionLevel.Optimal).Open(); output.Write(input.Content);
                }
                var metadata = new { version = 1, beforeApplicationVersion = version, previousApplicationVersion = previous, createdAt = DateTimeOffset.Now,
                    files = inputs.Select(item => new { name = item.Name, bytes = item.Content.Length, sha256 = item.Digest }).ToArray() };
                using var manifestStream = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
                JsonSerializer.Serialize(manifestStream, metadata);
            }
            Verify(temporary, inputs);
            var removed = MakeRoom(folder, new FileInfo(temporary).Length);
            File.Move(temporary, destination);
            return new(true, previous, destination, inputs.Count, "Travail et préférences sauvegardés, empreintes vérifiées."
                + (removed > 0 ? " Anciennes copies retirées : " + removed + "." : ""));
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static int MakeRoom(string folder, long incoming)
    {
        var copies = Directory.EnumerateFiles(folder, "before-*.zip").Select(path => new FileInfo(path)).OrderBy(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).ToList();
        var removed = 0;
        while (copies.Count > KeptAlways && (copies.Count >= MaximumBackups || copies.Sum(file => file.Length) + incoming > MaximumBackupBudgetBytes))
        {
            // A copy open elsewhere stays: one file too many is better than no new copy.
            try { copies[0].Delete(); removed++; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            copies.RemoveAt(0);
        }
        return removed;
    }

    public static void MarkReady(string root, string version)
    {
        RequireVersion(version); Directory.CreateDirectory(root);
        var path = Path.Combine(root, MarkerName); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, version, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Verify(string path, IReadOnlyList<(string Name, byte[] Content, string Digest)> inputs)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaximumBackupBudgetBytes) throw new InvalidDataException("La sauvegarde locale dépasse sa limite.");
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count != inputs.Count + 1 || archive.GetEntry("manifest.json") == null)
            throw new InvalidDataException("Le catalogue de sauvegarde est incomplet.");
        foreach (var input in inputs)
        {
            var entry = archive.GetEntry(input.Name);
            if (entry == null || entry.Length != input.Content.Length) throw new InvalidDataException("Une préférence manque dans la sauvegarde : " + input.Name);
            using var entryStream = entry.Open();
            if (Convert.ToHexString(SHA256.HashData(entryStream)) != input.Digest)
                throw new InvalidDataException("La vérification de sauvegarde a échoué : " + input.Name);
        }
    }

    private static void RequireVersion(string version)
    {
        if (version.Length is < 1 or > 80 || version.Any(character => !char.IsAsciiDigit(character) && character != '.'))
            throw new ArgumentException("La version de l’application n’est pas reconnue.", nameof(version));
    }
}
