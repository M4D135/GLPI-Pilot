using System.Text.Json;
using System.Text.Json.Serialization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

// The trial of the assistant on the tickets of the service: a person starts it, the application asks at the door of the page, and a closed
// report says what happened. Everything here but the report holds texts of GLPI, and stays on this computer.

/// <summary>The words that the report may carry. A word that is not in these lists never leaves.</summary>
internal static class TrialCodes
{
    internal const string Good = "reussi", Half = "partiel", Bad = "echec", Review = "a-relire", Void = "nul", NotAsked = "non-joue";
    internal static readonly string[] Verdicts = [Good, Half, Bad, Review, Void, NotAsked];

    /// <summary>Where a question was lost: the search did not bring the ticket back; it brought it back too low; the model left it out; the check of
    /// the sentences took it out; the person waited too long; a piece did not work; the ticket is there and does not say how it was settled; the
    /// remedy shown is not the one that worked, and may still be right.</summary>
    internal const string Search = "recherche", Order = "classement", Writing = "redaction", Check = "controle", Slow = "lenteur", Broken = "panne",
        Unwritten = "sans-solution", Debatable = "discutable", None = "aucune";
    internal static readonly string[] Causes = [Search, Order, Writing, Check, Slow, Broken, Unwritten, Debatable, None];

    internal const string First = "premier", Three = "trois", Five = "cinq", Absent = "absent", NoCase = "aucun-cas", Nowhere = "sans-objet";
    internal static readonly string[] Places = [First, Three, Five, Absent, NoCase, Nowhere];

    internal const string Exam = "examen", Counter = "contre", Scenario = "scenario";
    internal const string Short = "courte", Full = "complete";
}

/// <summary>What an answer is made with. The report names what did not do its part.</summary>
internal static class TrialPieces
{
    internal const string Model = "modele", Meaning = "sens", Order = "reclasseur", Glpi = "glpi";
    internal static readonly string[] All = [Model, Meaning, Order, Glpi];
}

/// <summary>One question of the trial, with what was hidden, what was answered and what it is worth.</summary>
internal sealed record TrialItem(string Id, string Kind)
{
    /// <summary>What is written: one message, or those of a conversation.</summary>
    public IReadOnlyList<string> Messages { get; init; } = [];
    /// <summary>The solved ticket that the question comes from. Empty for an invented message.</summary>
    public string Ticket { get; init; } = "";
    public string Title { get; init; } = "";
    public string Expected { get; init; } = "";
    /// <summary>The tickets hidden with it, and those left in sight that tell the same remedy.</summary>
    public IReadOnlyList<string> Copies { get; init; } = [];
    public IReadOnlyList<string> Precedents { get; init; } = [];
    /// <summary>The words of the remedy that worked, each with its weight.</summary>
    public IReadOnlyDictionary<string, double> Remedy { get; init; } = new Dictionary<string, double>();

    public IReadOnlyList<TrialSeen> Seen { get; set; } = [];
    public TrialGrade? Grade { get; set; }
    /// <summary>The verdict of the person who read it again. It takes the place of the computed one.</summary>
    public string Corrected { get; set; } = "";

    [JsonIgnore] internal string Verdict => Corrected.Length > 0 ? Corrected : Grade?.Verdict ?? TrialCodes.NotAsked;
    /// <summary>Where the question was lost. When the person finds fault where the calculation saw none, only the mark itself is in doubt.</summary>
    [JsonIgnore] internal string Cause => Corrected.Length == 0 ? Grade?.Cause ?? TrialCodes.None : Corrected == TrialCodes.Good ? TrialCodes.None
        : Grade is { Verdict: TrialCodes.Half or TrialCodes.Bad } ? Grade.Cause : TrialCodes.Debatable;
}

internal sealed record TrialGrade(string Verdict, string Cause, string Place);

/// <summary>One remedy on the screen: the tickets that tell it, and its words.</summary>
internal sealed record TrialRemedy(IReadOnlyList<string> Tickets, IReadOnlyList<string> Titles, string Text, bool Sure, bool Written)
{
    /// <summary>What the person reads of it, without the text of its tickets.</summary>
    public string Steps { get; init; } = "";
}

/// <summary>What the page would have shown for one message, and how long the person would have waited.</summary>
internal sealed record TrialSeen
{
    public string Route { get; init; } = "";
    public string Mode { get; init; } = "";
    public string State { get; init; } = "";
    public string Text { get; init; } = "";
    public string Warning { get; init; } = "";
    public string Asks { get; init; } = "";
    /// <summary>The remedies in the order of the page: the gestures of the answer, then the other close cases.</summary>
    public IReadOnlyList<TrialRemedy> Shown { get; init; } = [];
    /// <summary>How many of them the answer proposes. The others are only listed under it.</summary>
    public int Proposed { get; init; }
    /// <summary>The tickets in the order in which the search kept them, those that do not say how they were settled, and those set aside.</summary>
    public IReadOnlyList<string> Met { get; init; } = [];
    public IReadOnlyList<string> Silent { get; init; } = [];
    public IReadOnlyList<string> Aside { get; init; } = [];
    public string Model { get; init; } = "";
    public int Removed { get; init; }
    public int Read { get; init; }
    public int Live { get; init; }
    /// <summary>What did not do its part of this answer, in the words of <see cref="TrialPieces"/>.</summary>
    public IReadOnlyList<string> Down { get; init; } = [];
    public string Told { get; init; } = "";
    /// <summary>A ticket showed in an answer meant for a requester.</summary>
    public bool Leaked { get; init; }
    /// <summary>Whether GLPI gave the list asked of it. Nothing when it was not open.</summary>
    public bool? Listed { get; init; }
    public string Error { get; init; } = "";
    public double SearchSeconds { get; init; }
    public double UsefulSeconds { get; init; }
    public double WrittenSeconds { get; init; }
    public double TotalSeconds { get; init; }

    /// <summary>The assistant itself was not whole. Without GLPI it still answers, from the copy of this computer, and that answer can be judged.</summary>
    [JsonIgnore] internal bool Broken => Down.Any(piece => piece != TrialPieces.Glpi);
    [JsonIgnore] internal bool Empty => Error.Length > 0 || Route.Length == 0 && string.IsNullOrWhiteSpace(Text);

    /// <summary>Reads an answer as the page receives it. A piece that this computer does not have did not fail.</summary>
    internal static TrialSeen Of(JsonElement answer, IReadOnlyList<string> met, TrialPost post)
    {
        if (answer.ValueKind != JsonValueKind.Object) return new() { Error = "aucune réponse" };
        if (Said(answer, "route") is { Length: > 0 } route) return new() { Route = route };
        var view = Part(answer, "view");
        var work = Part(view, "work");
        var aside = Items(work, "aside").Select(item => (Ticket: Said(item, "ticket"), Reason: Said(item, "reason"))).ToList();
        var model = Said(work, "model");
        var (meaning, rerank) = (Part(Part(answer, "components"), "meaning"), Part(Part(answer, "components"), "rerank"));
        // The question got its vector, and nothing was left to compare it with: the veil can hide every ticket of a small library.
        var unread = post.VectorsShare > 0 && Said(meaning, "state") == "fallback" && Count(meaning, "texts") == 0;
        return new()
        {
            Proposed = Items(view, "gestures").Count(), Mode = Said(answer, "mode"), Text = Said(answer, "message"), State = Said(view, "state"), Warning = Said(view, "warning"), Asks = Said(view, "question"), Model = model,
            Shown = [.. Items(view, "gestures").Select(Gesture), .. Items(view, "others").Select(source => Remedy([source], "", false, false))],
            Met = met, Silent = aside.Where(item => item.Reason == ViewAside.Silent).Select(item => item.Ticket).ToList(), Aside = aside.Where(item => item.Reason != ViewAside.Silent).Select(item => item.Ticket).ToList(),
            Removed = Items(work, "removed").Count(), Read = Count(work, "read"), Live = Count(work, "live"), Told = Said(Part(Part(answer, "thread"), "problem"), "told"),
            Down = new (string Piece, bool Missed)[]
            {
                (TrialPieces.Model, model == ViewWork.Failed), (TrialPieces.Meaning, unread), (TrialPieces.Order, post.Reranker && Said(rerank, "state") == "fallback"),
                (TrialPieces.Glpi, Part(work, "unreachable").ValueKind == JsonValueKind.True)
            }.Where(item => item.Missed).Select(item => item.Piece).ToList()
        };
    }

    private static TrialRemedy Gesture(JsonElement gesture) => Remedy(Items(gesture, "sources"), string.Join('\n', Items(gesture, "steps").Select(step => step.ToString())),
        Part(gesture, "sure").ValueKind == JsonValueKind.True, Part(gesture, "written").ValueKind == JsonValueKind.True);

    private static TrialRemedy Remedy(IEnumerable<JsonElement> sources, string steps, bool sure, bool written)
    {
        var told = sources.SelectMany(source => Items(source, "also").Prepend(source)).Select(item => (Ticket: Said(item, "ticket"), Title: Said(item, "title"), Text: Said(item, "text"))).ToList();
        return new(told.Select(item => item.Ticket).Where(ticket => ticket.Length > 0).ToList(), told.Where(item => item.Ticket.Length > 0).Select(item => item.Title).ToList(),
            string.Join('\n', told.Select(item => item.Text).Prepend(steps).Where(text => text.Length > 0)), sure, written) { Steps = steps };
    }

    internal static JsonElement Part(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;
    internal static string Said(JsonElement node, string name) => Part(node, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";
    internal static IEnumerable<JsonElement> Items(JsonElement node, string name) => Part(node, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray().ToArray() : [];
    private static int Count(JsonElement node, string name) => Part(node, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : 0;
}

/// <summary>What this computer had when the trial began: figures and codes, ready for the report.</summary>
internal sealed record TrialPost
{
    public string Model { get; init; } = "";
    public bool ModelReady { get; init; }
    public string Vectors { get; init; } = "absent";
    public int VectorsShare { get; init; }
    public bool Reranker { get; init; }
    public string Memory { get; init; } = "absent";
    public bool Glpi { get; init; }
    public int Solved { get; init; }
    public int Readable { get; init; }
    /// <summary>Days since the last change of the newest solved ticket kept here. Negative when unknown.</summary>
    public int Age { get; init; } = -1;
    public long MemoryBytes { get; init; }
    public long FreeBytes { get; init; }
    public int Cores { get; init; }
    public string Power { get; init; } = "inconnue";
}

/// <summary>One trial, as it is kept on this computer from one question to the next.</summary>
internal sealed record TrialRun(string Id, string Length, string Installation, string Reasoning)
{
    public string Version { get; init; } = "";
    public string Commit { get; init; } = "";
    public string Model { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public TrialPost? Post { get; set; }
    public IReadOnlyList<TrialItem> Items { get; set; } = [];
    public bool Prepared { get; set; }
    /// <summary>Every question was asked, or the person asked for the report before the end.</summary>
    public bool Over { get; set; }
    public int Pauses { get; set; }

    [JsonIgnore] internal double Seconds => Items.SelectMany(item => item.Seen).Sum(turn => turn.TotalSeconds);
    /// <summary>What one message takes here. Unknown before the first answer: nothing is promised then.</summary>
    [JsonIgnore] internal double? Usual => Items.SelectMany(item => item.Seen).Where(turn => turn.Error.Length == 0).Select(turn => turn.TotalSeconds).DefaultIfEmpty(-1).Average() is >= 0 and var mean ? mean : null;
}
