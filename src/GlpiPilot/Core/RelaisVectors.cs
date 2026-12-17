using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Vectors of the search by meaning, kept as signed bytes: one thousand bytes for a ticket instead of four thousand.</summary>
internal static class RelaisVectors
{
    /// <summary>The weights and the text a vector was made from. Changing either makes every vector again.</summary>
    internal const string Model = RelaisModelCatalog.MeaningId + "/1";
    private const int TextCharacters = 900, DescriptionCharacters = 500;

    /// <summary>What the vector of a ticket reads: its title, its category, the start of its description, its solutions. For an audience
    /// limited to published solutions, those alone.</summary>
    internal static string Text(TicketLibraryDocument document, IEnumerable<TicketLibraryCitation> solutions, bool published)
    {
        var solution = Flat(string.Join(' ', solutions.Where(c => c.IsSolution && (!published || c.IsPublicSolution)
            || !published && c.ResolutionOrigin is not null).OrderByDescending(c => c.IsSolution).Select(c => c.Excerpt)));
        return published ? Cut(solution) : Text(document.Seed.Title, document.Seed.Category, RelaisTicketView.Description(document), solution);
    }
    internal static string Text(string title, string category, string description, string solution) =>
        Cut(title + ". " + category + ". " + Cut(Flat(description), DescriptionCharacters) + " " + Flat(solution));

    internal static string Cut(string text, int length = TextCharacters) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    /// <summary>A text on one line.</summary>
    internal static string Flat(string text) => Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim();

    /// <summary>Scaled to its largest component, whatever its length: only the direction of a vector means anything.</summary>
    internal static byte[] Pack(ReadOnlySpan<float> values)
    {
        float largest = 0;
        foreach (var value in values) if (float.IsFinite(value)) largest = Math.Max(largest, Math.Abs(value));
        var packed = new byte[values.Length];
        if (largest == 0) return packed;
        for (int i = 0; i < values.Length; i++)
            packed[i] = unchecked((byte)(sbyte)(float.IsFinite(values[i]) ? MathF.Round(values[i] / largest * sbyte.MaxValue) : 0));
        return packed;
    }

    /// <summary>The cosine of two packed vectors; zero when one is empty or they do not come from the same model.</summary>
    internal static double Cosine(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        if (first.Length != second.Length) return 0;
        long product = 0, left = 0, right = 0;
        for (int i = 0; i < first.Length; i++)
        {
            int a = unchecked((sbyte)first[i]), b = unchecked((sbyte)second[i]);
            product += a * b; left += a * a; right += b * b;
        }
        return left == 0 || right == 0 ? 0 : product / Math.Sqrt((double)left * right);
    }

    // One fixed BGE query against an entire inventory. Keep the signed integer
    // arithmetic of Cosine. Each product fits in Int16, a sum of 1024 in Int32.
    internal sealed class IndexQuery
    {
        private readonly byte[] _query;
        private readonly int _norm;

        internal IndexQuery(byte[] query)
        {
            if (query.Length != 1024) throw new ArgumentException("Dimension BGE invalide.", nameof(query));
            _query = query;
            foreach (var value in MemoryMarshal.Cast<byte, sbyte>(query.AsSpan())) _norm += value * value;
        }

        internal double Compare(ReadOnlySpan<byte> candidate)
        {
            if (candidate.Length != _query.Length || _norm == 0) return 0;
            if (!Vector.IsHardwareAccelerated || candidate.Length % Vector<sbyte>.Count != 0)
                return Cosine(_query, candidate);
            var left = MemoryMarshal.Cast<byte, sbyte>(_query.AsSpan());
            var right = MemoryMarshal.Cast<byte, sbyte>(candidate);
            var dot = Vector<int>.Zero;
            var norm = Vector<int>.Zero;
            for (int i = 0; i < right.Length; i += Vector<sbyte>.Count)
            {
                Vector.Widen(new Vector<sbyte>(left[i..]), out var a, out var b);
                Vector.Widen(new Vector<sbyte>(right[i..]), out var x, out var y);
                dot += SumPairs(a * x) + SumPairs(b * y);
                norm += SumPairs(x * x) + SumPairs(y * y);
            }
            int square = Vector.Sum(norm);
            return square == 0 ? 0 : Vector.Sum(dot) / Math.Sqrt((double)_norm * square);
        }

        private static Vector<int> SumPairs(Vector<short> products) =>
            Vector.WidenLower(products) + Vector.WidenUpper(products);
    }
}
