using System.Buffers.Binary;

namespace GlpiPilot.Core;

// Test-only partial class gives the oracle access to the actual inventory predicate.
internal static partial class RelaisModelCatalog
{
    internal static object WeightCatalogue() => GenerationReference.AllIds.Select(Language).Select(model => new
    {
        id = model.Id,
        files = model.Files.Select(part => new {
            name = part.FileName, bytes = part.Bytes, sha256 = part.Sha256.ToLowerInvariant(),
            metadataOnly = part.MetadataOnly && part.AdditionalFiles.Count > 0
        })
    });

    internal static IEnumerable<object> WeightChecks(string folder)
    {
        var basis = Language(GenerationReference.AllIds[0]);
        var path = Path.Combine(folder, Path.GetRandomFileName());
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            foreach (var version in new uint[] { 1, 2, 3, 4 })
            foreach (var tensors in new ulong[] { 0, 1, 2, ulong.MaxValue })
            foreach (var metadata in new ulong[] { 0, 1, 2, ulong.MaxValue })
            foreach (var bytes in new[] { 24, 37, 60, 61, 98 })
            foreach (var kind in new[] { 0, 1, 2 })
            {
                var header = new byte[bytes];
                "GGUF"u8.CopyTo(header);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), version);
                BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), tensors);
                BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), metadata);
                File.WriteAllBytes(path, header);
                var fixture = basis with {
                    Bytes = bytes, MetadataOnly = kind != 0,
                    AdditionalFiles = kind == 2 ? [basis] : []
                };
                yield return new { version, tensors, metadata, bytes, metadataOnly = kind == 2,
                    expected = LooksLikeWeights(path, fixture) };
            }
        }
        finally { File.Delete(path); }
    }
}
