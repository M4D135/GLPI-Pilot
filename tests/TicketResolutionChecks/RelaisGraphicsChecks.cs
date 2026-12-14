using GlpiPilot.Core;

/// <summary>Which engine answers when the pack holds the Vulkan library, with fake engines on every platform.</summary>
internal static class RelaisGraphicsChecks
{
    internal static async Task RunAsync(string root)
    {
        static bool Cores(string line) { var evidence = new RelaisGraphicsRuntime.Evidence(); evidence.Read(line); return evidence.MatrixCores; }
        const string chip = "ggml_vulkan: 0 = Intel(R) Graphics (Intel Corporation) | uma: 1 | fp16: 1 | int dot: 1 | matrix cores: ";
        Require(Cores(chip + "KHR_coopmat\n") && Cores(chip + "NV_coopmat2") && !Cores(chip + "none\n") && !Cores("ggml_vulkan: Found 1 Vulkan devices:\n")
            && !Cores(chip.Replace(" 0 = ", " 1 = ") + "KHR_coopmat\n"), "unités matricielles lues dans la ligne du premier périphérique seulement");

        using var profile = AppPaths.EnterSimulation(Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-" + Guid.NewGuid().ToString("N")));
        var pack = Path.Combine(root, "pack-puce");
        foreach (var folder in new[] { "bin", "models", "graphics" }) Directory.CreateDirectory(Path.Combine(pack, folder));
        await File.WriteAllTextAsync(RelaisModelCatalog.ExecutablePath(pack), "");
        var model = RelaisModelCatalog.Get(RelaisModelCatalog.DefaultId);
        RelaisModelChecks.WriteWeights(Path.Combine(pack, "models", model.FileName), model);
        var local = new RelaisLocalModel(pack, model.Id);
        int onChip = 0, onProcessor = 0;
        void Use(string mode)
        {
            onChip = onProcessor = 0;
            RelaisLocalModel.UseResident((_, ct) => { onProcessor++; return RelaisLlamaChecks.Fake("works", ct); },
                (_, ct) => { onChip++; return mode == "absent" ? throw new IOException("démarrage refusé") : RelaisLlamaChecks.Fake(mode, ct); });
        }
        async Task<bool> Answers() => (await local.GenerateAsync("{\"question\":\"Aster\"}", default)).Contains("resident 40", StringComparison.Ordinal);
        try
        {
            Use("works");
            Require(await Answers() && onChip == 0 && onProcessor == 1, "sans la bibliothèque, le processeur seul");
            await File.WriteAllTextAsync(Path.Combine(RelaisGraphicsRuntime.Folder(pack), RelaisGraphicsRuntime.Library), "");
            Require(await Answers() && onChip == 1 && onProcessor == 1 && RelaisLocalModel.ResidentOnChip && await Answers() && onChip == 1, "avec elle, la puce, sans nouveau démarrage");

            // The same request is answered by the processor, then the chip is left alone until its delay ends, three times at most.
            Use("exits");
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);
            Require(await Answers() && onChip == 1 && onProcessor == 1 && RelaisLocalModel.ResidentStops == 0 && RelaisGraphicsRuntime.Cause.Length > 0
                && await Answers() && onChip == 1 && onProcessor == 1, "un arrêt de la puce laisse le processeur répondre, sans l’essayer de nouveau aussitôt");
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("exits");
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.Zero;
            for (int i = 0; i < 5; i++) Require(await Answers(), "réponse du processeur après un arrêt de la puce");
            Require(onChip == RelaisGraphicsRuntime.FailureLimit, $"trois essais au plus : {onChip}");
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);

            // A chip that cannot start is not tried again; a new choice forgets it.
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("absent");
            Require(await Answers() && await Answers() && onChip == 1 && onProcessor == 1, "une puce qui ne démarre pas n’est essayée qu’une fois");

            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Never, default);
            Use("works");
            Require(RelaisGraphicsRuntime.Use == RelaisGraphicsRuntime.Never && await Answers() && onChip == 0 && onProcessor == 1, "jamais : le processeur seul");
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Always, default);
            Require(RelaisGraphicsRuntime.Use == RelaisGraphicsRuntime.Always && await Answers() && onChip == 1, "toujours : la puce à la demande suivante");

            // A text begun by the chip is not continued by the processor: it comes once, whole.
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("breaks");
            var shown = new List<string>();
            var text = await local.WriteAsync(new RelaisWriting("consigne", null, 64), "Aster", default, shown.Add);
            Require(onChip == 1 && onProcessor == 1 && !text.Contains("perdu", StringComparison.Ordinal) && text.Contains("Aster", StringComparison.Ordinal)
                && shown is ["Début perdu"], "texte repris en entier par le processeur : " + string.Join(" | ", shown));
        }
        finally
        {
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync);
            if (Directory.Exists(AppPaths.DataRoot)) Directory.Delete(AppPaths.DataRoot, recursive: true);
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("Puce graphique : " + message); }
}
