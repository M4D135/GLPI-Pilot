using System.Globalization;
using System.Text;
using GlpiPilot.Core;

internal static class RelaisHarnessEngineDiagnosticsChecks
{
    private const string Prompt = "0.10.898.442 I slot print_timing: id  0 | task 65 | prompt eval time =     423.40 ms /    16 tokens (   26.46 ms per token,    37.79 tokens per second)";
    private const string Cache = "0.07.484.715 I slot update_slots: id  0 | task 65 | cached n_tokens = 128, memory_seq_rm [128, end)";

    internal static async Task RunAsync()
    {
        Require(RelaisHarnessEngineDiagnostics.Capture() is null, "The engine must not be observed outside the fixture scope.");
        Require(typeof(RelaisHarnessEngineMeasure).GetProperties().All(p => p.PropertyType == typeof(int) || p.PropertyType == typeof(double)
            || p.PropertyType == typeof(RelaisHarnessEnginePhase)), "No text may leave the engine diagnostic parser.");
        var normal = RelaisHarnessServer.Arguments("fixture.gguf", 1234, 2);
        var diagnostic = RelaisHarnessServer.Arguments("fixture.gguf", 1234, 2, diagnostics: true);
        Require(!normal.Contains("-lv") && !normal.Contains("--verbose") && !diagnostic.Contains("--verbose"), "Ordinary requests must not enable engine traces.");
        int verbosity = diagnostic.IndexOf("-lv");
        Require(verbosity >= 0 && diagnostic.ElementAtOrDefault(verbosity + 1) == "4", "The fixture needs trace 4, never debug 5.");
        diagnostic.RemoveRange(verbosity, 2);
        Require(diagnostic.SequenceEqual(normal), "Numeric observation must not change any inference argument.");

        const string sample = Prompt + "\r\n"
            + "0.10.898.446 I slot print_timing: id  0 | task 65 |        eval time =    2598.59 ms /    63 tokens (   41.91 ms per token,    23.86 tokens per second)\r\n"
            + "0.10.898.482 I slot print_timing: id  0 | task 65 |       total time =    3021.99 ms /    79 tokens\n"
            + "0.08.000.000 I slot print_timing: id  0 | task 65 | prompt processing, n_tokens =    512, progress = 0.75, t =   3.40 s / 150.59 tokens per second\n"
            + "0.14.000.000 I slot print_timing: id  0 | task 65 | n_gen =    123, tg =  23.86 t/s, tg_3s =  24.00 t/s\n"
            + Cache + "\n"
            + "slot update_slots: id  0 | task 65 | cached n_tokens = 640, memory_seq_rm [640, end)\n"
            + "I slot update_slots: id  0 | task 66 | cached n_tokens = 200, memory_seq_rm [200, end)\n"
            + "I slot  prompt_save: id  0 | task -1 | prompt cache save took 12.34 ms\n"
            + "I srv          load: slot 0: prompt cache restore took 23.45 ms\n"
            + "I srv  update_promp: prompt cache update took 40.12 ms";
        var seen = new List<RelaisHarnessEngineMeasure>();
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using (RelaisHarnessEngineDiagnostics.Observe(seen.Add))
            {
                using var input = new Fragments(sample, 7);
                await RelaisHarnessEngineDiagnostics.Capture()!.DrainAsync(input);
                Require(input.CompletelyRead && !input.Closed, "The observer must drain its caller's stream without owning it.");
            }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
        Require(seen.Count == 10 && seen.Select(x => x.Phase).Distinct().Count() == 9, "Every b12921 numeric phase must be read exactly once, with separate tasks.");
        Require(seen.All(x => x.Instance > 0) && seen.Select(x => x.Instance).Distinct().Count() == 1,
            "All measurements from one capture must identify the same engine instance.");
        var prompt = seen.Single(x => x.Phase == RelaisHarnessEnginePhase.Prompt);
        Require(prompt is { Slot: 0, Task: 65, Tokens: 16, Milliseconds: 423.40, TokensPerSecond: 37.79, Progress: 0 }, "Prefill values must remain invariant under French formatting.");
        Require(seen.Single(x => x.Phase == RelaisHarnessEnginePhase.Generate) is { Tokens: 63, Milliseconds: 2598.59, TokensPerSecond: 23.86 }, "Server generation counts tokens, not CLI runs.");
        Require(seen.Single(x => x.Phase == RelaisHarnessEnginePhase.Total) is { Tokens: 79, Milliseconds: 3021.99 }, "Total is its own final measurement.");
        Require(seen.Single(x => x.Phase == RelaisHarnessEnginePhase.PromptProgress) is { Tokens: 512, Milliseconds: 3400, Progress: 0.75 }, "Prefill progress converts seconds to milliseconds.");
        Require(seen.Single(x => x.Phase == RelaisHarnessEnginePhase.GenerationProgress) is { Tokens: 123, Milliseconds: 0, TokensPerSecond: 23.86 }, "Generation progress reports its actual count and global rate, without inventing a duration.");
        Require(seen.Where(x => x.Phase == RelaisHarnessEnginePhase.Cached).Select(x => x.Tokens).SequenceEqual([128, 200]), "Later prefill batches must never replace the cached-prefix count.");
        Require(seen.Single(x => x.Phase == RelaisHarnessEnginePhase.CacheSave) is { Task: -1, Milliseconds: 12.34 }
            && seen.Single(x => x.Phase == RelaisHarnessEnginePhase.CacheRestore) is { Slot: 0, Task: -1, Milliseconds: 23.45 }
            && seen.Single(x => x.Phase == RelaisHarnessEnginePhase.CacheUpdate) is { Slot: -1, Task: -1, Milliseconds: 40.12 }, "Cache measurements retain absent identifiers and do not add overlapping durations.");
        Require(seen.All(x => double.IsFinite(x.ElapsedMs) && x.ElapsedMs >= 0)
            && seen.Zip(seen.Skip(1)).All(x => x.First.ElapsedMs <= x.Second.ElapsedMs), "The capture clock must be monotonic.");

        await RejectPrivateAndMalformedAsync();
        await ScopesAsync();
        await BoundedCacheAsync();

        int callbacks = 0;
        using (RelaisHarnessEngineDiagnostics.Observe(_ => { callbacks++; throw new IOException("synthetic callback detail must never escape"); }))
        {
            using var input = new Fragments(Prompt + "\n" + Prompt + "\n", 1);
            await RelaisHarnessEngineDiagnostics.Capture()!.DrainAsync(input);
            Require(input.CompletelyRead && callbacks == 2, "A failing observer cannot interrupt draining the engine pipe.");
            using var failed = new BrokenPipe();
            await RelaisHarnessEngineDiagnostics.Capture()!.DrainAsync(failed);
        }
        Require(RelaisHarnessEngineDiagnostics.Capture() is null, "The fixture must leave no engine observer behind.");
    }

    private static async Task RejectPrivateAndMalformedAsync()
    {
        string text = "private synthetic user text " + Prompt + "\n"
            + Prompt + " secret-fixture-value\n"
            + "\u001b[32m" + Prompt + "\n"
            + Prompt.Replace(" I ", " T ", StringComparison.Ordinal) + "\n"
            + Prompt.Replace(" I ", " D ", StringComparison.Ordinal) + "\n"
            + Prompt.Replace("423.40", "NaN", StringComparison.Ordinal) + "\n"
            + Prompt.Replace("423.40", "-1.00", StringComparison.Ordinal) + "\n"
            + Prompt.Replace("task 65", "task 9999999999", StringComparison.Ordinal) + "\n"
            + Prompt.Replace("16 tokens", "9999999999 tokens", StringComparison.Ordinal) + "\n"
            + Prompt.Replace("tokens (", "runs (", StringComparison.Ordinal) + "\n"
            + "I slot print_timing: id 0 | task 1 | prompt processing, n_tokens = 5, progress = 1.01, t = 3.00 s / 1.00 tokens per second\n"
            + new string('x', 20_000) + '\r' + Prompt + "\n"
            + "é" + Prompt + "\n"
            + Prompt + "\r\n"
            + "I slot print_timing: id 0 | task 2 | prompt eval time = 3.00 ms";
        var seen = new List<RelaisHarnessEngineMeasure>();
        using (RelaisHarnessEngineDiagnostics.Observe(seen.Add))
        {
            using var input = new Fragments(text, 13);
            await RelaisHarnessEngineDiagnostics.Capture()!.DrainAsync(input);
            Require(input.CompletelyRead, "Rejected, large and unfinished lines must still be drained.");
        }
        Require(seen.Count == 1 && seen[0].Tokens == 16, "Only a complete, anchored, bounded numeric record may escape stderr.");
    }

    private static async Task ScopesAsync()
    {
        var outsideGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outside = Task.Run(async () => { await outsideGate.Task; return RelaisHarnessEngineDiagnostics.Capture(); });
        var outer = new List<RelaisHarnessEngineMeasure>();
        var inner = new List<RelaisHarnessEngineMeasure>();
        RelaisHarnessEngineDiagnostics late;
        var outerScope = RelaisHarnessEngineDiagnostics.Observe(outer.Add);
        try
        {
            outsideGate.SetResult();
            Require(await outside is null, "A fixture scope must not observe another pre-existing async flow.");
            await DrainOneAsync(RelaisHarnessEngineDiagnostics.Capture()!);
            using (RelaisHarnessEngineDiagnostics.Observe(inner.Add))
            {
                late = RelaisHarnessEngineDiagnostics.Capture()!;
                await DrainOneAsync(late);
            }
            await DrainOneAsync(late);
            await DrainOneAsync(RelaisHarnessEngineDiagnostics.Capture()!);
            Require(outer.Count == 2 && inner.Count == 1, "Nested scopes restore the parent and revoke already captured children.");
            Require(outer.Concat(inner).Select(x => x.Instance).Distinct().Count() == 3,
                "Restarted engines must remain distinct even when their task ids and clocks restart.");

            using var innerScope = RelaisHarnessEngineDiagnostics.Observe(inner.Add);
            var captured = RelaisHarnessEngineDiagnostics.Capture()!;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var inherited = Task.Run(async () => { await gate.Task; await DrainOneAsync(captured); return RelaisHarnessEngineDiagnostics.Capture(); });
            outerScope.Dispose();
            await DrainOneAsync(captured);
            innerScope.Dispose();
            gate.SetResult();
            Require(await inherited is null && RelaisHarnessEngineDiagnostics.Capture() is null && outer.Count == 2 && inner.Count == 2,
                "Out-of-order disposal must neither revive an outer scope nor deliver to an inherited disposed observer.");
        }
        finally { outerScope.Dispose(); }
    }

    private static async Task BoundedCacheAsync()
    {
        var text = new StringBuilder();
        for (int task = 0; task < 400; task++) text.Append(CultureInfo.InvariantCulture,
            $"I slot update_slots: id 0 | task {task} | cached n_tokens = 100, memory_seq_rm [100, end)\n");
        text.Append("I slot update_slots: id 0 | task 0 | cached n_tokens = 999, memory_seq_rm [999, end)\n");
        text.Append(Prompt).Append('\n');
        var seen = new List<RelaisHarnessEngineMeasure>();
        using (RelaisHarnessEngineDiagnostics.Observe(seen.Add))
        {
            using var input = new Fragments(text.ToString(), 31);
            await RelaisHarnessEngineDiagnostics.Capture()!.DrainAsync(input);
        }
        Require(seen.Count(x => x.Phase == RelaisHarnessEnginePhase.Cached) == 256
            && seen.Count(x => x.Task == 0) == 1 && seen[^1].Phase == RelaisHarnessEnginePhase.Prompt,
            "Cache tracking is bounded; saturation must not admit old duplicates or suppress other measurements.");
    }

    private static async Task DrainOneAsync(RelaisHarnessEngineDiagnostics capture)
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(Prompt + "\n"));
        await capture.DrainAsync(input);
        Require(input.Position == input.Length, "Revoked observations must still drain the process.");
    }

    private sealed class Fragments(string text, int fragment) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        internal bool Closed { get; private set; }
        internal bool CompletelyRead => Position == Length;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Require(buffer.Length <= 2048, "Pipe reads must remain bounded, even for long private lines.");
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, fragment)], cancellationToken);
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    private sealed class BrokenPipe() : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("synthetic pipe exception must never escape"));
    }

    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}
