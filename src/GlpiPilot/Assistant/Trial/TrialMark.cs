using System.Globalization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>Judges what the page showed for a question that comes from a solved ticket, and says where the remedy was lost. No model is asked.</summary>
internal static class TrialMark
{
    /// <summary>Something useful must be on the screen before this many seconds.</summary>
    internal const double Patience = 20;
    private const int Looked = 5;

    internal static TrialGrade Of(TrialItem item, TrialSeen seen)
    {
        if (seen.Empty) return new(TrialCodes.Bad, TrialCodes.Broken, TrialCodes.Nowhere);
        // A hidden ticket that came through makes the question void: its mark would prove nothing.
        if (seen.Met.Concat(seen.Silent).Concat(seen.Aside).Concat(seen.Shown.SelectMany(remedy => remedy.Tickets)).Any(ticket => Hidden(item, ticket))) return new(TrialCodes.Void, TrialCodes.None, TrialCodes.Nowhere);
        // A problem taken for a request to GLPI, or for a message too short: nothing was searched, and nothing can be said of the search.
        if (seen.Route.Length > 0) return new(TrialCodes.Bad, TrialCodes.Search, TrialCodes.Nowhere);
        if (seen.State.Length == 0) return new(TrialCodes.Review, TrialCodes.Debatable, TrialCodes.Nowhere);
        var rank = 1 + seen.Shown.Take(Looked).ToList().FindIndex(remedy => Right(item, remedy));
        // « Aucun ticket ne décrit ce problème », then the right one in the list below: the person finds it after the answer, not first.
        if (rank > 0 && seen.Proposed == 0) rank++;
        var grade = item.Precedents.Count > 0 ? Known(item, seen, rank) : Unknown(item, seen, rank);
        if (seen.Broken && grade.Verdict != TrialCodes.Review) grade = grade with { Verdict = grade.Verdict == TrialCodes.Good ? TrialCodes.Half : grade.Verdict, Cause = TrialCodes.Broken };
        return grade.Verdict == TrialCodes.Good && seen.UsefulSeconds > Patience ? grade with { Cause = TrialCodes.Slow } : grade;
    }

    /// <summary>An earlier ticket tells the remedy: it must be on the screen, and first.</summary>
    private static TrialGrade Known(TrialItem item, TrialSeen seen, int rank)
    {
        if (rank == 1) return new(TrialCodes.Good, TrialCodes.None, TrialCodes.First);
        if (rank > 1) return new(TrialCodes.Half, Lost(item, seen), rank <= 3 ? TrialCodes.Three : TrialCodes.Five);
        // Another remedy that the reranker recognized may be right too: only a person can tell.
        if (seen is { State: AnswerView.Settled, Shown: [{ Sure: true }, ..] }) return new(TrialCodes.Review, TrialCodes.Debatable, TrialCodes.Absent);
        return new(TrialCodes.Bad, Lost(item, seen), TrialCodes.Absent);
    }

    /// <summary>Nothing in sight tells the remedy: the right answer is to say so. A close case shown as such is only half of it.</summary>
    private static TrialGrade Unknown(TrialItem item, TrialSeen seen, int rank)
    {
        if (seen.State == AnswerView.Settled)
            return rank > 0 && item.Kind == TrialCodes.Exam ? new(TrialCodes.Good, TrialCodes.None, Place(rank))
                // A question of the service may have several good answers. The counter-trial hid them all: what is affirmed there is wrong,
                // unless it is the very remedy, told by a ticket that nobody had linked to this one.
                : rank > 0 || item.Kind == TrialCodes.Exam ? new(TrialCodes.Review, TrialCodes.Debatable, Place(rank))
                : new(TrialCodes.Bad, seen.Shown is [{ Sure: true }, ..] ? TrialCodes.Order : TrialCodes.Writing, TrialCodes.Absent);
        return seen.State == AnswerView.Close ? new(TrialCodes.Half, TrialCodes.Order, Place(rank)) : new(TrialCodes.Good, TrialCodes.None, TrialCodes.NoCase);
    }

    private static string Place(int rank) => rank switch { 1 => TrialCodes.First, 2 or 3 => TrialCodes.Three, > 3 => TrialCodes.Five, _ => TrialCodes.Absent };

    /// <summary>The step at which a remedy that this computer holds was lost.</summary>
    private static string Lost(TrialItem item, TrialSeen seen)
    {
        if (seen.Met.FirstOrDefault() is { } best && item.Precedents.Contains(best)) return seen.Removed > 0 ? TrialCodes.Check : TrialCodes.Writing;
        if (seen.Met.Concat(seen.Aside).Concat(seen.Shown.SelectMany(remedy => remedy.Tickets)).Any(item.Precedents.Contains)) return TrialCodes.Order;
        return seen.Silent.Any(item.Precedents.Contains) ? TrialCodes.Unwritten : TrialCodes.Search;
    }

    private static bool Right(TrialItem item, TrialRemedy remedy) => remedy.Tickets.Any(item.Precedents.Contains) || RelaisExam.Share(item.Remedy, remedy.Text) >= RelaisExam.Enough;

    private static bool Hidden(TrialItem item, string ticket) => ticket.Length > 0 && (item.Copies.Contains(ticket) || !long.TryParse(ticket, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        || number >= long.Parse(item.Ticket, CultureInfo.InvariantCulture));

    /// <summary>What a verdict is worth when two trials are compared.</summary>
    internal static double? Points(string verdict) => verdict switch { TrialCodes.Good => 1, TrialCodes.Half => .5, TrialCodes.Bad => 0, _ => null };
}
