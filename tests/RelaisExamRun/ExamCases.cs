using System.Globalization;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>What the search brings back for each invented message, as it is, then with every ticket that answers it taken away: the notes of the
/// reranker beside the closeness in meaning, to decide from which one a settled case is shown as close.</summary>
internal static class ExamCases
{
    internal static async Task RunAsync(TicketLibraryStore store, string installation, int part, int parts, string output, Action<string> say)
    {
        var root = RelaisModelCatalog.PackDirectory;
        var weights = RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) ?? throw new InvalidOperationException("Reclasseur absent.");
        var talk = new RelaisTalk { Vectors = async (texts, ct) => await RelaisLocalModel.VectorsAsync(root, texts, ct) };
        var keys = (await store.RelaisExamLibraryAsync(installation, CancellationToken.None)).Rows.ToDictionary(row => row.Id, row => row.Key, StringComparer.Ordinal);
        var asked = RelaisQualityChecks.Shipped().Questions.Where(question => question.Genre is "proche" or "paraphrase" or "parle" or "hors" or "general").ToList();
        var rows = new List<object>();
        for (var index = part - 1; index < asked.Count; index += parts)
        {
            var question = asked[index];
            var good = question.Attendus.ToHashSet(StringComparer.Ordinal);
            var vector = await RelaisAnswer.VectorAsync(talk, question.Texte, CancellationToken.None) ?? throw new InvalidOperationException("Sens absent.");
            var close = (await store.RelaisClosestAsync(installation, RelaisVectors.Model, vector, CancellationToken.None)).ToDictionary(item => item.Key, item => item.Closeness, StringComparer.Ordinal);
            // A passage read once keeps its note: the second search only reads what takes the place of the tickets hidden.
            var notes = new Dictionary<string, float>(StringComparer.Ordinal);
            var tools = new AssistantTools
            {
                Vector = (text, ct) => RelaisAnswer.VectorAsync(talk, text, ct),
                Rank = async (text, passages, ct) =>
                {
                    var fresh = passages.Where(passage => !notes.ContainsKey(passage)).Distinct(StringComparer.Ordinal).ToList();
                    if (fresh.Count > 0)
                    {
                        if (await RelaisLocalModel.RankAsync(root, weights, text, fresh, ct) is not { } scores) return null;
                        foreach (var (passage, score) in fresh.Zip(scores)) notes[passage] = score;
                    }
                    return passages.Select(passage => notes[passage]).ToArray();
                }
            };
            foreach (var hidden in good.Count > 0 ? new[] { false, true } : [false])
            {
                var found = await LibraryInquiry.SearchAsync(store, new(installation, question.Texte, Access.Technician)
                    { Tried = hidden ? good.Where(keys.ContainsKey).Select(id => keys[id]).ToList() : [] }, tools, CancellationToken.None);
                var told = found.Remedies.Select(remedy => new
                {
                    ids = remedy.Also.Prepend(remedy.Case).Select(item => item.Id).ToList(), titre = remedy.Case.Title, note = remedy.Score,
                    sens = Math.Round(remedy.Also.Prepend(remedy.Case).Max(item => close.GetValueOrDefault(item.Key)), 4), bon = remedy.Also.Prepend(remedy.Case).Any(item => good.Contains(item.Id))
                }).ToList();
                rows.Add(new { question.Id, question.Genre, question.Texte, sans = hidden, remedes = told });
                var best = told.Where(item => item.note is not null).ToList();
                say(question.Id + (hidden ? " sans ses cas" : "") + " · " + (best.Count == 0 ? "rien de lu" : string.Create(CultureInfo.InvariantCulture, $"note la plus haute {best.Max(item => item.note):0.0}, sens le plus proche {told.Max(item => item.sens):0.00}")));
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { questions = rows.Count, lignes = rows }, ExamSummary.Plain));
    }
}
