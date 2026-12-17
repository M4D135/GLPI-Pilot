using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;

namespace GlpiPilot.Core;

internal static partial class RelaisModelCatalog
{
    // The catalogue is read often by the screens and the engine. A bounded structural check keeps a zero-filled,
    // truncated or unreadable file from being called installed without hashing gigabytes on each status request.
    // Installation, import and the explicit verification still compare the complete SHA-256 before accepting a file.
    private sealed record RejectedWeights(long Bytes, DateTime Written);
    private static readonly ConcurrentDictionary<string, RejectedWeights> Rejected = new(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> BundledWeightsDirectories(string root, RelaisModelFile model)
    {
        // Knowledge embeddings belong to the complete application bundle, outside the strict inference runtime inventory.
        // No language model is ever discovered here.
        if (model.Id == MeaningId) yield return Path.GetFullPath(Path.Combine(root, "..", "knowledge", "embeddings"));
        if (model.Id == RankingId) yield return BundledRanker(root);
        if (Portable(root) && model.Id is not (MeaningId or RankingId)) yield return PortableDirectory;
        yield return Path.Combine(root, "models");
    }

    private static IEnumerable<string> WeightsCandidates(string root, RelaisModelFile model) =>
        new[] { Path.Combine(ManagedDirectory, model.FileName) }
            .Concat(BundledWeightsDirectories(root, model).Select(directory => Path.Combine(directory, model.FileName)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool LooksLikeWeights(string path, RelaisModelFile model)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != model.Bytes || info.Length < 24) return false;
            if (Rejected.TryGetValue(info.FullName, out var rejected)
                && rejected.Bytes == info.Length && rejected.Written == info.LastWriteTimeUtc) return false;
            UpdateService.EnsureNoLinks(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 24);
            if (file.Length != model.Bytes) return false;
            Span<byte> header = stackalloc byte[24];
            file.ReadExactly(header);
            if (!header[..4].SequenceEqual("GGUF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) is not (2 or 3)) return false;
            var tensors = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
            var metadata = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
            // Even the shortest tensor entry needs 24 bytes, a metadata entry 13. Leave room for both and their data.
            var available = (ulong)(file.Length - 24);
            return (tensors > 0 || model.MetadataOnly && model.AdditionalFiles.Count > 0) && metadata > 0 && tensors <= available / 24 && metadata <= (available - tensors * 24) / 13;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    // The browser saves the last URL component, notably ...-ngram-Q8_0.gguf. Only consider
    // those exact catalogue names, never a search by file size or a walk of the user's folders.
    private static string? BrowserAlias(string directory, RelaisModelFile part)
    {
        if (part.Id != Qwen4Id) return null;
        var name = Path.GetFileName(part.RemoteFile);
        if (name == part.FileName || (name.Equals(part.FileName, StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(directory, part.FileName)))) return null;
        var path = UpdateService.Combine(directory, name);
        return File.Exists(path) ? path : null;
    }

    private static string? LocalSource(string directory, RelaisModelFile part)
    {
        var target = Path.Combine(directory, part.FileName);
        if (File.Exists(target)) return target;
        return Directory.Exists(target) ? null : BrowserAlias(directory, part);
    }

    // The embedded wad is immutable. Both files must be present in one writable model store.
    private static string? AdoptionDirectory(string root, RelaisModelFile model)
    {
        if (model.Id != Qwen4Id || model.AdditionalFiles.Count != 1) return null;
        var files = model.Files;
        bool Candidate(string directory) => files.Any(part => !File.Exists(Path.Combine(directory, part.FileName)))
            && files.All(part => LocalSource(directory, part) is { } path && LooksLikeWeights(path, part));
        if (Candidate(ManagedDirectory)) return ManagedDirectory;
        return Portable(root) && Candidate(PortableDirectory) ? PortableDirectory : null;
    }

    private static string WeightsIssue(string root, RelaisModelFile model, bool canAdopt = false)
    {
        if (WeightsPath(root, model) is not null) return "";
        if (canAdopt)
            return "Les deux fichiers Qwen4 sont présents sous les noms du navigateur. Vérifiez leurs empreintes SHA-256 et renommez les fichiers sur place sans téléchargement.";
        if (model.Id == Qwen4Id && model.AdditionalFiles.Count == 1)
        {
            var table = model.AdditionalFiles[0];
            bool weightsFound = false, tableFound = false;
            foreach (var candidate in WeightsCandidates(root, model))
            {
                var folder = Path.GetDirectoryName(candidate)!;
                var first = LocalSource(folder, model);
                var second = LocalSource(folder, table);
                weightsFound |= first is not null;
                tableFound |= second is not null;
                if (first is null || second is null) continue;
                if (!LooksLikeWeights(first, model)) return "Les poids Qwen4 (1/2) sont incomplets, illisibles ou invalides.";
                if (!LooksLikeWeights(second, table)) return "La table n-gram Qwen4 (2/2) est incomplète, illisible ou invalide.";
                return "Les fichiers Qwen4 du pack portent des noms différents de ceux attendus. Importez ensemble les deux GGUF.";
            }
            if (weightsFound && tableFound) return "Les deux fichiers Qwen4 sont dans des dossiers différents. Réunissez-les dans le même dossier.";
            if (weightsFound) return "Les poids Qwen4 (1/2) sont présents. Il manque la table n-gram (2/2) dans le même dossier.";
            if (tableFound) return "La table n-gram Qwen4 (2/2) est présente. Il manque les poids (1/2) dans le même dossier.";
        }
        return WeightsCandidates(root, model).Any(path => model.Files.Any(part => File.Exists(Path.Combine(Path.GetDirectoryName(path)!, part.FileName))))
            ? "Un fichier de ce modèle est présent mais incomplet, illisible ou invalide. Réparez-le pour l’utiliser."
            : "";
    }

    private static void RememberWeightsCheck(string path, bool matches)
    {
        var info = new FileInfo(path);
        if (matches) Rejected.TryRemove(info.FullName, out _);
        else if (info.Exists) Rejected[info.FullName] = new(info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>Remove only the optional ranker, after the host releases the resident engine.</summary>
    internal static void RemoveRanking(string packRoot)
    {
        var targets = RankingTargets(packRoot).ToArray();
        // Validate every exact catalogue path before deleting any file; never follow a link or remove a language model.
        foreach (var target in targets) UpdateService.EnsureNoLinks(target);
        var leases = new List<FileStream>();
        try
        {
            // A read-only application pack may hold only chat weights. It needs no write lease for a user-installed ranker.
            foreach (var directory in targets.Where(File.Exists).Select(path => Path.GetDirectoryName(path)!).Distinct(StringComparer.OrdinalIgnoreCase))
                leases.Add(LockDirectory(directory, Path.Combine(directory, Ranking.FileName)));
            foreach (var target in targets)
            {
                UpdateService.EnsureNoLinks(target);
                if (File.Exists(target)) File.Delete(target);
                Rejected.TryRemove(Path.GetFullPath(target), out _);
            }
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    private static IEnumerable<string> RankingTargets(string packRoot) =>
        WeightsCandidates(packRoot, Ranking)
            .Where(path => !string.Equals(Path.GetDirectoryName(path), BundledRanker(packRoot), StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => new[] { path, path + ".partial" });

    // Called only after the replacement passed its full SHA-256 check, with the directory lease still held.
    // File.Replace commits atomically and preserves the old bytes: a failed download/import never moves the old file.
    private static void PublishWeights(string prepared, string target)
    {
        UpdateService.EnsureNoLinks(prepared);
        UpdateService.EnsureNoLinks(target);
        if (File.Exists(target))
        {
            var preserved = target + ".invalid." + Guid.NewGuid().ToString("N");
            UpdateService.EnsureNoLinks(preserved);
            File.Replace(prepared, target, preserved);
        }
        else File.Move(prepared, target);
        Rejected.TryRemove(Path.GetFullPath(prepared), out _);
        Rejected.TryRemove(Path.GetFullPath(target), out _);
    }
}
