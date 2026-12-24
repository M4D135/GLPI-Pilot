using System.Text;
using GlpiPilot.Core;

/// <summary>What the header of a model says of the memory it takes, read from invented files.</summary>
internal static class RelaisWeightsChecks
{
    /// <summary>Tensors of a model with so many layers: a word table of 20, an output of 30, then for each layer its body and its experts.</summary>
    internal static IEnumerable<(string Name, int Bytes)> Layers(int count, int body, int experts) =>
        new[] { ("token_embd.weight", 20), ("output.weight", 30) }.Concat(Enumerable.Range(0, count)
            .SelectMany(i => new[] { ($"blk.{i}.attn_q.weight", body), ($"blk.{i}.ffn_up_exps.weight", experts) }));

    internal static void Layout()
    {
        var plain = RelaisWeightsLayout.Read(File(Layers(4, 10, 30), 4));
        Require(plain is { Chip: 190, Memory: 20 } && plain.Experts.SequenceEqual([30L, 30, 30, 30]), "la table des mots reste à l’ordinateur et ne compte qu’une fois : " + plain);
        // Qwen4 ends with a block that predicts several words at once, that no engine of ours loads, and brings a table read from the disk.
        var qwen4 = RelaisWeightsLayout.Read(File(Layers(5, 10, 30).Append(("per_layer_token_embd.weight", 500)), 5, predicting: 1));
        Require(qwen4 is { Chip: 190, Memory: 20 } && qwen4.Experts.Count == 4, "la partie qui prédit plusieurs mots et la table du disque ne comptent pas : " + qwen4);
        // Gemma writes with its word table: the chip needs its own copy.
        var tied = RelaisWeightsLayout.Read(File([("token_embd.weight", 20), ("blk.0.attn_q.weight", 10)], 1));
        Require(tied is { Chip: 30, Memory: 20 } && tied.Experts.Count == 0, "une table qui sert aussi à écrire est copiée sur la puce : " + tied);
        foreach (var broken in new[] { File(Layers(4, 10, 30), 4).ToArray()[..90], "GLPI"u8.ToArray(), [] })
        {
            using var file = new InventedFile(broken);
            try { RelaisWeightsLayout.Read(file.Path); throw new InvalidOperationException("Mémoire du modèle : un en-tête coupé est accepté."); }
            catch (InvalidDataException) { }
        }

        // Qwen4 IQ3_S, in MiB: 40 layers, its experts first on the card, then to the computer as the card gets smaller.
        var card = new RelaisWeightsLayout(14_400, 1_000, [.. Enumerable.Repeat(312L, 40)]);
        foreach (var (free, outside) in new (long, int?)[] { (30_841, 0), (23_036, 0), (15_037, 7), (11_042, 20), (7_019, 33), (4_000, null) })
            Require(card.ExpertLayersOutside(free - 2_620) == outside, $"couches laissées à l’ordinateur pour {free} Mio libres : {card.ExpertLayersOutside(free - 2_620)}");
        Require(new RelaisWeightsLayout(5_000, 500, []).ExpertLayersOutside(4_999) is null, "un modèle sans experts tient entier ou pas du tout");
        // What llama.cpp itself builds for --n-cpu-moe 2, in one pattern.
        var pattern = new System.Text.RegularExpressions.Regex(RelaisLlamaNative.ExpertPattern(2));
        Require(pattern.IsMatch("blk.1.ffn_gate_exps.weight") && !pattern.IsMatch("blk.2.ffn_gate_exps.weight") && !pattern.IsMatch("blk.12.ffn_up_exps.weight")
            && !pattern.IsMatch("blk.1.ffn_gate_inp.weight"), "seuls les experts des premières couches quittent la carte");
    }

    // A GGUF header and its data, every tensor aligned on one byte so that the sizes stay readable.
    private static MemoryStream File(IEnumerable<(string Name, int Bytes)> tensors, uint blocks, uint predicting = 0)
    {
        var all = tensors.ToArray();
        var file = new MemoryStream();
        using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        void Text(string value) { writer.Write((ulong)Encoding.UTF8.GetByteCount(value)); writer.Write(Encoding.UTF8.GetBytes(value)); }
        void Number(string key, uint value) { Text(key); writer.Write(4u); writer.Write(value); }
        writer.Write("GGUF"u8); writer.Write(3u); writer.Write((ulong)all.Length); writer.Write(5ul);
        Text("general.architecture"); writer.Write(8u); Text("essai");
        Text("tokenizer.ggml.tokens"); writer.Write(9u); writer.Write(8u); writer.Write(2ul); Text("un"); Text("deux");
        Number("essai.block_count", blocks); Number("essai.nextn_predict_layers", predicting); Number("general.alignment", 1);
        ulong offset = 0;
        foreach (var (name, bytes) in all)
        {
            Text(name); writer.Write(1u); writer.Write((ulong)bytes); writer.Write(0u); writer.Write(offset);
            offset += (ulong)bytes;
        }
        writer.Write(new byte[offset]);
        writer.Flush();
        file.Position = 0;
        return file;
    }

    internal sealed class InventedFile : IDisposable
    {
        internal InventedFile(IEnumerable<(string Name, int Bytes)> tensors) : this(File(tensors, 4).ToArray()) { }
        internal InventedFile(byte[] content) => System.IO.File.WriteAllBytes(Path, content);
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "GLPI-Pilot-essai-" + Guid.NewGuid().ToString("N") + ".gguf");
        public void Dispose() => System.IO.File.Delete(Path);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("Mémoire du modèle : " + message); }
}
