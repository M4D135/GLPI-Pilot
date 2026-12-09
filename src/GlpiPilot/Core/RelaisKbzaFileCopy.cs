using System.Buffers;
using System.IO;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

/// <summary>Copy into a private preparation stage, verifying the source bytes
/// while writing and independently reading the destination before accepting it.
/// The caller owns stage cleanup after all concurrent copies have finished.</summary>
internal static class RelaisKbzaFileCopy
{
    internal static async Task<long> CopyVerifiedAsync(string source, string destination, string expectedSha256, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        const int bufferSize = 131072;
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        long copiedBytes = 0;
        try
        {
            using var sourceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(0, bufferSize), ct).ConfigureAwait(false)) > 0)
            {
                sourceHash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                copiedBytes += count;
            }
            if (Convert.ToHexString(sourceHash.GetHashAndReset()).ToLowerInvariant() != expectedSha256)
                throw new InvalidDataException("Un fichier du runtime KBZA a été modifié dans le pack.");
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        await using var copied = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (Convert.ToHexString(await SHA256.HashDataAsync(copied, ct).ConfigureAwait(false)).ToLowerInvariant() != expectedSha256)
            throw new InvalidDataException("La copie privée du runtime KBZA n’est pas conforme.");
        ct.ThrowIfCancellationRequested();
        return copiedBytes;
    }
}
