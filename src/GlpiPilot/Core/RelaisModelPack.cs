using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

internal static partial class RelaisModelCatalog
{
    internal static Task<string> ImportPackAsync(string packRoot, string path, CancellationToken ct) =>
        ImportArchiveAsync(packRoot, path, null, [.. Models, Meaning, Ranking], ct);

    internal static async Task<string> ImportArchiveAsync(string packRoot, string path, string? directory,
        IReadOnlyList<RelaisModelFile> catalog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var file = File.OpenRead(path);
        if (file.Length > catalog.Max(model => model.DownloadBytes) + 128L * 1024 * 1024)
            throw new InvalidDataException("La taille du pack dépasse celle du catalogue local.");
        CheckZipDirectory(file);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count > 128) throw new InvalidDataException("Le pack contient trop d’entrées.");
        var candidates = archive.Entries.Where(entry => entry.FullName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).ToArray();
        static bool Named(ZipArchiveEntry entry, RelaisModelFile part) => entry.FullName.Equals(part.FileName, StringComparison.OrdinalIgnoreCase)
            || entry.FullName.Equals("wad/relais/models/" + part.FileName, StringComparison.OrdinalIgnoreCase);
        var model = catalog.FirstOrDefault(m => m.Files.Count == candidates.Length
            && m.Files.All(part => candidates.Count(entry => Named(entry, part) && entry.Length == part.Bytes) == 1));
        if (model is null)
            throw new InvalidDataException("Le pack doit contenir exactement tous les fichiers GGUF d’un modèle du catalogue, avec leurs noms et tailles publiés.");

        directory ??= StorageDirectory(packRoot, model, writing: true);
        var target = Path.Combine(directory, model.FileName);
        using var lease = LockDirectory(directory, target);
        bool installed = await ExistingModelAsync(packRoot, target, model, ct).ConfigureAwait(false);
        var prepared = new List<(string Temporary, string Target)>();
        try
        {
            if (!installed && new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < model.DownloadBytes)
                throw new IOException("Espace disque insuffisant pour importer les poids sélectionnés.");
            // Every part is fully checked before any previously installed file can be replaced.
            foreach (var part in model.Files)
            {
                var entry = candidates.Single(item => Named(item, part));
                var destination = Path.Combine(directory, part.FileName);
                var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".import";
                prepared.Add((temporary, destination));
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var compressed = entry.Open();
                await using (var output = installed ? null : new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                {
                    var buffer = new byte[131072]; long count = 0; int read;
                    while ((read = await compressed.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        if (read > part.Bytes - count) throw new InvalidDataException("Le contenu du pack dépasse la taille publiée.");
                        count += read;
                        hash.AppendData(buffer, 0, read);
                        if (output is not null) await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    if (count != part.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Les poids du pack ne correspondent pas à l’empreinte publiée pour cette quantification.");
                    if (output is not null) { await output.FlushAsync(ct).ConfigureAwait(false); output.Flush(flushToDisk: true); }
                }
            }
            ct.ThrowIfCancellationRequested();
            if (!installed) foreach (var (temporary, destination) in prepared.AsEnumerable().Reverse()) PublishWeights(temporary, destination);
            return model.Id;
        }
        finally { foreach (var (temporary, _) in prepared) File.Delete(temporary); }
    }

    // ZipArchive materializes the central directory for Entries. Inspect its fixed-size
    // footer first, including ZIP64 for the 9B/27B, before allocating for an external ZIP.
    private static void CheckZipDirectory(FileStream file)
    {
        const int eocdSize = 22;
        byte[] end = new byte[Math.Min((long)eocdSize + ushort.MaxValue, file.Length)];
        file.Position = file.Length - end.Length; file.ReadExactly(end);
        for (int pos = end.Length - eocdSize; pos >= 0; pos--)
        {
            var record = end.AsSpan(pos);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06054b50) continue;
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length - eocdSize)
                throw new InvalidDataException("La fin du pack ZIP est incohérente.");
            var count = (ulong)BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
            var length = (ulong)BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            var start = (ulong)BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            long footer = file.Length - end.Length + pos;
            ulong directoryEnd = (ulong)footer;
            if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0)
                throw new InvalidDataException("Les packs ZIP fractionnés ne sont pas pris en charge.");
            if (footer >= 20)
            {
                Span<byte> locator = stackalloc byte[20]; file.Position = footer - 20; file.ReadExactly(locator);
                if (BinaryPrimitives.ReadUInt32LittleEndian(locator) == 0x07064b50)
                {
                    var offset = BinaryPrimitives.ReadUInt64LittleEndian(locator[8..]);
                    if (offset > (ulong)(footer - 20) || (ulong)(footer - 20) - offset < 56)
                        throw new InvalidDataException("Répertoire ZIP64 invalide.");
                    Span<byte> large = stackalloc byte[56]; file.Position = (long)offset; file.ReadExactly(large);
                    if (BinaryPrimitives.ReadUInt32LittleEndian(large) != 0x06064b50 || BinaryPrimitives.ReadUInt64LittleEndian(large[16..]) != 0)
                        throw new InvalidDataException("Répertoire ZIP64 invalide.");
                    count = BinaryPrimitives.ReadUInt64LittleEndian(large[32..]);
                    length = BinaryPrimitives.ReadUInt64LittleEndian(large[40..]);
                    start = BinaryPrimitives.ReadUInt64LittleEndian(large[48..]);
                    directoryEnd = offset;
                }
            }
            if (count is 0 or > 128 || length > 128 * 1024 || start > directoryEnd || length != directoryEnd - start) throw new InvalidDataException("Le répertoire du pack ZIP dépasse les limites autorisées.");
            file.Position = 0;
            return;
        }
        throw new InvalidDataException("Le fichier ne contient pas de répertoire ZIP valide.");
    }
}
