using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GlpiPilot.Core;

internal sealed record RelaisRemovalPlan(string ModelId, string Name, long Bytes, int FileCount, bool Selected,
    string Token, string[] Locations);

internal static partial class RelaisModelCatalog
{
    private sealed record RemovalFile(string Path, long Bytes, string Stamp, string? Replacement = null);
    private sealed record RemovalBatch(RelaisRemovalPlan Plan, RemovalFile[] Weights, RemovalFile[] Metadata);

    // Reparse points include junctions but not NTFS hard links. Check the link count and bind the
    // confirmation to the actual volume and file ID, without rehashing tens of GB on a settings screen.
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct RemovalFileInformation
    {
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(40)] public uint Links;
        [FieldOffset(44)] public uint IndexHigh;
        [FieldOffset(48)] public uint IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true)]
    private static extern bool RemovalFileInfo(SafeFileHandle file, out RemovalFileInformation info);

    private static RemovalFile InspectRemovalFile(string path)
    {
        UpdateService.EnsureNoLinks(path);
        var file = new FileInfo(path);
        if (!file.Exists || file.IsReadOnly || UpdateService.Within(file.FullName, Path.Combine(AppContext.BaseDirectory, "wad")))
            throw new InvalidOperationException("Un fichier du modèle est absent ou protégé.");
        var stamp = $"{file.CreationTimeUtc.Ticks:x}:{file.LastWriteTimeUtc.Ticks:x}";
        if (OperatingSystem.IsWindows())
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!RemovalFileInfo(handle, out var info) || info.Links != 1)
                throw new InvalidOperationException("Suppression refusée pour un fichier partagé ou non identifiable.");
            stamp += $":{info.Volume:x}:{info.IndexHigh:x}:{info.IndexLow:x}";
        }
        return new(file.FullName, file.Length, stamp);
    }

    // Only application-owned catalogue names. The embedded wad/relais/models folder is never a target.
    private static RemovalFile[] ChatRemovalFiles(string packRoot, RelaisModelFile model)
    {
        var result = new List<RemovalFile>();
        var directories = Portable(packRoot) ? new[] { ManagedDirectory, PortableDirectory } : new[] { ManagedDirectory };
        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var part in model.Files)
        {
            if (Models.Append(Meaning).Append(Ranking).Any(other => other.Id != model.Id &&
                other.Files.Any(p => string.Equals(part.FileName, p.FileName, StringComparison.OrdinalIgnoreCase))))
                continue;
            var target = UpdateService.Combine(directory, part.FileName);
            foreach (var path in new[] { target, target + ".partial" })
            {
                if (!File.Exists(path)) continue;
                var file = InspectRemovalFile(path);
                if (path == target || file.Bytes <= part.Bytes) result.Add(file);
            }
        }
        return result.ToArray();
    }

    private static bool CanRemoveChat(string packRoot, RelaisModelFile model)
    {
        try { return ChatRemovalFiles(packRoot, model).Length != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        { return false; }
    }

    internal static IEnumerable<string> RemovableLegacyIds(string packRoot) =>
        Models.Where(m => !IsCurrent(m.Id) && CanRemoveChat(packRoot, m)).Select(m => m.Id);

    private static RemovalBatch PrepareChatRemoval(string packRoot, string modelId)
    {
        var model = Language(modelId);
        var files = ChatRemovalFiles(packRoot, model);
        if (files.Length == 0) throw new InvalidOperationException("Ce modèle ne contient aucun fichier amovible.");
        var metadata = new List<RemovalFile>();
        var portable = Portable(packRoot);
        bool InPortable(RemovalFile file) => portable && UpdateService.Within(file.Path, PortableDirectory);
        // The manifest indexes completed files only. Remove stale entries for missing companions as well.
        var manifest = Path.Combine(PortableDirectory, "SHA256SUMS.txt");
        if (files.Any(InPortable) && File.Exists(manifest))
        {
            var names = model.Files.Select(p => p.FileName).Where(name =>
                files.Any(f => InPortable(f) && string.Equals(Path.GetFileName(f.Path), name, StringComparison.OrdinalIgnoreCase)) ||
                !File.Exists(Path.Combine(PortableDirectory, name))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var file = InspectRemovalFile(manifest);
            if (file.Bytes > 1024 * 1024) throw new InvalidDataException("Inventaire des modèles trop volumineux.");
            var text = File.ReadAllText(file.Path);
            var hashes = UpdateService.ParseHashes(text);
            if (hashes.Keys.Any(names.Contains))
            {
                var kept = new StringBuilder();
                foreach (var (name, hash) in hashes)
                    if (!names.Contains(name)) kept.Append(hash).Append("  ").Append(name).Append('\n');
                metadata.Add(file with { Replacement = kept.ToString(), Stamp = file.Stamp + DigestRemoval(text) });
            }
        }

        // If a valid embedded copy survives, its selection remains usable. Otherwise clear only the
        // choices explicitly naming this model. SelectedId then resolves the next installed candidate.
        var bundled = Path.Combine(packRoot, "models");
        if (!model.Files.All(part => LooksLikeWeights(Path.Combine(bundled, part.FileName), part)))
        {
            var choices = portable ? new[] { ChoicePath, Path.Combine(PortableDirectory, "selected-model.txt") } : new[] { ChoicePath };
            foreach (var path in choices.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(path)) continue;
                UpdateService.EnsureNoLinks(path);
                if (new FileInfo(path).Length <= 128 && File.ReadAllText(path).Trim() == model.Id)
                    metadata.Add(InspectRemovalFile(path));
            }
        }
        var selected = WeightsPath(packRoot, model) is not null && SelectedId(packRoot) == model.Id;
        var signature = new StringBuilder(model.Id).Append('|').Append(selected);
        foreach (var file in files.Concat(metadata))
            signature.Append('\n').Append(file.Path).Append('|').Append(file.Bytes).Append('|').Append(file.Stamp);
        var locations = files.Select(f => InPortable(f) ? "Pack portable" : "Profil Windows").Distinct().ToArray();
        var plan = new RelaisRemovalPlan(model.Id, model.Name, files.Sum(f => f.Bytes), files.Length, selected,
            DigestRemoval(signature.ToString()), locations);
        return new(plan, files, metadata.ToArray());
    }

    private static string DigestRemoval(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static RelaisRemovalPlan PlanChatRemoval(string packRoot, string modelId)
    {
        try { return PrepareChatRemoval(packRoot, modelId).Plan; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("Impossible de vérifier les fichiers de ce modèle. Fermez les opérations en cours."); }
    }

    internal static void RemoveChat(string packRoot, string modelId, string token)
    {
        var leases = new List<FileStream>();
        try
        {
            var files = ChatRemovalFiles(packRoot, Language(modelId));
            foreach (var group in files.GroupBy(f => Path.GetDirectoryName(f.Path)!, StringComparer.OrdinalIgnoreCase))
                leases.Add(LockDirectory(group.Key, group.First().Path));
            var batch = PrepareChatRemoval(packRoot, modelId);
            if (batch.Plan.Token != token || !files.SequenceEqual(batch.Weights))
                throw new InvalidOperationException("Le modèle ou la sélection a changé. Vérifiez à nouveau la suppression.");
            ApplyChatRemoval(batch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("La suppression du modèle a échoué. Vérifiez les droits et les fichiers en cours d’utilisation."); }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    private static void ApplyChatRemoval(RemovalBatch batch)
    {
        // Rename in place on each volume. No file is destroyed until every move and manifest update succeeds.
        var moved = new List<(string Original, string Backup)>();
        var created = new List<string>();
        try
        {
            foreach (var file in batch.Weights.Concat(batch.Metadata))
            {
                var backup = file.Path + "." + Guid.NewGuid().ToString("N") + ".remove";
                UpdateService.EnsureNoLinks(file.Path);
                File.Move(file.Path, backup);
                moved.Add((file.Path, backup));
                var staged = InspectRemovalFile(backup);
                var stamp = staged.Stamp + (file.Replacement is null ? "" : DigestRemoval(File.ReadAllText(backup)));
                if (staged.Bytes != file.Bytes || stamp != file.Stamp)
                    throw new InvalidOperationException("Un fichier a changé pendant le retrait. Vérifiez à nouveau le modèle.");
                if (file.Replacement is null) continue;
                using var output = new FileStream(file.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(file.Path);
                output.Write(Encoding.UTF8.GetBytes(file.Replacement));
                output.Flush(flushToDisk: true);
            }
        }
        catch
        {
            var restored = true;
            foreach (var path in created)
                try { UpdateService.EnsureNoLinks(path); File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { restored = false; }
            foreach (var (original, backup) in moved.AsEnumerable().Reverse())
                try { UpdateService.EnsureNoLinks(backup); File.Move(backup, original); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { restored = false; }
            if (!restored) throw new InvalidOperationException("Restauration incomplète. Les sauvegardes .remove sont conservées.");
            throw;
        }

        foreach (var file in batch.Weights) Rejected.TryRemove(file.Path, out _);
        var clean = true;
        foreach (var (_, backup) in moved)
            try { UpdateService.EnsureNoLinks(backup); File.Delete(backup); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { clean = false; }
        if (!clean) throw new InvalidOperationException("Modèle retiré. Certains fichiers .remove restent à nettoyer.");
    }
}
