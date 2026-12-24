using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>Where llama.cpp puts the weights of a model when every layer goes to a graphics chip, read from the header of its file.
/// Chip: what the chip holds. Memory: the word table, which the computer keeps. Experts: what the experts of each layer weigh, the
/// part a card with a memory of its own can leave to the computer. The n-gram table is read from the disk as it is needed, and the
/// block that only predicts several words at once is not loaded: neither counts.</summary>
internal sealed record RelaisWeightsLayout(long Chip, long Memory, IReadOnlyList<long> Experts)
{
    // A header holds the vocabulary: 11 MB for Qwen4. Longer than this, or with more entries, it is not one.
    private const long LongestText = 1 << 24;
    private const ulong MostTensors = 100_000, MostValues = 100_000, MostItems = 50_000_000;

    /// <summary>How many layers leave their experts to the computer so that the rest holds in this room, none first. Null when even
    /// all of them are not enough.</summary>
    internal int? ExpertLayersOutside(long room)
    {
        long held = Chip;
        for (int layers = 0; ; layers++)
        {
            if (held <= room) return layers;
            if (layers == Experts.Count) return null;
            held -= Experts[layers];
        }
    }

    internal static RelaisWeightsLayout Read(string weights)
    {
        using var file = new FileStream(weights, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        try { return Read(file); }
        catch (Exception error) when (error is EndOfStreamException or OverflowException) { throw Unreadable(); }
    }

    private static InvalidDataException Unreadable() => new("L’en-tête du modèle est illisible.");

    internal static RelaisWeightsLayout Read(Stream file)
    {
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("GGUF"u8) || reader.ReadUInt32() is not (2 or 3)) throw Unreadable();
        ulong tensors = reader.ReadUInt64(), values = reader.ReadUInt64();
        if (tensors > MostTensors || values > MostValues) throw Unreadable();
        long blocks = 0, predicting = 0, alignment = 32;
        for (ulong i = 0; i < values; i++)
        {
            var key = Text(reader);
            var number = Value(reader, reader.ReadUInt32());
            if (key.EndsWith(".block_count", StringComparison.Ordinal)) blocks = number;
            else if (key.EndsWith(".nextn_predict_layers", StringComparison.Ordinal)) predicting = number;
            else if (key == "general.alignment") alignment = number;
        }
        var places = new List<(string Name, long Offset)>((int)tensors);
        for (ulong i = 0; i < tensors; i++)
        {
            var name = Text(reader);
            uint dimensions = reader.ReadUInt32();
            if (dimensions > 8) throw Unreadable();
            Skip(file, dimensions * 8 + 4);
            places.Add((name, checked((long)reader.ReadUInt64())));
        }
        if (alignment <= 0 || blocks is < 0 or > 10_000) throw Unreadable();
        long data = (file.Position + alignment - 1) / alignment * alignment;
        places.Sort((one, other) => one.Offset.CompareTo(other.Offset));
        long chip = 0, memory = 0;
        var experts = new long[Math.Max(0, blocks - predicting)];
        // Without an output of its own, the model writes with its word table: the chip holds a copy of it.
        bool tied = !places.Exists(place => place.Name == "output.weight");
        for (int i = 0; i < places.Count; i++)
        {
            var (name, offset) = places[i];
            // A tensor ends where the next one starts: no table of number formats to keep up to date.
            long bytes = (i + 1 < places.Count ? places[i + 1].Offset : file.Length - data) - offset;
            if (bytes < 0) throw Unreadable();
            if (name == "per_layer_token_embd.weight") continue;
            if (name == "token_embd.weight")
            {
                memory += bytes;
                if (!tied) continue;
            }
            else if (Layer(name) is { } layer)
            {
                if (layer >= experts.Length) continue;
                if (name.Contains("_exps", StringComparison.Ordinal)) experts[layer] += bytes;
            }
            chip += bytes;
        }
        return new(chip, memory, experts.Any(bytes => bytes > 0) ? experts : []);
    }

    private static int? Layer(string name) => name.StartsWith("blk.", StringComparison.Ordinal) && name.IndexOf('.', 4) is > 4 and var end
        && int.TryParse(name.AsSpan(4, end - 4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int layer) ? layer : null;

    private static string Text(BinaryReader reader)
    {
        ulong length = reader.ReadUInt64();
        if (length > LongestText) throw Unreadable();
        var bytes = reader.ReadBytes((int)length);
        return bytes.Length == (int)length ? Encoding.UTF8.GetString(bytes) : throw new EndOfStreamException();
    }

    private static void Skip(Stream file, long bytes)
    {
        if (bytes > file.Length - file.Position) throw new EndOfStreamException();
        file.Seek(bytes, SeekOrigin.Current);
    }

    // The whole numbers of a header, zero for the rest. The types are those of gguf_type in ggml/include/gguf.h.
    private static long Value(BinaryReader reader, uint type)
    {
        const uint text = 8, list = 9;
        if (type == text) { Skip(reader.BaseStream, checked((long)reader.ReadUInt64())); return 0; }
        if (type != list)
        {
            Span<byte> number = stackalloc byte[8];
            number.Clear();
            reader.BaseStream.ReadExactly(number[..Width(type)]);
            return type is 6 or 12 ? 0 : BinaryPrimitives.ReadInt64LittleEndian(number);
        }
        uint kind = reader.ReadUInt32();
        ulong count = reader.ReadUInt64();
        if (count > MostItems || kind == list) throw Unreadable();
        if (kind != text) Skip(reader.BaseStream, checked((long)count * Width(kind)));
        else for (ulong i = 0; i < count; i++) Skip(reader.BaseStream, checked((long)reader.ReadUInt64()));
        return 0;
    }

    private static int Width(uint type) => type switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => throw Unreadable() };
}
