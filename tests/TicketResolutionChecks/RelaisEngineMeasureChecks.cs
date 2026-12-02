using GlpiPilot.Core;
using System.Text;

// The engine timings read by the test bench: only the llama.cpp measure lines, numbers only, and only while the bench observes.
internal static class RelaisEngineMeasureChecks
{
    // Layout printed by common_perf_print in llama.cpp b12921 (common/sampling.cpp), after the diagnostics of a
    // llama-completion run. Several diagnostics carry tokens of the request; none of them may be kept.
    private static readonly string Sample = "build: 12921 (3f1c2a7) with MSVC 19.44.35217.0 for x64\r\n"
        + "llama_model_loader: loaded meta data with 40 key-value pairs and 310 tensors from Qwen3.5-2B-Q4_K_M.gguf (version GGUF V3 (latest))\r\n"
        + "system_info: n_threads = 4 (n_threads_batch = 4) / 8 | CPU : SSE3 = 1 | AVX = 1 | AVX2 = 1 |\r\n"
        + "main: prompt: 'Demande GLPI JSON : {\"question\":\"Imprimante Orion de Camille Martin\",\"note\":\"common_perf_print:        load time =    99999.00 ms\"}'\r\n"
        + "common_perf_print: prompt eval time =     1.00 ms / 77777 tokens (Imprimante Orion de Camille Martin)\r\n"
        + new string('x', 300) + "common_perf_print:        eval time =    9.00 ms /  88888 runs   (    1.00 ms per token,    1.00 tokens per second)\r\n"
        + "generate: n_ctx = 4096, n_batch = 256, n_predict = 384, n_keep = 0\r\n\r\n"
        + "common_perf_print:    sampling time =      12.34 ms\r\n"
        + "common_perf_print:    samplers time =       5.67 ms /   212 tokens\r\n"
        + "common_perf_print:        load time =    1532.10 ms\r\n"
        + "common_perf_print: prompt eval time =     845.20 ms /   171 tokens (    4.94 ms per token,   202.32 tokens per second)\r\n"
        + "common_perf_print:        eval time =    1203.55 ms /    41 runs   (   29.35 ms per token,    34.07 tokens per second)\r\n"
        + "common_perf_print:       total time =    2101.42 ms /   212 tokens\r\n"
        + "common_perf_print: unaccounted time =      40.33 ms /   1.9 %      (total - sampling - prompt eval - eval) / (total)\r\n"
        + "common_perf_print:    graphs reused =         40\r\n"
        + "llama_memory_breakdown_print: | memory breakdown [MiB] | total   free    self   model   context   compute    unaccounted |\r\n"
        + "Message privé de Camille Martin sans fin de ligne";

    private static Task<RelaisGenerationMeasure> Measure(string text) =>
        RelaisLocalModel.MeasureAsync(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text)), Encoding.UTF8));

    internal static async Task RunAsync(string root)
    {
        // Only numbers can come out of stderr: the measure type has no text field.
        Require(typeof(RelaisGenerationMeasure).GetProperties().All(p => p.PropertyType == typeof(double) || p.PropertyType == typeof(int)), "A measure must carry numbers only.");
        var measure = await Measure(Sample);
        Require(measure == new RelaisGenerationMeasure(1532.1, 171, 845.2, 41, 1203.55, 0, 0), "Measure lines misread: " + measure);
        // The other layout of the same lines (llama_perf_context_print), Linux line ends, and the NaN of an empty prompt on Windows and elsewhere.
        var other = await Measure("llama_perf_context_print:        load time =      80.00 ms\n"
            + "llama_perf_context_print: prompt eval time =       0.00 ms /     0 tokens (-nan(ind) ms per token, -nan(ind) tokens per second)\n"
            + "llama_perf_context_print:        eval time =     500.00 ms /    20 runs   (   25.00 ms per token,    40.00 tokens per second)\n");
        var unix = await Measure("common_perf_print: prompt eval time =       0.00 ms /     0 tokens (     nan ms per token,      inf tokens per second)\n");
        Require(other == new RelaisGenerationMeasure(80, 0, 0, 20, 500, 0, 0) && unix == new RelaisGenerationMeasure(0, 0, 0, 0, 0, 0, 0),
            "Alternative measure layouts misread: " + other + " " + unix);
        // Without measure lines every value stays at zero, without an error.
        Require(await Measure("main: prompt: 'Imprimante'\nerror: something\n") == new RelaisGenerationMeasure(0, 0, 0, 0, 0, 0, 0) && await Measure("") == new RelaisGenerationMeasure(0, 0, 0, 0, 0, 0, 0),
            "Missing measure lines must give zeros.");

        // The observer exists only inside the bench scope and only in its own asynchronous flow.
        var seen = new List<RelaisGenerationMeasure>();
        Require(!RelaisLocalModel.Observed, "No observer outside the bench.");
        // Another operation already running when the bench starts a question does not see its observer.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrent = Task.Run(async () => { await gate.Task; return RelaisLocalModel.Observed; });
        using (RelaisLocalModel.Observe(seen.Add))
        {
            RelaisLocalModel.Report(measure);
            Require(RelaisLocalModel.Observed && await Task.Run(() => RelaisLocalModel.Observed), "The observer must follow the calls of the observed question.");
            gate.SetResult();
            Require(!await concurrent, "A concurrent operation must not see the observer of the bench.");
        }
        Require(!RelaisLocalModel.Observed && seen.Single() == measure, "The observer must end with its scope.");

        if (OperatingSystem.IsWindows()) return; // The end-to-end engine below is a POSIX shell script.
        var pack = Path.Combine(root, "pack-measure");
        Directory.CreateDirectory(Path.Combine(pack, "bin")); Directory.CreateDirectory(Path.Combine(pack, "models"));
        var engine = RelaisModelCatalog.ExecutablePath(pack);
        await File.WriteAllTextAsync(Path.Combine(pack, "stderr.txt"), Sample);
        await File.WriteAllTextAsync(engine, "#!/bin/sh\ncat > /dev/null\ncat \"$(dirname \"$0\")/../stderr.txt\" >&2\nsleep 0.2\nprintf '{\"source\":\"\",\"quote\":\"\",\"answer\":\"\"}'\n");
        File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = RelaisModelCatalog.Get(RelaisModelCatalog.DefaultId);
        using (var weights = File.Create(Path.Combine(pack, "models", model.FileName))) weights.SetLength(model.Bytes);
        var local = new RelaisLocalModel(pack, model.Id);
        Require(local.Installed, "The fake engine and weights were not recognised.");
        var plain = await local.GenerateAsync("{}", default);
        var runs = new List<RelaisGenerationMeasure>();
        string observed;
        using (RelaisLocalModel.Observe(runs.Add)) observed = await local.GenerateAsync("{}", default);
        Require(plain == observed && plain == "{\"source\":\"\",\"quote\":\"\",\"answer\":\"\"}", "Observing must not change the answer of the engine.");
        Require(runs.Count == 1 && runs[0] with { FirstOutputMs = 0, TotalMs = 0 } == measure && runs[0].FirstOutputMs >= 150 && runs[0].TotalMs >= runs[0].FirstOutputMs,
            "One engine process gives one measure with its first output and total durations: " + string.Join(", ", runs));
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
