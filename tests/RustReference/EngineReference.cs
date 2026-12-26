using System.Text;
using GlpiPilot.Core;

// Generate arguments only. Neither the engine nor the dummy files are opened.
internal static class EngineReference
{
    internal static IEnumerable<object> Arguments()
    {
        var processors = Environment.ProcessorCount;
        var shared = RelaisDecisionHardware.SharedCores();
        foreach (var model in GenerationReference.AllIds)
        foreach (var mode in new[] { "auto", "off", "high" })
        foreach (var temperature in new double?[] { null, 0, 0.00001, 0.65, 2 })
        {
            using var turn = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(mode, temperature), "deep");
            var language = RelaisModelCatalog.Language(model);
            var profile = RelaisGenerationSettings.Capture(language);
            foreach (var draft in new[] { false, true })
            foreach (var variant in new[] { "cpu", "graphics", "trial" })
            {
                var graphics = variant == "graphics";
                var tiles = variant == "trial";
                var tuning = tiles ? RelaisEngineTuning.Create(4, 2, 64, null)
                    : graphics ? RelaisEngineTuning.Graphics : null;
                var expected = RelaisLocalModel.EngineArguments("modèle local.gguf", 384, graphics,
                    "Consigne de test", "entrée.txt", tuning, profile, tiles);
                if (language.Style != RelaisPromptStyle.Gguf)
                {
                    var effort = draft ? (profile is { Thinking: not "off" } ? profile.Thinking : "high") : "off";
                    var template = language.Style == RelaisPromptStyle.Qwen4
                        ? RelaisLocalModel.Qwen4Template(effort, draft)
                        : RelaisLocalModel.Template(language.Style, draft);
                    expected.AddRange(["--jinja", "--chat-template", template]);
                }
                if (draft) expected.AddRange(["--reverse-prompt", "</think>"]);
                yield return new { model, mode, temperature, processors, shared, variant, draft, expected };
            }
        }
    }

    internal static IEnumerable<object> Threads()
    {
        foreach (var processors in Enumerable.Range(1, 128))
        foreach (var shared in new[] { false, true })
            yield return new { processors, shared, expected = RelaisEngineTuning.ThreadsFor(processors, shared) };
    }

    internal static async Task<List<object>> Measures()
    {
        const string load = "common_perf_print:    load time = 409.78 ms";
        const string prompt = "common_perf_print: prompt eval time = 409.23 ms / 23 tokens (17.79 ms per token, 56.20 tokens per second)";
        const string eval = "llama_perf_context_print:     eval time = 277.18 ms / 6 runs   (   46.20 ms per token, 21.65 tokens per second)";
        const string windows = "0.01.969.366 I ";
        string[] samples = [
            "", load, prompt, eval, $"{load}\n{prompt}\n{eval}",
            $"{windows}{load}\r\n{windows}{prompt}\r\n{windows}{eval}\r\n",
            $"texte {load}\n{prompt} fin\n{eval} ", load + "\n" + load.Replace("409.78", "51"),
            prompt.Replace("17.79", "-nan(ind)").Replace("56.20", "inf"),
            eval.Replace("6 runs", "2147483648 runs"), eval.Replace("6 runs", "6 tokens"),
            prompt.Replace("409.23", "1.25"), prompt.Replace("409.23", "0.00"),
            windows.Replace(" I ", " X ") + load, load.Replace("409.78", "1e2"),
            load.PadRight(300), new string('x', 8192) + load + "\n" + eval,
            load.Replace("409.78", new string('9', 160)), " \r\n" + prompt + "\n" + eval
        ];
        var results = new List<object>();
        foreach (var sample in samples)
        {
            using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(sample)));
            var m = await RelaisLocalModel.MeasureAsync(reader);
            foreach (var total in new[] { 600d, 2000d })
                results.Add(new { sample, total, loadMs = m.LoadMs, promptMs = m.PromptMs,
                    promptTokens = m.PromptTokens, generationMs = m.GenerationMs, generatedTokens = m.GeneratedTokens,
                    overheadMs = RelaisLocalModel.ShortProcessLoad(m, total) });
        }
        return results;
    }
}
