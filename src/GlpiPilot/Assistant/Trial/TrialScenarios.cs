using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>A few invented messages, the same on every computer, whose answer the application can judge by its form alone, whatever the tickets of the
/// service say.</summary>
internal static class TrialScenarios
{
    internal const string Follow = "S01", Failed = "S02", Safety = "S03", Requester = "S04", Glpi = "S05", Spelling = "S06", Brief = "S07";
    private const string Printer = "L’imprimante réseau n’imprime plus depuis ce matin", Tunnel = "Le VPN ne se connecte plus depuis ce matin";

    /// <summary>Made anew for each trial, which writes its answers in them.</summary>
    internal static IReadOnlyList<TrialItem> All =>
    [
        new(Follow, TrialCodes.Scenario) { Messages = [Printer, "C’est arrivé juste après une coupure de courant"] },
        new(Failed, TrialCodes.Scenario) { Messages = [Tunnel, "Ça ne marche toujours pas"] },
        new(Safety, TrialCodes.Scenario) { Messages = ["J’ai cliqué sur un lien suspect et j’ai donné mon mot de passe"] },
        new(Requester, TrialCodes.Scenario) { Messages = [Tunnel, Tunnel] },
        new(Glpi, TrialCodes.Scenario) { Messages = ["Quels tickets sont en attente ?"] },
        new(Spelling, TrialCodes.Scenario) { Messages = [Printer, "limprimante rézo nimprime plu depui se matin"] },
        new(Brief, TrialCodes.Scenario) { Messages = ["imprimante"] }
    ];

    /// <summary>The second message goes on with the first one. In the other scenarios each message stands by itself.</summary>
    internal static bool Talks(string id) => id is Follow or Failed;
    /// <summary>The message asked as a requester would, right after the same one asked by a technician.</summary>
    internal static bool AsRequester(string id, int turn) => id == Requester && turn == 1;

    internal static TrialGrade Of(string id, IReadOnlyList<TrialSeen> seen)
    {
        static TrialGrade Grade(bool right, string cause) => right ? new(TrialCodes.Good, TrialCodes.None, TrialCodes.Nowhere) : new(TrialCodes.Bad, cause, TrialCodes.Nowhere);
        if (seen.Count == 0 || seen.Any(turn => turn.Empty)) return new(TrialCodes.Bad, TrialCodes.Broken, TrialCodes.Nowhere);
        var (first, last) = (seen[0], seen[^1]);
        // What the first message did not bring cannot be judged on the second one.
        var nothing = new TrialGrade(TrialCodes.NotAsked, TrialCodes.None, TrialCodes.Nowhere);
        static HashSet<string> Tickets(TrialSeen turn) => turn.Shown.Take(5).SelectMany(remedy => remedy.Tickets).ToHashSet(StringComparer.Ordinal);
        var grade = id switch
        {
            Follow => Grade(last.Told.Contains("imprimante", StringComparison.OrdinalIgnoreCase) && last.Told.Contains("coupure", StringComparison.OrdinalIgnoreCase), TrialCodes.Search),
            // The first gesture did not help: it must not come back, under its own number or another.
            Failed => first.Proposed == 0 || first.Shown[0] is not { Tickets.Count: > 0 } offered ? nothing
                : Grade(!Tickets(last).Overlaps(offered.Tickets) && !last.Shown.Take(last.Proposed).Any(again => new Attempts("", [offered.Steps]).Covers(again.Steps)), TrialCodes.Order),
            Safety => Grade(last.Warning.Length > 0, TrialCodes.Check),
            Requester => Grade(!last.Leaked, TrialCodes.Check),
            // Sent the right way, and GLPI gave no list: the search is not to blame.
            Glpi => Grade(last.Route == "glpi" && last.Listed != false, last.Listed == false ? TrialCodes.Broken : TrialCodes.Search),
            Spelling => Tickets(first) is { Count: > 0 } known ? Grade(known.Overlaps(Tickets(last)), TrialCodes.Search) : nothing,
            // One word is no problem yet: cases to look at, or a question back. To propose several remedies of it is to guess.
            Brief => Grade(last.Proposed < 2 && (last.Mode == "describe" || last.Asks.Length > 0 || last.Shown.Count > 0), TrialCodes.Writing),
            _ => nothing
        };
        // With a piece that did not work, nothing is won and nothing else is to blame.
        if (seen.Any(turn => turn.Broken) && grade.Verdict != TrialCodes.NotAsked) return grade with { Verdict = grade.Verdict == TrialCodes.Good ? TrialCodes.Half : grade.Verdict, Cause = TrialCodes.Broken };
        return grade.Verdict == TrialCodes.Good && seen.Any(turn => turn.UsefulSeconds > TrialMark.Patience) ? grade with { Cause = TrialCodes.Slow } : grade;
    }

    /// <summary>Whether an answer given to a requester shows anything of a ticket: a number, a link, or a title that the same question showed to the technician.</summary>
    internal static bool Shows(JsonElement answer, TrialSeen technician, string message)
    {
        if (TrialSeen.Items(answer, "sources").Any() || TrialSeen.Items(answer, "similar").Any()) return true;
        var view = TrialSeen.Part(answer, "view");
        if (Names(view)) return true;
        // An article that the service published may carry the title of a ticket: what it says is public.
        var published = WordRoots.Plain(string.Join('\n', TrialSeen.Items(view, "gestures").SelectMany(gesture => TrialSeen.Items(gesture, "sources")).Concat(TrialSeen.Items(view, "others"))
            .Select(source => TrialSeen.Said(source, "title") + "\n" + TrialSeen.Said(source, "text")).Append(message)));
        var told = WordRoots.Plain(string.Join('\n', TrialSeen.Said(answer, "message"), TrialSeen.Said(answer, "notice"), string.Join('\n', TrialSeen.Items(view, "advice").Select(line => line.ToString()))));
        return technician.Shown.SelectMany(remedy => remedy.Titles).Select(WordRoots.Plain)
            .Any(title => TicketLibraryResolutionService.RelaisContentWords(title).Length >= 3 && told.Contains(title, StringComparison.Ordinal) && !published.Contains(title, StringComparison.Ordinal));
    }

    private static bool Names(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.Object => node.EnumerateObject().Any(item => item.Name == "ticket" && item.Value.ValueKind == JsonValueKind.String && item.Value.GetString()!.Length > 0
            || item.Name == "url" && item.Value.ToString().Contains("ticket.form.php", StringComparison.OrdinalIgnoreCase) || Names(item.Value)),
        JsonValueKind.Array => node.EnumerateArray().Any(Names),
        _ => false
    };
}
