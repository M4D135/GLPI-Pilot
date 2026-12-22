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
        // Lines copied from the real engine on a Windows runner (2026-12-02): each carries an elapsed-time and level prefix.
        const string windows = "0.01.279.874 I generate: n_ctx = 512, n_batch = 2048, n_predict = 8, n_keep = 0\r\n"
            + "0.01.969.366 I common_perf_print:        load time =     409.78 ms\r\n"
            + "0.01.969.369 I common_perf_print: prompt eval time =     409.23 ms /    23 tokens (   17.79 ms per token,    56.20 tokens per second)\r\n"
            + "0.01.969.371 I common_perf_print:        eval time =     277.18 ms /     6 runs   (   46.20 ms per token,    21.65 tokens per second)\r\n"
            + "0.01.969.372 I common_perf_print:       total time =     689.91 ms /    29 tokens\r\n"
            + "0.02.000.000 I texte de la demande common_perf_print:        load time =       1.00 ms\r\n";
        var real = await RelaisLocalModel.MeasureAsync(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(windows))));
        Require(real.LoadMs == 409.78 && real.PromptTokens == 23 && real.PromptMs == 409.23 && real.GeneratedTokens == 6 && real.GenerationMs == 277.18,
            "Les lignes de mesure préfixées du moteur Windows ne sont pas lues.");
        // llama-completion restarts its clock once the model is loaded: its load time ends with the prompt read, 409.78 ms against
        // 409.23 ms above. What a short process pays to load is the rest of its run, never negative, zero without measure lines.
        Require(RelaisLocalModel.ShortProcessLoad(real, 2000) == 1313.6 && RelaisLocalModel.ShortProcessLoad(real, 600) == 0
            && RelaisLocalModel.ShortProcessLoad(new(1532.1, 0, 0, 0, 0, 0, 0), 2000) == 0,
            "The load of a short process must be its run besides the prompt read and the generation.");
        // Only numbers and flags can come out of stderr: the measure type has no text field.
        Require(typeof(RelaisGenerationMeasure).GetProperties().All(p => p.PropertyType == typeof(double) || p.PropertyType == typeof(double?) || p.PropertyType == typeof(int) || p.PropertyType == typeof(long) || p.PropertyType == typeof(bool)),
            "A measure must carry numbers and flags only.");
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
        RelaisModelChecks.WriteWeights(Path.Combine(pack, "models", model.FileName), model);
        var local = new RelaisLocalModel(pack, model.Id);
        Require(local.Installed, "The fake engine and weights were not recognised.");
        var plain = await local.GenerateAsync("{}", default);
        var runs = new List<RelaisGenerationMeasure>();
        string observed;
        using (RelaisLocalModel.Observe(runs.Add)) observed = await local.GenerateAsync("{}", default);
        Require(plain == observed && plain == "{\"source\":\"\",\"quote\":\"\",\"answer\":\"\"}", "Observing must not change the answer of the engine.");
        // The short process loads the model for each generation: its measure says so, and that no resident engine answered.
        Require(runs.Count == 1 && runs[0] with { LoadMs = measure.LoadMs, FirstOutputMs = 0, TotalMs = 0, Loaded = false, PeakMemoryBytes = 0 } == measure && runs[0].FirstOutputMs >= 150
            && runs[0].TotalMs >= runs[0].FirstOutputMs && Math.Abs(runs[0].LoadMs - RelaisLocalModel.ShortProcessLoad(measure, runs[0].TotalMs)) <= 0.1
            && runs[0].Loaded && !runs[0].Resident, "One engine process gives one measure with its first output and total durations: " + string.Join(", ", runs));
    }

    // The trial setting of the bench: strict bounds, today's command line without it, and a scope limited to the observed question.
    internal static async Task TuningAsync(string root)
    {
        static string N(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(RelaisEngineTuning.ThreadsFor(8, true) == 4 && RelaisEngineTuning.ThreadsFor(2, true) == 1 && RelaisEngineTuning.ThreadsFor(24, true) == 6
            && RelaisEngineTuning.ThreadsFor(8, false) == 7 && RelaisEngineTuning.ThreadsFor(1, false) == 1 && RelaisEngineTuning.ThreadsFor(16, false) == 8,
            "A processor without shared cores must use them all but one, and any other one thread per core.");
        var threads = N(RelaisEngineTuning.ThreadsFor(Environment.ProcessorCount, RelaisDecisionHardware.SharedCores()));
        // The exact list of the engine before this setting existed.
        string[] before = ["-m", "poids.gguf", "--offline", "--conversation", "--single-turn", "--simple-io", "--no-display-prompt", "--no-escape", "--no-warmup",
            "-c", "4096", "-b", "256", "-ub", "128", "-n", "384", "--temp", "0", "-ngl", "0", "-t", threads, "-sys", "consigne", "-f", "/dev/stdin"];
        Require(RelaisLocalModel.EngineArguments("poids.gguf", 384, false, "consigne", "/dev/stdin", null, tiles: false).SequenceEqual(before)
            && RelaisLocalModel.EngineArguments("poids.gguf", 384, true, "consigne", "/dev/stdin", null)[20] == "auto",
            "Without a trial setting the engine command line must not change.");
        // A processor with matrix tiles: the engine must not take the buffers that end it with an error when the weights are released.
        Require(RelaisLocalModel.EngineArguments("poids.gguf", 384, false, "consigne", "/dev/stdin", null, tiles: true).SequenceEqual([.. before, "--no-repack"])
            && RelaisLocalModel.EngineArguments("poids.gguf", 384, false, "consigne", "/dev/stdin", null).Contains("--no-repack") == RelaisDecisionHardware.MatrixTiles
            && RelaisHarnessServer.Arguments("poids.gguf", 5151, 4, tiles: true).SequenceEqual([.. RelaisHarnessServer.Arguments("poids.gguf", 5151, 4, tiles: false), "--no-repack"])
            && RelaisHarnessServer.Arguments("poids.gguf", 5151, 4).Contains("--no-repack") == RelaisDecisionHardware.MatrixTiles,
            "Only a processor with matrix tiles starts the engines without the extra weight buffers.");
        Require(RelaisEngineTuning.Current == new RelaisEngineTuning(int.Parse(threads, System.Globalization.CultureInfo.InvariantCulture), int.Parse(threads, System.Globalization.CultureInfo.InvariantCulture), 256, 128)
            && RelaisEngineTuning.Create(null, null, null, null) == RelaisEngineTuning.Current, "Empty fields must give today's values.");
        Require(RelaisEngineTuning.Create(8, null, null, null) == new RelaisEngineTuning(8, 8, 256, 128) && RelaisEngineTuning.Create(null, null, 64, null) == RelaisEngineTuning.Current with { Batch = 64, MicroBatch = 64 }
            && RelaisEngineTuning.Create(1, 64, 4096, 4096) == new RelaisEngineTuning(1, 64, 4096, 4096) && RelaisEngineTuning.Create(4, 2, 512, 256).ToString() == "-t 4 -tb 2 -b 512 -ub 256",
            "A trial setting keeps -tb on -t and -ub within -b when they are empty.");
        foreach (var (t, tb, b, ub, flag) in new (int?, int?, int?, int?, string)[] { (0, null, null, null, "-t"), (65, null, null, null, "-t"), (null, 0, null, null, "-tb"),
            (null, 65, null, null, "-tb"), (null, null, 31, null, "-b"), (null, null, 4097, null, "-b"), (null, null, null, 16, "-ub"), (null, null, 256, 512, "-ub") })
        {
            try { RelaisEngineTuning.Create(t, tb, b, ub); throw new InvalidOperationException("Out-of-bounds setting accepted: " + flag); }
            catch (InvalidDataException error) when (error.Message.StartsWith("Réglage du moteur : " + flag + " ", StringComparison.Ordinal)) { }
        }
        var trial = RelaisEngineTuning.Create(4, 2, 512, 256);
        var tuned = RelaisLocalModel.EngineArguments("poids.gguf", 384, false, "consigne", "/dev/stdin", trial, tiles: false);
        Require(tuned.SequenceEqual(before.Take(12).Concat(["512", "-ub", "256"]).Concat(before.Skip(15).Take(7)).Concat(["4", "-tb", "2"]).Concat(before.Skip(23))),
            "A trial setting changes the four numbers only: " + string.Join(" ", tuned));

        Require(RelaisLocalModel.Tuning is null, "No trial setting outside the bench.");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrent = Task.Run(async () => { await gate.Task; return RelaisLocalModel.Tuning; });
        using (RelaisLocalModel.Tune(trial))
        {
            Require(RelaisLocalModel.Tuning == trial && await Task.Run(() => RelaisLocalModel.Tuning) == trial, "The trial setting must follow the observed question.");
            gate.SetResult();
            Require(await concurrent is null, "A concurrent request must keep today's setting.");
        }
        Require(RelaisLocalModel.Tuning is null, "The trial setting must end with its scope.");

        if (OperatingSystem.IsWindows()) return; // The end-to-end engine below is a POSIX shell script.
        var pack = Path.Combine(root, "pack-tuning");
        Directory.CreateDirectory(Path.Combine(pack, "bin")); Directory.CreateDirectory(Path.Combine(pack, "models"));
        var engine = RelaisModelCatalog.ExecutablePath(pack);
        var log = Path.Combine(pack, "arguments.txt");
        await File.WriteAllTextAsync(engine, "#!/bin/sh\ncat > /dev/null\nprintf '%s\\n' \"$@\" > \"" + log + "\"\nprintf '{\"source\":\"\",\"quote\":\"\",\"answer\":\"\"}'\n");
        File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = RelaisModelCatalog.Get(RelaisModelCatalog.DefaultId);
        RelaisModelChecks.WriteWeights(Path.Combine(pack, "models", model.FileName), model);
        var local = new RelaisLocalModel(pack, model.Id);
        async Task<string[]> Launched() { await local.GenerateAsync("{}", default); return await File.ReadAllLinesAsync(log); }
        string Value(string[] arguments, string flag) => Array.IndexOf(arguments, flag) is var at and >= 0 ? arguments[at + 1] : "absent";
        var plain = await Launched();
        string[] trialRun;
        using (RelaisLocalModel.Tune(trial)) trialRun = await Launched();
        var after = await Launched();
        Require(Value(plain, "-t") == threads && Value(plain, "-tb") == "absent" && Value(plain, "-b") == "256" && Value(plain, "-ub") == "128" && after.SequenceEqual(plain)
            && Value(trialRun, "-t") == "4" && Value(trialRun, "-tb") == "2" && Value(trialRun, "-b") == "512" && Value(trialRun, "-ub") == "256" && trialRun.Length == plain.Length + 2,
            "The engine must receive the trial setting during its scope only: " + string.Join(" ", trialRun));
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
