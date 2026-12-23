using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Assistant.Trial;

/// <summary>The report holds figures and known words, whatever the tickets, the answers and the settings say.</summary>
internal static class ReportChecks
{
    private static readonly JsonSerializerOptions Plain = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static TrialRun Run(string id, params TrialItem[] items) => new(id, TrialCodes.Short, "https://assistance.example/glpi", "balanced")
    {
        Version = "6.0.0", Commit = new('a', 40), Model = "qwen3.5-4b", Started = new(2026, 12, 20, 14, 37, 11, TimeSpan.Zero), Items = items, Prepared = true, Over = true,
        Post = new() { Model = "qwen3.5-4b", ModelReady = true, Vectors = "pret", VectorsShare = 100, Reranker = true, Memory = "pret", Glpi = true, Solved = 1234, Readable = 640, Age = 3, MemoryBytes = 34L << 30, FreeBytes = 9L << 30, Cores = 12, Power = "secteur" }
    };

    private static TrialItem Done(TrialItem item, TrialSeen seen, string corrected = "") { item.Seen = [seen]; item.Grade = TrialMark.Of(item, seen); item.Corrected = corrected; return item; }

    internal static void Run(Checks checks, bool shows)
    {
        // Every field that a person, a ticket or a setting could fill holds the same traps.
        const string trap = "Zébulon Piègeard, 06 12 34 56 78, zebulon@piege.example, PC-PIEGE-042, 10.11.12.13, ticket 987654";
        TrialRemedy Trapped(string ticket) => new([ticket], [trap], trap, false, true);
        TrialSeen seen = new()
        {
            Mode = trap, Text = trap, State = trap, Warning = trap, Asks = trap, Told = trap, Model = trap, Shown = [Trapped("100")], Met = ["100", "987654"], Silent = [trap], Aside = [trap], Down = [trap, TrialPieces.Glpi, TrialPieces.Glpi],
            Removed = 987654, Read = int.MaxValue, Live = -5, SearchSeconds = double.MaxValue, UsefulSeconds = 1.23456, WrittenSeconds = -1, TotalSeconds = 12.34567
        };
        TrialItem Item(string id, string kind) => new(id, kind) { Messages = [trap], Ticket = "987654", Title = trap, Expected = trap, Copies = ["987653"], Precedents = ["100"], Remedy = new Dictionary<string, double> { [trap] = 1 } };
        TrialItem[] items = [.. Enumerable.Range(1, 9).Select(n => Item("E0" + n, TrialCodes.Exam)), Item("C01", TrialCodes.Counter)];
        foreach (var item in items) { item.Seen = [seen]; item.Grade = new(TrialCodes.Good, TrialCodes.None, TrialCodes.First); }
        items[0].Seen = [new() { Error = trap }];
        var run = Run("abcdefgh", items) with { Installation = trap, Reasoning = trap, Model = trap };
        run.Post = new() { Model = trap, Vectors = trap, Memory = trap, Power = trap, Solved = 987654, Readable = -3, Age = int.MaxValue, MemoryBytes = long.MaxValue, FreeBytes = long.MaxValue, Cores = int.MaxValue };
        var text = TrialReport.Of(run, new(2026, 12, 20)).ToJsonString(Plain);
        checks.That("rien de ce qui est écrit dans un ticket, une réponse ou un réglage n’entre dans le rapport", Free(text), text);
        checks.That("les bornes tiennent", !Regex.IsMatch(text, @"\d{5}"), text);
        checks.That("aucune heure dans le rapport", !Regex.IsMatch(text, @"\d\d:\d\d") && text.Contains("\"jour\": \"2026-12-20\"", StringComparison.Ordinal), text);
        foreach (var (what, bad) in new (string, TrialRun)[] { ("nom", run with { Id = "Zébulon" }), ("version", run with { Version = trap }), ("commit", run with { Commit = trap }), ("longueur", run with { Length = trap }) })
            checks.That("un " + what + " inattendu arrête le rapport", Refused(() => TrialReport.Of(bad, new(2026, 12, 20))));

        // The reader is the same for what is written and for what would be added.
        JsonObject Sound() => TrialReport.Of(Run("abcdefgh", Done(MarkChecks.Known(), MarkChecks.Seen("settled", MarkChecks.Said("100"))), Done(MarkChecks.Unheard(), MarkChecks.Seen("nothing"))), new(2026, 12, 20));
        TrialReport.Check(Sound());
        foreach (var (what, spoil) in new (string, Action<JsonObject>)[]
        {
            ("un champ en plus", r => r["question"] = "Mon VPN"), ("un champ en moins", r => r.Remove("temps")), ("un champ en plus dans une question", r => r["questions"]![0]!["titre"] = "VPN"),
            ("un texte à la place d’un nombre", r => r["examen"]!["reussis"] = "Zébulon"), ("un mot hors liste", r => r["questions"]![0]!["cause"] = "Zébulon"),
            ("une pièce hors liste", r => r["questions"]![0]!["pannes"] = new JsonArray("Zébulon")), ("une pièce dite deux fois", r => r["questions"]![0]!["pannes"] = new JsonArray("glpi", "glpi")), ("un mot à la place d’une liste", r => r["questions"]![0]!["pannes"] = "glpi"), ("un nombre à rallonge", r => r["poste"]!["memoireLibreGo"] = 612345678),
            ("un temps trop précis", r => r["temps"]!["totalS"] = 12.3456), ("une heure", r => r["passage"]!["jour"] = "2026-12-20T14:37:11"), ("un retour à la ligne", r => r["passage"]!["id"] = "abcdefgh\n"),
            ("un nombre négatif", r => r["passage"]!["pauses"] = -1), ("un tableau à la place d’un groupe", r => r["poste"] = new JsonArray()), ("un numéro de ticket à la place d’un nom de question", r => r["questions"]![0]!["id"] = "987654")
        })
        {
            var spoiled = Sound(); spoil(spoiled);
            checks.That("refusé : " + what, Refused(() => TrialReport.Check(spoiled)));
        }

        Summary(checks, shows);
    }

    private static void Summary(Checks checks, bool shows)
    {
        TrialItem Exam(int n, TrialSeen seen, string corrected = "") => Done(MarkChecks.Known("E" + n.ToString("00")) with { Ticket = (160 + n).ToString() }, seen, corrected);
        var good = MarkChecks.Seen("settled", MarkChecks.Said("100"));
        var bad = MarkChecks.Seen("nothing");
        TrialRun Of(string id, int right, int count) => Run(id, [.. Enumerable.Range(1, count).Select(n => Exam(n, n <= right ? good : bad)), Done(MarkChecks.Unheard(), bad), .. TrialScenarios.All]);
        var (before, now) = (Of("avantaaa", 1, 9), Of("apresaaa", 9, 9));
        now.Items[2].Corrected = TrialCodes.Bad;
        var report = TrialReport.Of(now, new(2026, 12, 20));
        var lines = TrialSummary.Lines(report);
        checks.That("le résumé tient en dix lignes", lines.Count == 10 && lines.All(line => line.EndsWith('.')), string.Join("\n", lines));
        checks.That("une note corrigée remplace celle du calcul", report["examen"]!["reussis"]!.GetValue<int>() == 8 && report["examen"]!["echecs"]!.GetValue<int>() == 1 && lines.Any(line => line.Contains("1 note corrigée", StringComparison.Ordinal)), string.Join("\n", lines));
        checks.That("une bonne réponse jugée mauvaise par une personne n’est pas « sans cause »", report["causes"]![TrialCodes.Debatable]!.GetValue<int>() == 1 && !lines.Any(line => line.Contains("Rien ne s’est perdu", StringComparison.Ordinal)), string.Join("\n", lines));
        checks.That("le résumé ne parle pas des moteurs par leur nom", !lines.Any(line => Regex.IsMatch(line, "reclasseur|BGE|KBZA|GGUF|vecteur", RegexOptions.IgnoreCase)), string.Join("\n", lines));
        var silent = TrialReport.Of(Run("muetaaaa", Exam(1, good with { Model = "failed", WrittenSeconds = 60 })), new(2026, 12, 20));
        checks.That("sans phrase rédigée, aucune attente n’est annoncée pour elle", silent["temps"]!["premierePhraseS"]!.GetValue<double>() == 0 && TrialSummary.Lines(silent)[6].Contains("aucune phrase rédigée", StringComparison.Ordinal), string.Join("\n", TrialSummary.Lines(silent)));
        var alone = TrialReport.Of(Run("seulaaaa", Exam(1, good with { Down = [TrialPieces.Glpi] }), Exam(2, good with { Down = [TrialPieces.Order, TrialPieces.Glpi] })), new(2026, 12, 20));
        checks.That("le rapport nomme ce qui n’a pas répondu, et ne compte pas GLPI contre l’assistant", alone["pannes"]![TrialPieces.Glpi]!.GetValue<int>() == 2 && alone["pannes"]![TrialPieces.Order]!.GetValue<int>() == 1
            && alone["causes"]![TrialCodes.Broken]!.GetValue<int>() == 1 && alone["examen"]!["reussis"]!.GetValue<int>() == 1 && alone["questions"]![1]!["pannes"]!.ToJsonString() == """["reclasseur","glpi"]"""
            && TrialSummary.Lines(alone) is { Count: 10 } told && told[7].EndsWith(" N’ont pas répondu : le tri des cas, 1 fois ; GLPI, 2 fois.", StringComparison.Ordinal), string.Join("\n", TrialSummary.Lines(alone)) + alone.ToJsonString());
        checks.That("un GLPI ouvert qui ne répond pas n’est pas dit simplement ouvert", TrialSummary.Lines(alone)[1].EndsWith(", GLPI ouvert mais injoignable 2 fois.", StringComparison.Ordinal)
            && lines[1].EndsWith(", GLPI ouvert.", StringComparison.Ordinal), TrialSummary.Lines(alone)[1] + "\n" + lines[1]);
        checks.That("les scénarios non posés ne comptent pas", report["passage"]!["entier"]!.GetValue<bool>() is false && report["scenarios"]!["jouees"]!.GetValue<int>() == 0, report.ToJsonString());
        var against = TrialSummary.Against(before, now);
        checks.That("la comparaison porte sur les mêmes questions et établit un progrès", against[0].Contains("10 questions communes, 7 mieux, 0 moins bien, 3 pareilles", StringComparison.Ordinal) && against[1].StartsWith("Le progrès est établi", StringComparison.Ordinal), string.Join("\n", against));
        checks.That("un petit écart ne prouve rien", TrialSummary.Against(Of("avantaaa", 7, 9), Of("apresaaa", 9, 9))[1].Contains("trop petit", StringComparison.Ordinal));
        checks.That("un recul est dit", TrialSummary.Against(now, before)[1].StartsWith("Le recul est établi", StringComparison.Ordinal));
        checks.That("sans question commune, rien n’est comparé", TrialSummary.Against(Run("videaaaa"), now) is [var only] && only.StartsWith("Aucune question commune", StringComparison.Ordinal));
        if (shows) Console.WriteLine(string.Join("\n", [.. lines, "", .. against]) + "\n");
    }

    internal static bool Free(string text) => !Regex.IsMatch(text, @"Zébulon|Pi[èe]geard|piege|PIEGE|\d\d \d\d|@|\d+\.\d+\.\d+\.\d+|987654|987653|example|http", RegexOptions.IgnoreCase);
    private static bool Refused(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }
}
