using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>The vectors of the texts that ship with the application, made once by the same engine. A new computer needs minutes to read the general sheets: until then a
/// question found them by their words alone, and a danger told in other words could pass for an ordinary day. A text that has changed since has none here, and is read
/// on the computer as before. The workflow « Vecteurs livrés » makes this file again.</summary>
internal static class RelaisShippedVectors
{
    /// <summary>The values of a vector of this engine.</summary>
    internal const int Values = 1024;
    private const int Trace = SHA256.HashSizeInBytes;
    private static readonly Lazy<Dictionary<string, byte[]>> Shipped = new(() =>
    {
        var assembly = Assembly.GetExecutingAssembly();
        if (assembly.GetManifestResourceNames().SingleOrDefault(name => name.EndsWith("Resources.vecteurs-livres.bin", StringComparison.Ordinal)) is not { } resource) return [];
        using var stream = assembly.GetManifestResourceStream(resource)!;
        var file = new byte[stream.Length];
        stream.ReadExactly(file);
        return Read(file);
    });

    /// <summary>The vector of a text, or null when it did not ship, or is not of the length that a question of this engine has.</summary>
    internal static byte[]? Of(string text, int length = Values) => length == Values ? Shipped.Value.GetValueOrDefault(Sign(text)) : null;

    /// <summary>The vectors of all these texts, or null when one is missing.</summary>
    internal static byte[][]? OfAll(IReadOnlyList<string> texts, int length)
    {
        var found = texts.Select(text => Of(text, length)).OfType<byte[]>().ToArray();
        return found.Length == texts.Count ? found : null;
    }

    /// <summary>What a file holds, by the trace of each text. Nothing when another engine made it, or when it is cut.</summary>
    internal static Dictionary<string, byte[]> Read(ReadOnlySpan<byte> file)
    {
        var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var head = Head;
        if (!file.StartsWith(head) || (file.Length - head.Length) % (Trace + Values) != 0) return found;
        for (var left = file[head.Length..]; left.Length > 0; left = left[(Trace + Values)..])
            found[Convert.ToHexString(left[..Trace])] = left.Slice(Trace, Values).ToArray();
        return found;
    }

    /// <summary>The file of these texts, always in the same order.</summary>
    internal static byte[] Write(IEnumerable<(string Text, byte[] Vector)> made)
    {
        using var file = new MemoryStream();
        file.Write(Head);
        foreach (var (text, vector) in made.DistinctBy(one => one.Text).OrderBy(one => Sign(one.Text), StringComparer.Ordinal))
        {
            if (vector.Length != Values) throw new ArgumentException("Dimension BGE invalide.", nameof(made));
            file.Write(Convert.FromHexString(Sign(text)));
            file.Write(vector);
        }
        return file.ToArray();
    }

    private static byte[] Head => Encoding.UTF8.GetBytes(RelaisVectors.Model + "\n");
    private static string Sign(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
