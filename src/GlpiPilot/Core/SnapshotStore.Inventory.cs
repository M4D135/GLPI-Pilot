using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace GlpiPilot.Core;

public sealed partial class SnapshotStore
{
    // One inventory operation can legitimately exceed the 512 MiB import envelope.
    // The local receipt retains exactly the ordered rows confirmed by that operation.
    private const long MaximumInventoryBytes = 8L * 1024 * 1024 * 1024;
    private const int InventoryBlockLimit = 64 * 1024 * 1024;
    private const int InventoryBlockTarget = 4 * 1024 * 1024;
    private const int InventoryBlockRows = 256;
    private sealed record InventoryHeader(SnapshotDocument Document, int LocationCount);

    private static bool IsVerifiedInventory(ExtractionResult data) =>
        data.Complete && data.Provenance is { SourceKind: "browser", Method: "ticket-history-index",
            InitialScopeVerified: true, SearchVerified: true, ScopeVerified: true, ScopeFingerprint.Length: > 0 };

    private static string BlockName(string group, int offset) =>
        group + "/" + offset.ToString(CultureInfo.InvariantCulture) + ".json";

    private static void WriteInventory(Stream file, SnapshotDocument document, CancellationToken ct)
    {
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
        long total = 0;
        void WriteBlock<T>(string name, T value)
        {
            ct.ThrowIfCancellationRequested();
            using var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
            using var writer = new BoundedStream(entry, Math.Min(InventoryBlockLimit, MaximumInventoryBytes - total), reading: false);
            JsonSerializer.SerializeAsync(writer, value, Json, ct).GetAwaiter().GetResult();
            total += writer.Length;
        }

        var header = new SnapshotDocument
        {
            Metadata = document.Metadata, Data = document.Data.WithoutRows(), Dashboard = document.Dashboard,
            Cities = document.Cities, Queries = document.Queries, Populations = document.Populations,
            LocationEvidence = document.LocationEvidence?.WithoutMatches()
        };
        WriteBlock("context.json", new InventoryHeader(header, document.LocationEvidence?.Matches.Count ?? 0));
        var rows = document.Data.Rows;
        for (var start = 0; start < rows.Count;)
        {
            long estimate = 0;
            var count = 0;
            while (count < InventoryBlockRows && start + count < rows.Count)
            {
                var row = rows[start + count];
                // JSON escaping needs at most six bytes per UTF-16 code unit.
                long rowBytes = 3 + row.Sum(cell => 5L + 6L * (cell?.Length ?? 0));
                if (count > 0 && estimate + rowBytes > InventoryBlockTarget) break;
                estimate += rowBytes;
                count++;
            }
            WriteBlock(BlockName("rows", start), rows.GetRange(start, count));
            start += count;
        }
        if (document.LocationEvidence is { Matches: var matches })
            for (var start = 0; start < matches.Count; start += InventoryBlockRows)
                WriteBlock(BlockName("locations", start), matches.GetRange(start, Math.Min(InventoryBlockRows, matches.Count - start)));
    }

    private static SnapshotDocument ReadInventory(Stream file, SnapshotMetadata metadata, CancellationToken ct, bool verifyOnly)
    {
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var position = 0;
        long total = 0;
        T ReadBlock<T>(string name)
        {
            ct.ThrowIfCancellationRequested();
            if (position >= archive.Entries.Count) throw new InvalidDataException("Bloc d’historique absent.");
            var block = archive.Entries[position++];
            if (block.FullName != name || block.Length is <= 0 or > InventoryBlockLimit || block.Length > MaximumInventoryBytes - total)
                throw new InvalidDataException("Structure ou taille de bloc d’historique invalide.");
            total += block.Length;
            using var content = block.Open();
            using var reader = new BoundedStream(content, block.Length, reading: true);
            var value = JsonSerializer.DeserializeAsync<T>(reader, Json, ct).GetAwaiter().GetResult();
            if (value is null || reader.Length != block.Length) throw new InvalidDataException("Bloc d’historique incomplet.");
            return value;
        }

        var header = ReadBlock<InventoryHeader>("context.json");
        var doc = header.Document;
        if (doc?.Data is not { Rows.Count: 0 } || !IsVerifiedInventory(doc.Data) || doc.Metadata?.Rows != metadata.Rows || doc.Data.ExpectedTotal != metadata.Rows
            || header.LocationCount < 0 || header.LocationCount > metadata.Rows
            || (doc.LocationEvidence?.Matches?.Count ?? 0) != 0
            || doc.LocationEvidence is null && header.LocationCount > 0)
            throw new InvalidDataException("Le contexte de l’historique est invalide.");
        // The entire immutable ZIP has already been checked against the saved SHA-256.
        // Rechecking a generation for fallback must not allocate its full rows alongside the new live inventory.
        if (verifyOnly) return doc;
        doc.Data.Rows.EnsureCapacity(metadata.Rows);
        while (doc.Data.Rows.Count < metadata.Rows)
        {
            var rows = ReadBlock<List<string[]>>(BlockName("rows", doc.Data.Rows.Count));
            if (rows.Count is < 1 or > InventoryBlockRows || rows.Count > metadata.Rows - doc.Data.Rows.Count
                || rows.Any(row => row is null || row.Length > metadata.Columns))
                throw new InvalidDataException("Les lignes de l’historique sont incohérentes.");
            doc.Data.Rows.AddRange(rows);
        }
        if (doc.LocationEvidence is { } evidence)
        {
            if (evidence.Matches is null) throw new InvalidDataException("Décisions de localisation absentes.");
            evidence.Matches.EnsureCapacity(header.LocationCount);
            while (evidence.Matches.Count < header.LocationCount)
            {
                var matches = ReadBlock<List<SnapshotLocationMatch>>(BlockName("locations", evidence.Matches.Count));
                if (matches.Count is < 1 or > InventoryBlockRows || matches.Count > header.LocationCount - evidence.Matches.Count)
                    throw new InvalidDataException("Le nombre de décisions de localisation est incohérent.");
                evidence.Matches.AddRange(matches);
            }
        }
        if (position != archive.Entries.Count) throw new InvalidDataException("L’historique contient des blocs supplémentaires.");
        return doc;
    }
}
