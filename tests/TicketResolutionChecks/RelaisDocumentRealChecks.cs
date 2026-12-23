using System.Diagnostics;
using GlpiPilot.Core;

/// <summary>Optional Windows qualification with installed, verified weights; ordinary checks never download or call a model.</summary>
internal static class RelaisDocumentRealChecks
{
    internal static async Task RealAsync(string pack, string modelId)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("L’essai documentaire réel exige le moteur Windows.");
        var local = new RelaisLocalModel(pack, modelId);
        if (!local.Installed || RelaisModelCatalog.WeightsPath(pack, RelaisModelCatalog.Meaning) is null)
            throw new InvalidOperationException("Les poids vérifiés du modèle et de BGE doivent être installés avant cet essai.");
        var folder = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Documents-Real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct = limit.Token;
        try
        {
            var source = Path.Combine(folder, "procedure-acces.md");
            await File.WriteAllTextAsync(source,
                "Pour rétablir l’accès VPN après un changement de mot de passe, fermez le client VPN puis ouvrez-le à nouveau.\n"
                + "Saisissez le nouveau mot de passe et validez la double authentification.", ct);
            var other = Path.Combine(folder, "entretien-imprimante.txt");
            await File.WriteAllTextAsync(other,
                "Quand l’imprimante laisse des traces sur le papier, retirez la cartouche et nettoyez le rouleau avec un chiffon sec.\n"
                + "Remplacez la cartouche si les traces persistent.", ct);
            var store = new RelaisDocumentStore(Path.Combine(folder, "Documents", RelaisDocumentStore.FileName));
            var imported = (await store.ImportAsync(source, ct)).Item;
            var distractor = (await store.ImportAsync(other, ct)).Item;
            var passages = await store.PassagesAsync(imported.Id, ct);
            var unwanted = await store.PassagesAsync(distractor.Id, ct);
            Require(passages.Count == 1 && unwanted.Count == 1, "Les deux fichiers d’essai doivent avoir un passage chacun.");

            var watch = Stopwatch.StartNew();
            var written = new List<string>();
            string analysis = "";
            try
            {
                // As the application reads one batch: twice at most, each within the generation limit of the model.
                analysis = await RelaisRagPreparation.AnalyzeAsync(imported.Name, passages, async (writing, prompt) =>
                {
                    using var analysisLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    analysisLimit.CancelAfter(RelaisModelCatalog.Language(modelId).GenerationLimit);
                    written.Add(await local.WriteAsync(writing, prompt, analysisLimit.Token));
                    return written[^1];
                });
            }
            finally
            {
                // This JSON comes only from the fixed fixture above, never from a user document.
                if (analysis.Length == 0 || written.Count > 1) Console.WriteLine("RAG_REAL_FIXTURE_ANALYSIS " + string.Join(" ‖ ", written.Select(raw => RelaisVectors.Cut(raw, 1200))));
            }
            var analysisMs = watch.Elapsed.TotalMilliseconds;
            int notes = analysis.Split("Extrait : « ", StringSplitOptions.None).Length - 1;
            Require(notes > 0, "Le modèle réel doit relever au moins une information accompagnée d’un extrait exact.");
            await store.AnalysisAsync(imported.Id, imported.ContentHash, modelId, analysis, ct);

            const string question = "Depuis que j’ai modifié mon mot de passe, la connexion au réseau du bureau depuis chez moi est bloquée. Quelle procédure appliquer ?";
            string[] texts = [passages[0].Text, unwanted[0].Text, question];
            watch.Restart();
            var vectors = await RelaisLocalModel.VectorsAsync(pack, texts, ct);
            var vectorsMs = watch.Elapsed.TotalMilliseconds;
            Require(vectors is { Length: 3 } && vectors.All(v => v.Length > 0 && v.Length == vectors[0].Length && v.Any(b => b != 0)),
                "BGE doit rendre trois vecteurs non vides et de même dimension.");
            var ready = vectors ?? throw new InvalidOperationException("BGE n’a rendu aucun vecteur.");
            await store.SaveVectorsAsync(imported.Id, imported.ContentHash, RelaisVectors.Model,
                [new(passages[0].Id, passages[0].ContentHash, ready[0])], ct);
            await store.SaveVectorsAsync(distractor.Id, distractor.ContentHash, RelaisVectors.Model,
                [new(unwanted[0].Id, unwanted[0].ContentHash, ready[1])], ct);
            await store.IndexStateAsync(imported.Id, imported.ContentHash, "ready", "BGE réel : un passage sur un", ct);
            await store.IndexStateAsync(distractor.Id, distractor.ContentHash, "ready", "BGE réel : un passage sur un", ct);

            double right = RelaisVectors.Cosine(ready[2], ready[0]), wrong = RelaisVectors.Cosine(ready[2], ready[1]);
            Console.WriteLine(FormattableString.Invariant($"RAG_REAL model={modelId} analysis_ms={analysisMs:F0} verified_notes={notes} vectors_ms={vectorsMs:F0} vectors=3 dimensions={ready[0].Length} expected_similarity={right:F4} distractor_similarity={wrong:F4}"));
            Require(right > wrong, "La paraphrase doit être plus proche du passage sur l’accès distant que du passage sur l’imprimante.");
            var recall = new RelaisDocumentRecall(store);
            var found = await recall.SearchAsync(question, ready[2], ct);
            Require(found.Count > 0 && found[0].Source.DocumentId == imported.Id && found[0].Closeness is not null,
                "Le parcours documentaire doit retrouver le bon document avec son vecteur BGE réel.");
            Require(await recall.CurrentAsync([found[0].Source], ct) && passages[0].Text.Contains(found[0].Source.Excerpt, StringComparison.Ordinal),
                "Le résultat doit conserver un passage original actuel et vérifiable.");
            Require((await store.GetAsync(imported.Id, ct)) is { AnalysisState: "ready", AnalyzedPassages: 1, IndexState: "ready", EmbeddedPassages: 1 },
                "La préparation réellement terminée doit être conservée dans la bibliothèque.");
            Console.WriteLine("PASS RAG réel · import local, analyse LLM citée, BGE, paraphrase et passage original vérifié.");
        }
        finally
        {
            await RelaisLocalModel.UnloadAsync();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}
