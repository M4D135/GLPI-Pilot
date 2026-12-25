using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>The report to hand over. It is closed: each field is known, and holds a yes or a no, a figure, a day, or a word of a list written here. No
/// field takes a text, so that none can slip in. What is written is read again by <see cref="Check"/> before anybody sees it.</summary>
internal static class TrialReport
{
    internal const string Format = "glpi-aipilot-examen/1", Other = "autre";
    private const int Most = 9999;
    private const double Gibibyte = 1L << 30;

    // ── What the report may hold ─────────────────────────────────────────────

    private abstract record Field;
    private sealed record Code(params string[] Words) : Field;
    private sealed record Several(params string[] Words) : Field;
    private sealed record Whole : Field;
    private sealed record Seconds : Field;
    private sealed record YesNo : Field;
    private sealed record Shape(string Pattern) : Field;
    private sealed record Group(params (string Name, Field Value)[] Fields) : Field;
    private sealed record Rows(Group Row) : Field;

    private static readonly string[] Lengths = [TrialCodes.Short, TrialCodes.Full], Efforts = ["rapide", "equilibree", "approfondie"], Vectors = ["pret", "partiel", "preparation", "absent", "panne"],
        Memories = ["pret", "arret", "absent"], Powers = ["secteur", "batterie", "inconnue"], Amounts = ["0", "1-9", "10-59", "60-299", "300-999", "1000+"], Ages = ["0-1", "2-7", "8-30", "31+", "inconnue"],
        Sizes = ["0-7", "8-15", "16-31", "32-63", "64+"], Processors = ["1-4", "5-8", "9-16", "17+"], States = [AnswerView.Settled, AnswerView.Close, AnswerView.Help, AnswerView.Nothing, AnswerView.Tried, AnswerView.Alert, AnswerView.Choice, Other],
        Writers = [ViewWork.Wrote, ViewWork.Failed, ViewWork.Absent, ViewWork.Spared, Other];
    private static readonly string[] ModelIds = [RelaisModelCatalog.DefaultId, RelaisModelCatalog.FastId, RelaisModelCatalog.PortableId, RelaisModelCatalog.BalancedId, RelaisModelCatalog.DistilledId, RelaisModelCatalog.MediumId,
        RelaisModelCatalog.ExpertId, RelaisModelCatalog.BonsaiId, RelaisModelCatalog.Qwen4Iq2Id, RelaisModelCatalog.Qwen4Iq3Id, RelaisModelCatalog.Qwen4Id, Other];

    private static readonly Group Totals = new(("questions", new Whole()), ("jouees", new Whole()), ("reussis", new Whole()), ("partiels", new Whole()), ("echecs", new Whole()), ("aRelire", new Whole()), ("nuls", new Whole()));
    private static readonly Group Report = new(
        ("format", new Code(Format)),
        ("passage", new Group(("id", new Shape(@"\A[a-z]{8}\z")), ("jour", new Shape(@"\A20[0-9]{2}-[0-9]{2}-[0-9]{2}\z")), ("longueur", new Code(Lengths)), ("entier", new YesNo()), ("prevues", new Whole()), ("jouees", new Whole()), ("pauses", new Whole()), ("dureeMin", new Whole()))),
        ("application", new Group(("version", new Shape(@"\A[0-9]{1,2}\.[0-9]{1,3}\.[0-9]{1,3}\z")), ("commit", new Shape(@"\A(?:[0-9a-f]{40}|inconnu)\z")), ("reflexion", new Code(Efforts)))),
        ("poste", new Group(("modele", new Code(ModelIds)), ("modelePret", new YesNo()), ("vecteurs", new Code(Vectors)), ("vecteursPct", new Whole()), ("reclasseurPret", new YesNo()), ("memoireDuService", new Code(Memories)),
            ("glpiOuvert", new YesNo()), ("memoireGo", new Code(Sizes)), ("memoireLibreGo", new Whole()), ("coeurs", new Code(Processors)), ("alimentation", new Code(Powers)))),
        ("bibliotheque", new Group(("resolus", new Code(Amounts)), ("lisibles", new Code(Amounts)), ("fraicheurJours", new Code(Ages)))),
        // Each place counts once: « trois » is second or third, « cinq » fourth or fifth.
        ("examen", new Group([.. Totals.Fields, ("avecCasConnu", new Whole()), (TrialCodes.First, new Whole()), (TrialCodes.Three, new Whole()), (TrialCodes.Five, new Whole()), (TrialCodes.Absent, new Whole())])),
        ("contreEpreuves", Totals), ("scenarios", Totals),
        ("causes", new Group([.. TrialCodes.Causes.Where(cause => cause != TrialCodes.None).Select(cause => (cause, (Field)new Whole()))])),
        // How many questions did without each piece. Without GLPI, the answer comes from the copy of this computer.
        ("pannes", new Group([.. TrialPieces.All.Select(piece => (piece, (Field)new Whole()))])),
        ("temps", new Group(("rechercheS", new Seconds()), ("utileS", new Seconds()), ("premierePhraseS", new Seconds()), ("totalS", new Seconds()), ("plusLongS", new Seconds()))),
        ("questions", new Rows(new(("id", new Shape(@"\A[ECS][0-9]{2}\z")), ("verdict", new Code(TrialCodes.Verdicts)), ("cause", new Code(TrialCodes.Causes)), ("pannes", new Several(TrialPieces.All)), ("place", new Code(TrialCodes.Places)), ("corrigee", new YesNo()), ("casConnus", new Whole()),
            ("etat", new Code([.. States, TrialCodes.None])), ("redaction", new Code([.. Writers, TrialCodes.None])), ("lus", new Whole()), ("lusDansGlpi", new Whole()), ("retires", new Whole()),
            ("rechercheS", new Seconds()), ("utileS", new Seconds()), ("premierePhraseS", new Seconds()), ("totalS", new Seconds())))));

    // ── Writing ──────────────────────────────────────────────────────────────

    internal static JsonObject Of(TrialRun run, DateOnly day)
    {
        var post = run.Post ?? new();
        var asked = run.Items.Where(item => item.Verdict != TrialCodes.NotAsked).ToList();
        var timed = asked.SelectMany(item => item.Seen).Where(turn => turn.Route.Length == 0 && turn.Error.Length == 0).ToList();
        var written = timed.Where(turn => turn.Model == ViewWork.Wrote).ToList();
        var exam = run.Items.Where(item => item.Kind == TrialCodes.Exam).ToList();
        var known = exam.Where(item => item.Precedents.Count > 0 && item.Verdict is not (TrialCodes.NotAsked or TrialCodes.Void)).ToList();
        int Placed(string place) => known.Count(item => item.Grade?.Place == place);
        var report = new JsonObject
        {
            ["format"] = Format,
            ["passage"] = new JsonObject
            {
                ["id"] = run.Id, ["jour"] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["longueur"] = run.Length, ["entier"] = run.Items.All(item => item.Grade is not null) && run.Items.Count > 0,
                ["prevues"] = Number(run.Items.Count), ["jouees"] = Number(run.Items.Count(item => item.Grade is not null)), ["pauses"] = Number(run.Pauses), ["dureeMin"] = Number(run.Seconds / 60)
            },
            ["application"] = new JsonObject { ["version"] = run.Version, ["commit"] = run.Commit.Length > 0 ? run.Commit : "inconnu", ["reflexion"] = run.Reasoning switch { "fast" => "rapide", "deep" => "approfondie", _ => "equilibree" } },
            ["poste"] = new JsonObject
            {
                ["modele"] = Word(ModelIds, post.Model), ["modelePret"] = post.ModelReady, ["vecteurs"] = Word(Vectors, post.Vectors, "panne"), ["vecteursPct"] = Number(post.VectorsShare), ["reclasseurPret"] = post.Reranker,
                ["memoireDuService"] = Word(Memories, post.Memory, "absent"), ["glpiOuvert"] = post.Glpi, ["memoireGo"] = Band(post.MemoryBytes / Gibibyte, Sizes, 7, 15, 31, 63),
                ["memoireLibreGo"] = Number(post.FreeBytes / Gibibyte), ["coeurs"] = Band(post.Cores, Processors, 5, 9, 17), ["alimentation"] = Word(Powers, post.Power, "inconnue")
            },
            ["bibliotheque"] = new JsonObject { ["resolus"] = Amount(post.Solved), ["lisibles"] = Amount(post.Readable), ["fraicheurJours"] = post.Age < 0 ? "inconnue" : Band(post.Age, Ages, 2, 8, 31) },
            ["examen"] = Total(exam, ("avecCasConnu", known.Count), (TrialCodes.First, Placed(TrialCodes.First)), (TrialCodes.Three, Placed(TrialCodes.Three)), (TrialCodes.Five, Placed(TrialCodes.Five)), (TrialCodes.Absent, Placed(TrialCodes.Absent))),
            ["contreEpreuves"] = Total(run.Items.Where(item => item.Kind == TrialCodes.Counter)), ["scenarios"] = Total(run.Items.Where(item => item.Kind == TrialCodes.Scenario)),
            ["causes"] = new JsonObject(TrialCodes.Causes.Where(cause => cause != TrialCodes.None).Select(cause => KeyValuePair.Create(cause, (JsonNode?)Number(asked.Count(item => item.Cause == cause))))),
            ["pannes"] = new JsonObject(TrialPieces.All.Select(piece => KeyValuePair.Create(piece, (JsonNode?)Number(run.Items.Count(item => Missed(item).Contains(piece)))))),
            ["temps"] = new JsonObject
            {
                ["rechercheS"] = Middle(timed, turn => turn.SearchSeconds), ["utileS"] = Middle(timed, turn => turn.UsefulSeconds), ["premierePhraseS"] = Middle(written, turn => turn.WrittenSeconds),
                ["totalS"] = Middle(timed, turn => turn.TotalSeconds), ["plusLongS"] = Second(timed.Select(turn => turn.TotalSeconds).DefaultIfEmpty().Max())
            },
            ["questions"] = new JsonArray([.. run.Items.OrderBy(item => item.Id, StringComparer.Ordinal).Select(Row)])
        };
        Check(report);
        return report;
    }

    private static JsonObject Row(TrialItem item)
    {
        var last = item.Seen.Count > 0 ? item.Seen[^1] : new();
        return new()
        {
            ["id"] = item.Id, ["verdict"] = item.Verdict, ["cause"] = item.Cause, ["pannes"] = new JsonArray([.. Missed(item).Select(piece => (JsonNode?)piece)]), ["place"] = item.Grade?.Place ?? TrialCodes.Nowhere, ["corrigee"] = item.Corrected.Length > 0, ["casConnus"] = Number(item.Precedents.Count),
            ["etat"] = last.State.Length == 0 ? TrialCodes.None : Word(States, last.State), ["redaction"] = last.Model.Length == 0 ? TrialCodes.None : Word(Writers, last.Model),
            ["lus"] = Number(item.Seen.Sum(turn => turn.Read)), ["lusDansGlpi"] = Number(item.Seen.Sum(turn => turn.Live)), ["retires"] = Number(item.Seen.Sum(turn => turn.Removed)),
            ["rechercheS"] = Second(last.SearchSeconds), ["utileS"] = Second(last.UsefulSeconds), ["premierePhraseS"] = last.Model == ViewWork.Wrote ? Second(last.WrittenSeconds) : 0, ["totalS"] = Second(item.Seen.Sum(turn => turn.TotalSeconds))
        };
    }

    /// <summary>What did not do its part for one of its messages at least.</summary>
    private static IEnumerable<string> Missed(TrialItem item) => TrialPieces.All.Where(piece => item.Seen.Any(turn => turn.Down.Contains(piece)));

    private static JsonObject Total(IEnumerable<TrialItem> of, params (string Name, int Count)[] more)
    {
        var items = of.ToList();
        int Of(string verdict) => items.Count(item => item.Verdict == verdict);
        var total = new JsonObject
        {
            ["questions"] = Number(items.Count), ["jouees"] = Number(items.Count - Of(TrialCodes.NotAsked)), ["reussis"] = Number(Of(TrialCodes.Good)), ["partiels"] = Number(Of(TrialCodes.Half)),
            ["echecs"] = Number(Of(TrialCodes.Bad)), ["aRelire"] = Number(Of(TrialCodes.Review)), ["nuls"] = Number(Of(TrialCodes.Void))
        };
        foreach (var (name, count) in more) total[name] = Number(count);
        return total;
    }

    // An unknown word becomes « autre »: the report says that something was not foreseen, never what.
    private static string Word(string[] words, string value, string unknown = Other) => words.Contains(value, StringComparer.Ordinal) ? value : unknown;
    private static int Number(double value) => (int)Math.Clamp(Math.Round(value), 0, Most);
    private static double Second(double value) => Math.Round(Math.Clamp(value, 0, Most), 1);
    private static double Middle(List<TrialSeen> turns, Func<TrialSeen, double> of) => turns.Count == 0 ? 0 : Second(turns.Select(of).Order().ElementAt(turns.Count / 2));
    private static string Amount(int count) => Band(count, Amounts, 1, 10, 60, 300, 1000);
    // Windows reports a little less than the memory that is sold: 15.8 for 16.
    /// <summary>The band of a figure: the names in order, and the figure from which each one but the first begins.</summary>
    private static string Band(double value, string[] names, params double[] from) => names[from.Count(limit => value >= limit)];

    // ── Reading ──────────────────────────────────────────────────────────────

    /// <summary>Refuses a report that holds anything else than what is written above, and says in which field.</summary>
    internal static void Check(JsonNode? report) => Check(report, Report, "rapport");

    private static void Check(JsonNode? node, Field field, string path)
    {
        var kind = node?.GetValueKind() ?? JsonValueKind.Null;
        string? Text() => kind == JsonValueKind.String ? node!.GetValue<string>() : null;
        double? Figure() => kind == JsonValueKind.Number && double.TryParse(node!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= Most ? value : null;
        var right = field switch
        {
            Code code => Text() is { } word && code.Words.Contains(word, StringComparer.Ordinal),
            Several several => node is JsonArray list && list.Select(item => item?.GetValueKind() == JsonValueKind.String ? item.GetValue<string>() : "").ToList() is var said
                && said.All(word => several.Words.Contains(word, StringComparer.Ordinal)) && said.Distinct(StringComparer.Ordinal).Count() == said.Count,
            Shape shape => Text() is { } text && Regex.IsMatch(text, shape.Pattern, RegexOptions.CultureInvariant),
            YesNo => kind is JsonValueKind.True or JsonValueKind.False,
            Whole => Figure() is { } value && value == Math.Floor(value),
            Seconds => Figure() is { } value && Math.Abs(value * 10 - Math.Round(value * 10)) < 1e-6,
            Group group => node is JsonObject held && held.Select(item => item.Key).SequenceEqual(group.Fields.Select(item => item.Name), StringComparer.Ordinal),
            Rows => node is JsonArray { Count: <= 100 },
            _ => false
        };
        if (!right) throw new InvalidDataException("Le rapport n’est pas montré : le champ « " + path + " » contient autre chose que ce qui est prévu.");
        if (field is Group inner) foreach (var (name, value) in inner.Fields) Check(node![name], value, path + "." + name);
        if (field is Rows rows) foreach (var row in node!.AsArray()) Check(row, rows.Row, path + "[]");
    }
}
