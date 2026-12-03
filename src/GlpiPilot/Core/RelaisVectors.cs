namespace GlpiPilot.Core;

/// <summary>Vectors of the search by meaning, kept as signed bytes: one thousand bytes for a ticket instead of four thousand.</summary>
internal static class RelaisVectors
{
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
}
