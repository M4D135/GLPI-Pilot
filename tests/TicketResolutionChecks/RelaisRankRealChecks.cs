using System.Diagnostics;
using GlpiPilot.Core;

/// <summary>Optional Windows qualification of fixed French pairs; it requires installed weights and never downloads them.</summary>
internal static class RelaisRankRealChecks
{
    internal static async Task RealAsync(string pack)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("L’essai réel de reclassement exige le moteur Windows.");
        if (!File.Exists(RelaisModelCatalog.ExecutablePath(pack)))
            throw new InvalidOperationException("Le moteur du pack doit être installé avant cet essai.");
        var ranking = RelaisModelCatalog.WeightsPath(pack, RelaisModelCatalog.Ranking)
            ?? throw new InvalidOperationException("Les poids du reclasseur BGE doivent être installés avant cet essai.");
        var meaning = RelaisModelCatalog.WeightsPath(pack, RelaisModelCatalog.Meaning)
            ?? throw new InvalidOperationException("Les poids de BGE-M3 doivent être installés pour vérifier leur refus comme reclasseur.");

        const string question = "Comment rétablir l’accès VPN après un changement de mot de passe ?";
        string[] passages =
        [
            "Après un changement de mot de passe, fermez le client VPN puis ouvrez-le à nouveau. Saisissez votre nouveau mot de passe et validez la double authentification pour rétablir l’accès.",
            "Le VPN permet d’accéder au réseau de l’entreprise depuis son domicile. Le service informatique distribue le client VPN sur les ordinateurs professionnels.",
            "Pour préparer une tarte aux pommes, étalez la pâte, ajoutez les fruits puis faites cuire au four."
        ];
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var diagnostics = Console.OpenStandardError();
        int starts = 0;
        async Task<RelaisLlamaWorker?> Start(string root, CancellationToken ct)
        {
            starts++;
            return await RelaisLlamaWorker.ForPackAsync(root, diagnostics, ct);
        }
        string ResidentState() => FormattableString.Invariant(
            $"starts={starts} stops={RelaisLocalModel.ResidentStops} running={RelaisLocalModel.ResidentRunning} amx={RelaisDecisionHardware.MatrixTiles}")
            + (RelaisLocalModel.ResidentFailure is { } failure ? " arret=" + failure : "");
        async Task<float[]> Rank(string step, IReadOnlyList<string> texts)
        {
            var watch = Stopwatch.StartNew();
            var scores = await RelaisLocalModel.RankAsync(pack, ranking, question, texts, limit.Token);
            var ms = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine(FormattableString.Invariant($"RANK_REAL step={step} pairs={texts.Count} elapsed_ms={ms:F1} ms_per_pair={ms / texts.Count:F1} {ResidentState()}"));
            if (scores is null || scores.Length != texts.Count || scores.Any(score => !float.IsFinite(score)))
                throw new InvalidDataException("Le reclasseur doit rendre un score fini par passage : " + (RelaisLocalModel.ResidentFailure ?? "classement absent ou incomplet"));
            return scores;
        }

        RelaisLocalModel.UseResident(Start);
        try
        {
            // The first measurement includes loading. Later measurements use the already loaded weights; neither is a speed gate.
            var first = await Rank("chargement", passages);
            Console.WriteLine(FormattableString.Invariant($"RANK_REAL_SCORES pertinent={first[0]:R} contexte={first[1]:R} hors_sujet={first[2]:R}"));
            Require(first[0] > first[1] && first[1] > first[2],
                "La procédure doit précéder le contexte VPN, qui doit précéder le passage hors sujet.");

            var repeated = await Rank("repetition", passages);
            Require(first.SequenceEqual(repeated), "Deux appels identiques doivent rendre les mêmes scores.");

            // Reading each pair alone also checks that no preceding passage remains in its context.
            for (int i = 0; i < passages.Length; i++)
            {
                var alone = await Rank("seul_" + i, [passages[i]]);
                Near(first[i], alone[0], "Le score du passage " + i + " doit être indépendant des autres passages.");
            }
            var reversed = await Rank("inverse", passages.Reverse().ToArray());
            for (int i = 0; i < passages.Length; i++)
                Near(first[i], reversed[passages.Length - 1 - i], "Inverser les passages doit seulement permuter leurs scores.");

            // A rejected set of weights must leave this worker alive; restarting it would hide a failure in the native slot.
            var wrong = await RelaisLocalModel.RankAsync(pack, meaning, question, passages, limit.Token);
            Console.WriteLine("RANK_REAL step=refus_vecteurs " + ResidentState());
            Require(wrong is null, "BGE-M3 calcule des vecteurs et doit être refusé comme reclasseur.");
            var afterRefusal = await Rank("apres_refus", passages);
            for (int i = 0; i < passages.Length; i++)
                Near(first[i], afterRefusal[i], "Le reclasseur doit encore servir la demande suivant le refus des poids BGE-M3.");
            Require(starts == 1 && RelaisLocalModel.ResidentStops == 0 && RelaisLocalModel.ResidentRunning,
                "Le même moteur résident doit servir tous les classements, y compris après le refus. " + ResidentState());
            Console.WriteLine("PASS reclassement réel · pertinence française, déterminisme, indépendance des paires et refus des poids de vecteurs sans arrêt du moteur.");
        }
        finally { RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync); }
    }

    private static void Near(float expected, float actual, string why) => Require(Math.Abs(expected - actual) <= 1e-4f, why);
    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}
