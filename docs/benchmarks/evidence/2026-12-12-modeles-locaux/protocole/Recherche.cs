using System.Diagnostics;
using GlpiPilot.Core;
using System.Text.Json;

internal static class Recherche
{
    internal static async Task Run(string root, string output, bool recheckDense = false)
    {
        var original = GenerationSweep.Fixtures;
        var extra = new[]
        {
            ("vpn", "Comment rétablir l’accès VPN après un changement de mot de passe ?", "Après un changement de mot de passe, fermez le client VPN puis ouvrez-le à nouveau. Saisissez votre nouveau mot de passe et validez la double authentification pour rétablir l’accès.")
        };
        var pool = original.SelectMany(f => f.Sources.Select(k => (Id: f.Id + "-" + k.Key, Text: k.Value))).Concat(extra.Select(x => (Id: x.Item1, Text: x.Item3))).ToArray();
        var cases = original.Where(f => f.ExpectedSource.Length > 0).Select(f => (Id: f.Id, Question: f.Question, Expected: f.Id + "-" + f.ExpectedSource)).Concat(extra.Select(x => (Id: x.Item1, Question: x.Item2, Expected: x.Item1))).ToArray();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = cancellation.Token;
        var supplied = Path.GetFullPath(Path.Combine(root, "models", RelaisModelCatalog.Meaning.FileName));
        var selected = RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Meaning);
        if (!string.Equals(selected, supplied, StringComparison.Ordinal))
            throw new InvalidOperationException("L’encodeur choisi par le catalogue diffère de celui du dossier de mesure.");
        var ranking = RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) ?? throw new Exception("Fichier du reclasseur absent");
        List<object> results = new();
        var timer = Stopwatch.StartNew();
        var corpus = await RelaisLocalModel.VectorsAsync(root, pool.Select(p => p.Text).ToArray(), token) ?? throw new Exception("BGE indisponible : " + RelaisLocalModel.ResidentFailure);
        double indexMs = timer.Elapsed.TotalMilliseconds;
        async Task<(string Id, string Text, double Score)[]> Search(string question)
        {
            var query = await RelaisLocalModel.VectorsAsync(root, [question], token) ?? throw new Exception("Vecteur absent");
            return pool.Select((p, i) => (p.Id, p.Text, Score: RelaisVectors.Cosine(corpus[i], query[0])))
                .OrderByDescending(p => p.Score)
                .Take(10)
                .ToArray();
        }
        foreach (var entry in cases)
        {
            timer.Restart();
            var dense = await Search(entry.Question);
            double searchMs = timer.Elapsed.TotalMilliseconds;
            var scores = await RelaisLocalModel.RankAsync(root, ranking, entry.Question, dense.Select(p => p.Text).ToArray(), token)
                ?? throw new Exception("Reclassement absent : " + RelaisLocalModel.ResidentFailure);
            double combinedMs = timer.Elapsed.TotalMilliseconds;
            if (scores.Any(s => !float.IsFinite(s))) throw new Exception("Score invalide");
            var ranked = dense.Select((p, i) => (p.Id, Score: scores[i])).OrderByDescending(p => p.Score).ToArray();
            var rerankMs = combinedMs - searchMs;
            if (recheckDense)
            {
                // Rejouer la même recherche après le classement précédent, cette fois avec BGE seul.
                timer.Restart();
                dense = await Search(entry.Question);
                searchMs = timer.Elapsed.TotalMilliseconds;
            }
            results.Add(new
            {
                id = entry.Id,
                question = entry.Question,
                expected = entry.Expected,
                searchMs,
                rerankMs,
                combinedMs,
                before = dense.Select(p => new { p.Id, p.Score }),
                after = ranked.Select(p => new { p.Id, p.Score }),
                peakResidentBytes = RelaisLocalModel.ResidentPeakMemory
            });
        }
        var failure = RelaisLocalModel.ResidentFailure;
        await RelaisLocalModel.UnloadAsync();
        File.WriteAllText(output, JsonSerializer.Serialize(new { protocol = "macos-b13077-bge-rank/1", scope = "research: dense cosine top 10 then production cross-encoder; no UI passagesMs or ticket fusion", denseRecomputedAfterReranker = recheckDense, selectedEmbedding = Path.GetFileName(selected), indexMs, pool, results, failure }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }
}
