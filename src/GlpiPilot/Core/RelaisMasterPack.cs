using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GlpiPilot.Core;

internal static partial class RelaisModelCatalog
{
    // Mutable weights live beside the sealed application tree. They survive a wad replacement.
    private static string PortableDirectory => Path.Combine(AppContext.BaseDirectory, "models");
    private static string BundledRanker(string root) => Path.GetFullPath(Path.Combine(root, "..", "offline", "reranker"));
    private static bool Portable(string root) => AppPaths.SimulationRoot is null && AppPaths.TestDataRoot is null
        && string.Equals(root, PackDirectory, StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "wad", "portable-models.enabled"));

    private static string StorageDirectory(string root, RelaisModelFile model, bool writing = false)
    {
        if (!Portable(root) || model.Id is MeaningId or RankingId) return ManagedDirectory;
        bool HasPart(string directory) => model.Files.Any(part =>
            LocalSource(directory, part) is not null || File.Exists(Path.Combine(directory, part.FileName + ".partial")));
        // Resume an earlier installation where it started, including one made before portable mode.
        if (AdoptionDirectory(root, model) == ManagedDirectory || (HasPart(ManagedDirectory) && !HasPart(PortableDirectory))) return ManagedDirectory;
        if (writing)
        {
            UpdateService.EnsureNoLinks(PortableDirectory);
            try
            {
                Directory.CreateDirectory(PortableDirectory);
                using var probe = new FileStream(Path.Combine(PortableDirectory, Guid.NewGuid().ToString("N") + ".tmp"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (UnauthorizedAccessException) { return ManagedDirectory; }
        }
        return PortableDirectory;
    }

    internal static Task AdoptLocalAsync(string packRoot, string modelId, CancellationToken ct, IProgress<long>? progress = null) =>
        AdoptLocalAsync(packRoot, Language(modelId), ct, progress);

    internal static async Task AdoptLocalAsync(string packRoot, RelaisModelFile model, CancellationToken ct, IProgress<long>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        var directory = AdoptionDirectory(packRoot, model)
            ?? throw new InvalidDataException("Aucune paire Qwen4 à renommer. Vérifiez les deux GGUF dans le même dossier de modèles.");
        using var lease = LockDirectory(directory, Path.Combine(directory, model.FileName));
        var files = new List<(RemovalFile Source, string Target)>();
        long done = 0;
        foreach (var part in model.Files)
        {
            var source = LocalSource(directory, part) ?? throw new InvalidDataException("Un fichier Qwen4 a disparu.");
            var info = InspectRemovalFile(source);
            if (!await MatchesAsync(source, part, ct, progress, done).ConfigureAwait(false))
                throw new InvalidDataException("Empreinte SHA-256 incorrecte pour " + Path.GetFileName(source) + ". Aucun fichier renommé.");
            files.Add((info, UpdateService.Combine(directory, part.FileName)));
            done += part.Bytes;
        }
        ct.ThrowIfCancellationRequested();
        PublishLocalNames(files);
    }

    // Both digests are known before the first move. Recheck file identities after these long reads.
    // The first shard may also need a change of case on case-sensitive volumes.
    private static void PublishLocalNames(List<(RemovalFile Source, string Target)> files)
    {
        foreach (var (source, target) in files)
        {
            UpdateService.EnsureNoLinks(target);
            if (InspectRemovalFile(source.Path) != source || (source.Path != target && (File.Exists(target) || Directory.Exists(target))))
                throw new InvalidOperationException("Un fichier Qwen4 a changé ou son nom cible existe déjà. Aucun fichier renommé.");
        }
        var moved = new List<(string Source, string Target)>();
        try
        {
            foreach (var (source, target) in files.AsEnumerable().Reverse())
            {
                if (source.Path == target) continue;
                File.Move(source.Path, target);
                moved.Add((source.Path, target));
                Rejected.TryRemove(target, out _);
            }
        }
        catch
        {
            foreach (var (source, target) in moved.AsEnumerable().Reverse()) File.Move(target, source);
            throw;
        }
    }

    // Names from browsers can change. Identify a set by size, then require the catalogue digest for each part.
    internal static async Task<string> ImportGgufAsync(string[] paths, CancellationToken ct, IProgress<long> progress)
    {
        if (paths.Length is < 1 or > 2 || paths.Any(path => !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Choisissez un ZIP ou tous les fichiers GGUF d’un seul modèle.");
        var inputs = paths.Select(path => new FileInfo(path)).ToArray();
        var model = Models.FirstOrDefault(m => m.Files.Count == inputs.Length &&
            m.Files.All(part => inputs.Count(input => input.Length == part.Bytes) == 1))
            ?? throw new InvalidDataException("Taille ou nombre de fichiers inattendu. Pour Qwen4 GSQ, sélectionnez ensemble les poids et la table n-gram.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (inputs.Length == 2 && !string.Equals(inputs[0].DirectoryName, inputs[1].DirectoryName, comparison))
            throw new InvalidDataException("Sélectionnez les deux GGUF de Qwen4 dans le même dossier.");
        if (AdoptionDirectory(PackDirectory, model) is { } local && model.Files.All(part =>
            string.Equals(inputs.Single(input => input.Length == part.Bytes).FullName, LocalSource(local, part), comparison)))
        {
            await AdoptLocalAsync(PackDirectory, model, ct, progress).ConfigureAwait(false);
            return model.Id;
        }
        var directory = StorageDirectory(PackDirectory, model, writing: true);
        var target = Path.Combine(directory, model.FileName);
        using var lease = LockDirectory(directory, target);
        var prepared = new List<(string Temporary, string Target)>();
        long done = 0;
        try
        {
            foreach (var part in model.Files)
            {
                var input = inputs.Single(f => f.Length == part.Bytes);
                var destination = Path.Combine(directory, part.FileName);
                UpdateService.EnsureNoLinks(destination);
                UpdateService.EnsureNoLinks(input.FullName);
                if (File.Exists(destination) && await MatchesAsync(destination, part, ct).ConfigureAwait(false))
                {
                    done += part.Bytes;
                    progress.Report(done);
                    continue;
                }
                RequireSpace(directory, part.Bytes, part.Bytes);
                var temp = destination + "." + Guid.NewGuid().ToString("N") + ".import";
                prepared.Add((temp, destination));
                await CopyVerifiedAsync(input.FullName, temp, part.Sha256, part.Bytes, done, progress, ct).ConfigureAwait(false);
                done += part.Bytes;
            }
            ct.ThrowIfCancellationRequested();
            foreach (var (temp, path) in prepared.AsEnumerable().Reverse()) PublishWeights(temp, path);
            return model.Id;
        }
        finally { foreach (var (temp, _) in prepared) File.Delete(temp); }
    }

    private static void RequireSpace(string directory, long bytes, long largest)
    {
        var drive = new DriveInfo(Path.GetPathRoot(directory)!);
        if (largest > uint.MaxValue && drive.DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Un modèle dépasse 4 Gio. Choisissez un disque NTFS ou exFAT.");
        if (drive.AvailableFreeSpace < bytes) throw new IOException($"Espace insuffisant. Il faut au moins {Math.Ceiling(bytes / 1e9)} Go libres.");
    }

    private static async Task CopyVerifiedAsync(string source, string destination, string expected, long size, long done,
        IProgress<long> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        UpdateService.EnsureNoLinks(source);
        UpdateService.EnsureNoLinks(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (input.Length != size) throw new InvalidDataException("Taille incorrecte pour " + Path.GetFileName(source));
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        var hash = await HashAndCopyAsync(input, output, done, progress, ct).ConfigureAwait(false);
        if (output.Length != size || !Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Empreinte SHA-256 incorrecte pour " + Path.GetFileName(source) + ". Copie annulée.");
    }

    private static async Task<byte[]> HashAndCopyAsync(FileStream input, Stream output, long done, IProgress<long> progress, CancellationToken ct)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent((int)Math.Clamp(input.Length, 4096, 1024 * 1024));
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
            {
                digest.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress.Report(done + input.Position);
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            return digest.GetHashAndReset();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool ApplicationFile(string name)
    {
        if (name is "GLPI-Pilot.exe" or "wad/version.json" or "wad/portable-models.enabled") return true;
        var parts = name.Split('/');
        return parts.Length >= 3 && parts[0] == "wad"
            && parts[1] is ".playwright" or ".local-browsers" or "components" or "docs" or "knowledge"
                or "licenses" or "offline" or "relais" or "runtime" or "support" or "web"
            && !name.StartsWith("wad/relais/models/", StringComparison.OrdinalIgnoreCase);
    }

    // Inspect only this export's fresh staging directory, before publishing any
    // application files. A preset cannot add a model, shadow the app or alter its
    // integrity manifests. Nothing in a Windows profile is enumerated here.
    private static long MasterConfigurationBytes(string staging, CancellationToken ct)
    {
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(staging);
        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            UpdateService.EnsureNoLinks(folder);
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                var relative = UpdateService.ValidRelativePath(Path.GetRelativePath(staging, item.FullName).Replace(Path.DirectorySeparatorChar, '/'));
                var allowed = item is DirectoryInfo ? relative is "wad" or "distribution"
                    : relative is UpdateService.DeploymentDefaultRelativePath or "distribution/history.sqlite" or "distribution/history.sha256"
                    || relative.StartsWith("distribution/", StringComparison.Ordinal)
                        && (relative.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
                if (!allowed || (item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("La configuration du MasterPack contient un lien ou un fichier inattendu.");
                if (item is DirectoryInfo) pending.Push(item.FullName);
                else if (item is FileInfo file) bytes = checked(bytes + file.Length);
            }
        }
        return bytes;
    }

    // Never enumerate a profile, the install directory or the contents of a model folder for distribution.
    // null retains the existing "all installed" behaviour. An explicit selection
    // is strict: never silently add the bundled model or drop a missing shard.
    internal static async Task<(string Name, int ModelCount, long Bytes)> ExportMasterAsync(string parent, CancellationToken ct, IProgress<long> progress,
        IReadOnlyList<string>? modelIds = null, string? defaultModel = null, Func<string, CancellationToken, Task>? configure = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!Portable(PackDirectory)) throw new InvalidOperationException("Pour exporter, ouvrez le pack complet avec ses composants hors ligne.");
        if (modelIds is not null && (modelIds.Count == 0 || modelIds.Count > Models.Length
            || modelIds.Distinct(StringComparer.Ordinal).Count() != modelIds.Count))
            throw new InvalidDataException("Choisissez au moins un modèle de conversation, sans doublon.");
        var candidates = modelIds is null ? Models : modelIds.Select(Language).ToArray();
        if (defaultModel is not null && !candidates.Any(m => m.Id == defaultModel))
            throw new InvalidDataException("Le modèle par défaut doit faire partie des modèles sélectionnés.");
        var root = AppContext.BaseDirectory;
        UpdateService.EnsureNoLinks(parent);
        var manifest = UpdateService.Combine(root, "wad/SHA256SUMS.txt");
        UpdateService.EnsureNoLinks(manifest);
        if (new FileInfo(manifest).Length > 3 * 1024 * 1024) throw new InvalidDataException("Inventaire du pack trop volumineux.");
        var document = await File.ReadAllTextAsync(manifest, ct).ConfigureAwait(false);
        var hashes = UpdateService.ParseHashes(document);
        if (!hashes.ContainsKey("GLPI-Pilot.exe") || !hashes.ContainsKey("wad/version.json") ||
            !hashes.ContainsKey("wad/portable-models.enabled") || !hashes.Keys.All(ApplicationFile))
            throw new InvalidDataException("L’inventaire du pack est incomplet ou inclut des fichiers hors application.");
        // Only the two auxiliary GGUFs belong to the immutable application.
        // Language models come solely from the selection below, including in
        // a pack distributed with a starter model in the mutable models/ tree.
        foreach (var (path, hash) in hashes.Where(item => item.Key.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
        {
            if (!(path == "wad/knowledge/embeddings/" + Meaning.FileName && hash == Meaning.Sha256
                || path == "wad/offline/reranker/" + Ranking.FileName && hash == Ranking.Sha256))
                throw new InvalidDataException("L’inventaire contient un modèle imprévu ou une empreinte BGE incorrecte.");
        }
        var files = new List<(string Source, string Relative, string Hash, long Size)>();
        foreach (var (path, hash) in hashes)
        {
            ct.ThrowIfCancellationRequested();
            var source = UpdateService.Combine(root, path);
            UpdateService.EnsureNoLinks(source);
            files.Add((source, path, hash, new FileInfo(source).Length));
        }
        var modelHashes = new StringBuilder();
        var ids = new List<string>();
        foreach (var model in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (WeightsPath(PackDirectory, model) is not { } weight)
            {
                if (modelIds is null && defaultModel != model.Id) continue;
                throw new InvalidDataException($"Le modèle {model.Name} est absent ou incomplet. Vérifiez ses fichiers avant l’export.");
            }
            ids.Add(model.Id);
            foreach (var part in model.Files)
            {
                files.Add((Path.Combine(Path.GetDirectoryName(weight)!, part.FileName), "models/" + part.FileName, part.Sha256, part.Bytes));
                modelHashes.Append(part.Sha256).Append("  ").Append(part.FileName).Append('\n');
            }
        }
        if (ids.Count == 0) throw new InvalidOperationException("Installez au moins un modèle de conversation complet avant de créer le MasterPack.");
        var selected = defaultModel ?? SelectedId();
        if (!ids.Contains(selected)) selected = ids[0];
        var manifests = new Dictionary<string, string>
        {
            ["wad/SHA256SUMS.txt"] = document,
            ["models/SHA256SUMS.txt"] = modelHashes.ToString(),
            ["models/selected-model.txt"] = selected
        };
        var bytes = checked(files.Sum(f => f.Size) + manifests.Values.Sum(value => (long)Encoding.UTF8.GetByteCount(value)));
        var largest = files.Max(f => f.Size);
        RequireSpace(parent, bytes + 64 * 1024 * 1024, largest);
        var name = $"MasterPack-GLPI-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var destination = Path.Combine(parent, name);
        var staging = destination + ".part";
        if (Directory.Exists(staging) || Directory.Exists(destination)) throw new IOException("Le dossier cible existe déjà.");
        Directory.CreateDirectory(staging);
        try
        {
            long done = 0;
            if (configure is not null)
            {
                await configure(staging, ct).ConfigureAwait(false);
                done = MasterConfigurationBytes(staging, ct);
                RequireSpace(parent, bytes + 64 * 1024 * 1024, largest);
                bytes = checked(bytes + done);
                progress.Report(done);
            }
            foreach (var file in files)
            {
                await CopyVerifiedAsync(file.Source, UpdateService.Combine(staging, file.Relative), file.Hash, file.Size, done, progress, ct).ConfigureAwait(false);
                done += file.Size;
            }
            foreach (var (relative, contents) in manifests)
            {
                var path = UpdateService.Combine(staging, relative);
                UpdateService.EnsureNoLinks(path);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await output.WriteAsync(Encoding.UTF8.GetBytes(contents), ct).ConfigureAwait(false);
            }
            progress.Report(bytes);
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return (name, ids.Count, bytes);
        }
        catch
        {
            try { UpdateService.EnsureNoLinks(staging); Directory.Delete(staging, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
            throw;
        }
    }
}
