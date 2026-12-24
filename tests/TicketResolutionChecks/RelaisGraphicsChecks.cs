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
        RelaisModelChecks.WriteWeights(Path.Combine(pack, "models", RelaisModelCatalog.Meaning.FileName), RelaisModelCatalog.Meaning);
        var rank = Path.Combine(pack, "models", "classement.gguf");
        await File.WriteAllBytesAsync(rank, []);
        var local = new RelaisLocalModel(pack, model.Id);
        int onChip = 0, onProcessor = 0;
        void Use(string mode, string processor = "works")
        {
            onChip = onProcessor = 0;
            RelaisLocalModel.UseResident((_, ct) => { onProcessor++; return RelaisLlamaChecks.Fake(processor, ct); },
                (_, ct) => { onChip++; return mode == "absent" ? throw new IOException("démarrage refusé") : mode == "slow" ? throw new RelaisSlowChipException(new IOException("démarrage refusé")) : RelaisLlamaChecks.Fake(mode, ct); });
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
            foreach (int expected in new[] { 1, 2, 3, 3, 3 })
                Require(await Answers() && onChip == expected, $"réponse du processeur après {expected} démarrages de la puce : {onChip}");
            Require(onChip == RelaisGraphicsRuntime.FailureLimit, $"trois essais au plus : {onChip}");

            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("allocation");
            for (int attempt = 1; attempt <= RelaisGraphicsRuntime.FailureLimit; attempt++)
                Require(await Answers() && onChip == attempt && onProcessor == attempt, "Le processeur reprend chaque refus mémoire.");
            Require(RelaisGraphicsRuntime.Cause == RelaisGraphicsRuntime.Short(true, 0, 0) && RelaisGraphicsRuntime.Short(true, 19L << 30, 25L << 29)
                == "Mémoire insuffisante pour le modèle sur la puce graphique : 19 Gio nécessaires, 12,5 Gio libres. Fermez des applications.", "la mémoire qui manque est dite : " + RelaisGraphicsRuntime.Cause);
            Use("graphics");
            Require(await Answers() && onChip == 1 && onProcessor == 0, "Trois refus mémoire ne désactivent pas la puce.");

            // A chip that cannot start is not tried again; a new choice forgets it.
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.Zero;
            Use("absent");
            Require(await Answers() && await Answers() && onChip == 1 && onProcessor == 1, "une puce qui ne démarre pas n’est essayée qu’une fois");
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("slow");
            Require(await Answers() && RelaisGraphicsRuntime.Cause == RelaisGraphicsRuntime.SlowChip, "une puce trop lente est écartée pour cette raison, pas pour une panne : " + RelaisGraphicsRuntime.Cause);

            RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Never, default);
            Use("works");
            Require(RelaisGraphicsRuntime.Use == RelaisGraphicsRuntime.Never && await Answers() && onChip == 0 && onProcessor == 1, "jamais : le processeur seul");
            var writing = new RelaisWriting("consigne", null, 64);
            var processorOnly = await local.WriteAsync(writing, "Aster", default);
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Always, default);
            Require(RelaisGraphicsRuntime.Use == RelaisGraphicsRuntime.Always && await Answers() && onChip == 1, "toujours : la puce à la demande suivante");

            // A text begun by the chip is not continued by the processor: it comes once, whole.
            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            Use("breaks");
            var shown = new List<string>();
            var text = await local.WriteAsync(writing, "Aster", default, shown.Add);
            Require(onChip == 1 && onProcessor == 1 && !text.Contains("perdu", StringComparison.Ordinal) && text.Contains("Aster", StringComparison.Ordinal)
                && text == processorOnly && shown is ["Début perdu"], "texte repris en entier par le processeur : " + string.Join(" | ", shown));

            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.Zero;
            Use("exits");
            Require(await Answers() && await Answers() && onChip == 2, "deux arrêts avant la reprise");
            Use("graphics");
            Require(await Answers() && onChip == 1 && RelaisGraphicsRuntime.Cause.Length == 0, "une rédaction graphique réussie efface les arrêts");
            Use("fails-writing");
            foreach (int expected in new[] { 1, 2, 3, 3 })
            {
                Require(await RelaisLocalModel.VectorsAsync(pack, ["test"], default) is [[4, _, 7]], "vecteur sur le processeur");
                Require(await Answers() && onChip == expected, "les vecteurs ne rétablissent pas la rédaction graphique");
            }

            foreach (bool vectors in new[] { true, false })
            {
                async Task<bool> Read() => vectors
                    ? await RelaisLocalModel.VectorsAsync(pack, ["test"], default) is [[4, _, 7]]
                    : await RelaisLocalModel.RankAsync(pack, rank, "Question", ["Passage"], default) is [.5f];
                await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
                RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);
                Use("allocation", "processor");
                Require(await Read() && await Read() && onChip == 1 && onProcessor == 1, "allocation graphique refusée, reprise sur le processeur");
                await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
                Use("allocation", "allocation");
                Require(!await Read() && onChip == 1 && onProcessor == 1, "un seul essai sur le processeur");
                await RelaisLocalModel.UnloadAsync();
                Require(!await Read() && onProcessor == 1, "le délai survit au déchargement");
                await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
                RelaisGraphicsRuntime.RetryDelay = TimeSpan.Zero;
                Use("allocation", "allocation");
                Require(!await Read(), "allocation temporairement impossible");
                await RelaisLocalModel.UnloadAsync();
                Require(!await Read() && onProcessor == 2 && onChip == 2, "les allocations sont retentées après le délai");
                await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Never, default);
                Use("absent", "recovers");
                Require(!await Read() && await Read() && onProcessor == 1 && onChip == 0, "reprise après le délai sans décharger le résident");
            }

            await RelaisGraphicsRuntime.SelectAsync(RelaisGraphicsRuntime.Automatic, default);
            RelaisGraphicsRuntime.RetryDelay = TimeSpan.FromMinutes(10);
            bool processorStarted = false;
            RelaisLocalModel.UseResident(async (_, ct) => { processorStarted = true; await Task.Delay(750, ct); return null; },
                async (_, ct) => { await Task.Delay(750, ct); throw new IOException(); });
            try
            {
                await RelaisLocalModel.AskResidentAsync(pack, new("test", "", "", null, null, null, 1, 1, 1, 1, 1), TimeSpan.FromSeconds(1), default);
                throw new InvalidOperationException("La reprise a dépassé le délai de la demande.");
            }
            catch (TimeoutException) { Require(processorStarted, "le processeur reçoit le temps restant"); }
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
