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
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int count;
            // All reads use the rented block directly. FileStream doesn't need another per-file buffer.
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while ((count = await input.ReadAsync(buffer.AsMemory(0, bufferSize), ct).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    copiedBytes += count;
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expectedSha256)
                    throw new InvalidDataException("Un fichier du runtime KBZA a été modifié dans le pack.");
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            // Verify the closed copy through a new handle. On Windows, real-time protection examines a
            // new file at its first opening: done here, four copies at a time, that cost no longer falls
            // on the next start, whose check opens every file (bench, 7,243 files: 1.8 s instead of 6.3 s;
            // the packaged EXE took 156 s instead of 14 s to restart when the copy kept its writing handle).
            await using (var copied = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
                while ((count = await copied.ReadAsync(buffer.AsMemory(0, bufferSize), ct).ConfigureAwait(false)) > 0)
                    hash.AppendData(buffer, 0, count);
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expectedSha256)
                throw new InvalidDataException("La copie privée du runtime KBZA n’est pas conforme.");
            ct.ThrowIfCancellationRequested();
            return copiedBytes;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
