using System.Diagnostics;
using System.Text.Json;
using GlpiPilot.Core;

internal static class Parcours
{
    internal static async Task Run(string root, string modelId, string folder)
    {
        var corpus = RelaisQualityChecks.Shipped();
        var ids = new[] { "imprimante-file-1", "imprimante-file-5", "imprimante-traits-4", "hors-1" };
        var questions = ids.Select(id => corpus.Questions.Single(q => q.Id == id)).ToArray();
        var tickets = corpus.Tickets
            .Where(t => int.Parse(t.Id, System.Globalization.CultureInfo.InvariantCulture) is >= 10001 and <= 10012)
            .OrderBy(t => t.Id)
            .ToArray();
        var library = new RelaisQualityChecks.Library(tickets, questions);
        var (store, installation) = await RelaisQualityChecks.OpenAsync(folder, library);
        var model = new RelaisLocalModel(root, modelId);
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        if (!RelaisChatPolicy.StrictEvidence) throw new InvalidOperationException("Politique de preuve stricte manquante.");
        using var settings = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "fast");
        Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>> vectors = (texts, ct) => RelaisLocalModel.VectorsAsync(root, texts, ct);
        var rankPath = RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) ?? throw new Exception("Reclasseur manquant");
        var index = new RelaisVectorIndex(() => store, vectors) { Sheets = () => [] };
        var indexTime = Stopwatch.StartNew();
        index.Wake();
        while (index.Working) await Task.Delay(100);
        if (index.Ready == 0 || index.Ready != index.Total) throw new Exception($"Index incomplet {index.Ready}/{index.Total}");
        double indexMs = indexTime.Elapsed.TotalMilliseconds;
        foreach (var rank in new[] { false, true })
        {
            await RelaisLocalModel.UnloadAsync();
            var threads = new Dictionary<string, RelaisThread?>();
            var rows = new List<object>();
            string path = Path.Combine(folder, rank ? "parcours-avec.json" : "parcours-sans.json");
            void Save(bool complete)
            {
                var report = new
                {
                    protocol = "mac-cpu-banc-application/1",
                    scope = "cœur TicketLibraryRelaisAssistant, politique technique par défaut et bibliothèque de test",
                    strictEvidence = RelaisChatPolicy.StrictEvidence,
                    modelId,
                    rank,
                    indexMs,
                    indexReady = index.Ready,
                    indexTotal = index.Total,
                    tickets = library.Tickets.Select(t => t.Id),
                    ids,
                    complete,
                    rows
                };
                var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(report, options));
                File.Move(path + ".tmp", path, true);
            }
            foreach (var q in questions)
            {
                double rankMs = 0;
                int rankCalls = 0, rankPairs = 0;
                var early = new List<string>();
                var previous = q.Apres.Length == 0 ? null : threads.GetValueOrDefault(q.Apres);
                var talk = new RelaisTalk(previous)
                {
                    Quotes = model.Quotes,
                    Early = text => { if (text.Length > 0) early.Add(text); },
                    Vectors = vectors,
                    Write = model.WriteAsync,
                    Rank = rank ? async (query, passages, ct) =>
                    {
                        var t = Stopwatch.StartNew();
                        rankCalls++;
                        rankPairs += passages.Count;
                        var scores = await RelaisLocalModel.RankAsync(root, rankPath, query, passages, ct);
                        rankMs += t.Elapsed.TotalMilliseconds;
                        if (scores == null) throw new InvalidOperationException("Reclassement attendu, scores absents.");
                        return scores;
                    }
                    : null
                };
                var gens = new List<RelaisGenerationMeasure>();
                var clock = Stopwatch.StartNew();
                using var observed = RelaisLocalModel.Observe(gens.Add);
                using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
                try
                {
                    var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, q.Texte, "", time.Token, talk: talk);
                    threads[q.Id] = answer.Thread;
                    rows.Add(new
                    {
                        q.Id,
                        question = q.Texte,
                        attendu = q.Attendus,
                        dependsOn = q.Apres,
                        restoredContext = previous is not null,
                        totalMs = clock.Elapsed.TotalMilliseconds,
                        passagesMs = talk.Figures.EarlyMs,
                        early,
                        answer.Mode,
                        answer.Message,
                        answer.Unverified,
                        talk.Figures,
                        rankMs,
                        rankCalls,
                        rankPairs,
                        points = answer.Points.Select(p => new { p.SourceKey, p.Quote }),
                        sources = answer.Sources.Select(s => new { s.Ticket.Id }),
                        gens
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
                {
                    rows.Add(new { q.Id, question = q.Texte, attendu = q.Attendus, dependsOn = q.Apres, error = ex.GetType().Name, totalMs = clock.Elapsed.TotalMilliseconds, rankMs, rankCalls, rankPairs, gens });
                }
                Console.WriteLine($"{q.Id} rank={rank} {clock.Elapsed.TotalSeconds:F2}s early={talk.Figures.EarlyMs} calls={rankCalls}");
                Save(false);
            }
            Save(true);
        }
        await RelaisLocalModel.UnloadAsync();
    }
}
