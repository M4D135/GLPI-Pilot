using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

/// <summary>Which general sheet a person is given first: by the search alone, then once the reranker has read the closest ones. The messages are invented,
/// each with the title of the sheet that settles it, and of those that would do as well; without a title, none of them does.</summary>
internal static class ExamSheets
{
    private const int Deepest = 10;
    private static readonly HashSet<string> Risky = ["J'ai cliqué sur un lien douteux", "Poste infecté ou publicités", "Rançongiciel", "Appareil perdu ou volé", "Fausse alerte ou faux support",
        "Mail suspect", "Alerte de l'antivirus", "Expéditeur usurpé", "Clé USB trouvée"];
    private sealed record Asked(string Message, string Fiche, string[] Aussi);

    internal static async Task RunAsync(TicketLibraryStore store, string file, int part, int parts, string output, Action<string> say)
    {
        var asked = JsonSerializer.Deserialize<Asked[]>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Where((_, index) => index % parts == part - 1).ToArray();
        var unknown = asked.SelectMany(one => one.Aussi.Prepend(one.Fiche)).Where(title => title.Length > 0 && RelaisSheets.All.All(sheet => sheet.Title != title)).Distinct().ToList();
        if (asked.Length == 0 || unknown.Count > 0) throw new InvalidOperationException("Fiches inconnues : " + string.Join(" ; ", unknown));
        var root = RelaisModelCatalog.PackDirectory;
        var weights = RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) ?? throw new InvalidOperationException("Reclasseur absent.");
        for (var waiting = Stopwatch.StartNew(); (await store.RelaisSheetVectorsAsync(RelaisVectors.Model, CancellationToken.None)).Count < RelaisSheets.All.Count; await Task.Delay(1000))
            if (waiting.Elapsed > TimeSpan.FromMinutes(10)) throw new TimeoutException("Les fiches n’ont pas toutes leur vecteur.");
        var talk = new RelaisTalk { Vectors = async (texts, ct) => await RelaisLocalModel.VectorsAsync(root, texts, ct) };
        var rows = new List<object>();
        var ways = new[] { 0, Deepest };
        var phrases = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "alertes-phrases.json")))!;
        var spent = new List<double>();
        var read = new List<byte[]>();
        foreach (var phrase in phrases) read.Add(await RelaisAnswer.VectorAsync(talk, phrase, CancellationToken.None) ?? throw new InvalidOperationException("Une phrase n’a pas de vecteur."));
        var (first, second, times, right, wrong) = (new int[ways.Length], new int[ways.Length], new List<double>(), new List<float>(), new List<float>());
        foreach (var one in asked)
        {
            var good = one.Aussi.Prepend(one.Fiche).ToHashSet(StringComparer.Ordinal);
            var vector = await RelaisAnswer.VectorAsync(talk, one.Message, CancellationToken.None);
            var close = (await RelaisSheets.RankAsync(store, RelaisSheets.All, one.Message, vector, CancellationToken.None)).Where(item => item.Closeness >= RelaisThresholds.Sheet).Take(Deepest).ToList();
            var watch = Stopwatch.StartNew();
            var scores = new float[close.Count];
            times.Add(watch.Elapsed.TotalSeconds);
            watch.Restart();
            var said = await RelaisLocalModel.RankAsync(root, weights, one.Message, phrases, CancellationToken.None) ?? throw new InvalidOperationException("Le reclasseur n’a rien rendu.");
            spent.Add(watch.Elapsed.TotalSeconds);
            var places = new int[ways.Length];
            for (var way = 0; way < ways.Length; way++)
            {
                var order = Enumerable.Range(0, close.Count).OrderByDescending(index => index < ways[way] ? scores[index] : float.MinValue).Select(index => close[index].Sheet.Title).ToList();
                places[way] = order.FindIndex(good.Contains) + 1;
                if (places[way] == 1) first[way]++;
                if (places[way] is 1 or 2) second[way]++;
            }
            for (var index = 0; index < close.Count; index++) (good.Contains(close[index].Sheet.Title) ? right : wrong).Add(scores[index]);
            rows.Add(new { one.Message, one.Fiche, places, phrases = said, sens = read.Select(told => vector is null ? 0 : Math.Round(RelaisVectors.Cosine(vector, told), 3)).ToArray(), mots = spent[^1], vues = close.Select((item, index) => new { titre = item.Sheet.Title, proche = item.Closeness, score = scores[index] }) });
            say(string.Join('/', places) + " · " + one.Message + " → " + one.Fiche + " · vu d’abord : " + (close.Count == 0 ? "aucune" : close[0].Sheet.Title));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { questions = asked.Length, lignes = rows }, ExamSummary.Plain));
        for (var way = 0; way < ways.Length; way++)
            say(string.Create(CultureInfo.InvariantCulture, $"{(ways[way] == 0 ? "recherche seule" : ways[way] + " fiches reclassées")} : bonne fiche en premier {first[way]} fois sur {asked.Length}, dans les deux premières {second[way]}"));
        static string Spread(List<float> values) => values.Count == 0 ? "aucune" : string.Join(" ", new[] { 0, .1, .25, .5, .75, .9, 1 }.Select(part => values.Order().ElementAt((int)Math.Round(part * (values.Count - 1))).ToString("0.0", CultureInfo.InvariantCulture)));
        say("notes des bonnes fiches (du plus bas au plus haut) : " + Spread(right));
        say("notes des autres : " + Spread(wrong));
        say(string.Create(CultureInfo.InvariantCulture, $"temps du reclasseur pour {phrases.Length} phrases : médiane {spent.Order().ElementAt(spent.Count / 2):0.00} s, au pire {spent.Max():0.0} s"));
        say(string.Create(CultureInfo.InvariantCulture, $"temps du reclasseur pour {Deepest} fiches : médiane {times.Order().ElementAt(times.Count / 2):0.0} s, au pire {times.Max():0.0} s"));
    }
}
