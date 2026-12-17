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

    private static string WeightsIssue(string root, RelaisModelFile model)
    {
        if (WeightsPath(root, model) is not null) return "";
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
