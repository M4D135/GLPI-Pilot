using System.Security.Cryptography;
using GlpiPilot.Core;

internal static class KbzaFileCopyChecks
{
    internal static IReadOnlyList<(string Name, Func<Task> Run)> Create(string root) =>
    [
        ("KBZA copy: exact bytes and length survive an empty file, block boundaries and multiple blocks", () => FixtureAsync(root, "exact", async (directory, ct) =>
        {
            foreach (var size in new[] { 0, 1, 131_071, 131_072, 131_073, 1_048_699 })
            {
                var bytes = Payload(size);
                var source = Path.Combine(directory, "source-" + size);
                var destination = Path.Combine(directory, "destination-" + size);
                await File.WriteAllBytesAsync(source, bytes, ct);
                var copied = await RelaisKbzaFileCopy.CopyVerifiedAsync(source, destination, Hash(bytes), ct);
                Require(copied == bytes.LongLength && new FileInfo(destination).Length == bytes.LongLength,
                    "The verified byte count or destination length differs from the complete source.");
                Require(File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes)
                    && File.ReadAllBytes(source).AsSpan().SequenceEqual(bytes),
                    "The copy changed, omitted or appended source bytes.");
            }
        })),
        ("KBZA copy: a missing source leaves no private destination", () => FixtureAsync(root, "missing", async (directory, ct) =>
        {
            var source = Path.Combine(directory, "absent");
            var destination = Path.Combine(directory, "destination");
            await RejectAsync<FileNotFoundException>(() => RelaisKbzaFileCopy.CopyVerifiedAsync(source, destination, Hash([]), ct));
            Require(!File.Exists(destination), "A missing source left a file in the stage.");
        })),
        ("KBZA copy: source changed beyond the first chunk is rejected against the approved digest", () => FixtureAsync(root, "digest", async (directory, ct) =>
        {
            var bytes = Payload(262_177);
            var approved = Hash(bytes);
            bytes[200_003] ^= 0x80;
            var source = Path.Combine(directory, "source");
            var destination = Path.Combine(directory, "destination");
            await File.WriteAllBytesAsync(source, bytes, ct);
            await RejectAsync<InvalidDataException>(() => RelaisKbzaFileCopy.CopyVerifiedAsync(source, destination, approved, ct));
            Require(File.ReadAllBytes(source).AsSpan().SequenceEqual(bytes), "Rejecting a source must not modify it.");
            // A failed destination belongs to the caller's unpublished stage.
            // This helper does not own the stage's removal policy.
        })),
        ("KBZA copy: a preexisting destination remains byte-for-byte intact", () => FixtureAsync(root, "existing", async (directory, ct) =>
        {
            var bytes = Payload(131_119);
            var previous = Payload(281);
            var source = Path.Combine(directory, "source");
            var destination = Path.Combine(directory, "destination");
            await File.WriteAllBytesAsync(source, bytes, ct);
            await File.WriteAllBytesAsync(destination, previous, ct);
            await RejectAsync<IOException>(() => RelaisKbzaFileCopy.CopyVerifiedAsync(source, destination, Hash(bytes), ct));
            Require(File.ReadAllBytes(destination).AsSpan().SequenceEqual(previous), "CreateNew overwrote a preexisting destination.");
            Require(File.ReadAllBytes(source).AsSpan().SequenceEqual(bytes), "An existing destination changed the source.");
        })),
        ("KBZA copy: cancellation before entry creates no destination and completes within the fixture deadline", () => FixtureAsync(root, "cancelled", async (directory, ct) =>
        {
            var bytes = Payload(131_119);
            var source = Path.Combine(directory, "source");
            var destination = Path.Combine(directory, "destination");
            await File.WriteAllBytesAsync(source, bytes, ct);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await RejectAsync<OperationCanceledException>(() => RelaisKbzaFileCopy.CopyVerifiedAsync(source, destination, Hash(bytes), cancelled.Token));
            Require(!File.Exists(destination), "A cancelled copy created a destination before observing cancellation.");
            Require(File.ReadAllBytes(source).AsSpan().SequenceEqual(bytes), "A cancelled copy changed the source.");
        }))
    ];

    private static async Task FixtureAsync(string root, string name, Func<string, CancellationToken, Task> check)
    {
        var directory = Path.Combine(root, "kbza-copy-" + name);
        Directory.CreateDirectory(directory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await check(directory, deadline.Token).WaitAsync(TimeSpan.FromSeconds(6)); }
        // Strict deletion also detects handles left open by a success or refusal on Windows.
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static byte[] Payload(int size)
    {
        var bytes = new byte[size];
        new Random(580).NextBytes(bytes);
        return bytes;
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidDataException(message); }
    private static async Task RejectAsync<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new InvalidDataException("Expected refusal: " + typeof(T).Name);
    }
}
