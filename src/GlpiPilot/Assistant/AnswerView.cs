using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>One way to settle the problem, as it is told: what the model wrote of it, or the words of its ticket.</summary>
internal sealed record Gesture(IReadOnlyList<CasePiece> From, IReadOnlyList<string> Steps, bool Written)
{
    internal float Score => From.Max(piece => piece.Remedy?.Score ?? float.MinValue);
    /// <summary>What was noted here of this gesture, another time, for such a question.</summary>
    internal string Past { get; init; } = "";
}

/// <summary>An answer in parts. The text of the message and what the page draws are both made from them, and so never say two different things.</summary>
internal sealed record AnswerParts(string State, string Heading, IReadOnlyList<Gesture> Gestures)
{
    internal IReadOnlyList<string> Advice { get; init; } = [];
    internal IReadOnlyList<string> Cautions { get; init; } = [];
    internal string Question { get; init; } = "";
    /// <summary>The pieces cited, in the order in which the text cites them: the first is source 1.</summary>
    internal List<CasePiece> Cited => Gestures.SelectMany(gesture => gesture.From).Distinct().ToList();
}

/// <summary>What the page draws of an answer, and of the work behind it: facts, in a fixed vocabulary. The words around them belong to the page.</summary>
internal sealed record AnswerView(string State)
{
    /// <summary>Settled before in this way; close cases only; a text of help; nothing known; all that is known was already tried; a security alert; the
    /// problems known of a thing that the message only names; a ticket still open, told in a few lines.</summary>
    internal const string Settled = "settled", Close = "close", Help = "help", Nothing = "nothing", Tried = "tried", Alert = "alert", Choice = "choice", Told = "told";

    public IReadOnlyList<ViewGesture> Gestures { get; init; } = [];
    /// <summary>What the model advises by itself: no ticket proves it.</summary>
    public IReadOnlyList<string> Advice { get; init; } = [];
    public IReadOnlyList<string> Cautions { get; init; } = [];
    public string Question { get; init; } = "";
    public string Warning { get; init; } = "";
    /// <summary>The name that was asked about, and that nothing general explains. The sources are then what speaks of it here.</summary>
    public string Named { get; init; } = "";
    /// <summary>The close cases that the answer does not cite, each with its remedy.</summary>
    public IReadOnlyList<ViewSource> Others { get; init; } = [];
    /// <summary>The tickets not settled yet that tell the same problem. They prove nothing: the page shows them apart.</summary>
    public IReadOnlyList<ViewOpen> Ongoing { get; init; } = [];
    /// <summary>Many people have had this problem since yesterday: it is perhaps common to all of them. The page says it before anything else.</summary>
    public ViewShared? Shared { get; init; }
    /// <summary>What the tickets already say, shown while the model reads and writes.</summary>
    public bool Draft { get; init; }
    /// <summary>The ticket whose problem is asked about, when there is one.</summary>
    public ViewTicket? About { get; init; }
    public ViewWork? Work { get; init; }

    /// <summary>The parts of an answer as the page draws them.</summary>
    internal static AnswerView Of(AnswerParts parts, bool draft = false) => new(parts.State)
    {
        Gestures = parts.Gestures.Select(gesture => new ViewGesture(gesture.From[0].Key, gesture.Steps, gesture.From.Select(ViewSource.Of).ToList())
        { Written = gesture.Written, Sure = gesture.Score >= AssistantAnswer.Sure, Times = gesture.From.Sum(piece => piece.Remedy?.Times ?? 0), Past = gesture.Past }).ToList(),
        Advice = parts.Advice, Cautions = parts.Cautions, Question = parts.Question, Draft = draft
    };
}

/// <summary>One gesture. The key is the one under which the memory keeps that it worked, or did not. Sure: the reranker recognized the problem.</summary>
internal sealed record ViewGesture(string Key, IReadOnlyList<string> Steps, IReadOnlyList<ViewSource> Sources)
{
    /// <summary>It worked for such a question, or did not help.</summary>
    internal const string Worked = "worked", Failed = "failed";
    public int Times { get; init; }
    public string Past { get; init; } = "";
    public bool Sure { get; init; }
    public bool Written { get; init; }
}

/// <summary>Where a gesture comes from, with the exact text it was read in.</summary>
internal sealed record ViewSource(string Key, string Kind, string Title, string Text)
{
    /// <summary>The solution of a ticket; a follow-up that tells what was done; an article of the portal; a sheet of the application; a note of the service.</summary>
    internal const string Solution = "solution", FollowUp = "followup", Article = "article", Sheet = "sheet", Note = "note";
    private const int Longest = 1200;

    public string Ticket { get; init; } = "";
    public string Url { get; init; } = "";
    public string Problem { get; init; } = "";
    public DateTimeOffset? Date { get; init; }
    /// <summary>The other tickets settled in the same way.</summary>
    public IReadOnlyList<ViewTicket> Also { get; init; } = [];

    internal static ViewSource Of(CasePiece piece) => piece.Remedy is { } remedy ? Of(remedy) : Of(piece.Guide!);

    internal static ViewSource Of(Guide guide) => new(guide.Key, guide.Note ? Note : guide.Url.Length > 0 ? Article : Sheet, guide.Title, RelaisVectors.Cut(guide.Answer, Longest)) { Url = guide.Url, Date = guide.Date };

    internal static ViewSource Of(KnownRemedy remedy) => new(remedy.Case.Key, remedy.Case.Proof == RemedyProof.Solution ? Solution : FollowUp, remedy.Case.Title, RelaisVectors.Cut(remedy.Case.Remedy, Longest))
    {
        Ticket = remedy.Case.Id, Url = remedy.Case.Document.Seed.Ticket.Url, Problem = RelaisVectors.Cut(remedy.Case.Problem, Longest), Date = remedy.Case.Date,
        Also = remedy.Also.Select(item => new ViewTicket(item.Id, item.Title, item.Document.Seed.Ticket.Url)).ToList()
    };
}

internal sealed record ViewTicket(string Ticket, string Title, string Url);

/// <summary>A ticket still open, its state, and when GLPI showed it. Listed: the list of the application holds it, and opens it.</summary>
internal sealed record ViewOpen(string Key, string Ticket, string Title, string Url, string Status)
{
    public DateTimeOffset? Seen { get; init; }
    public bool Listed { get; init; }
    /// <summary>When it was opened, at the hour that GLPI writes.</summary>
    public DateTime? Opened { get; init; }
    internal static ViewOpen Of(OpenCase item) => new(item.Key, item.Ticket.Id, item.Title, item.Ticket.Url, item.Status) { Seen = item.Seen, Listed = item.Listed, Opened = item.Opened };
}

/// <summary>How many tickets opened since yesterday tell this problem, when the first one was, and the first of them.</summary>
internal sealed record ViewShared(int Count, DateTime Since, IReadOnlyList<ViewOpen> Tickets)
{
    private const int Shown = 6;
    internal static ViewShared? Of(SharedTrouble? shared) => shared is null ? null : new(shared.Cases.Count, shared.Since, shared.Cases.Take(Shown).Select(ViewOpen.Of).ToList());
}

/// <summary>The work behind an answer: what was read, what was set aside and why, and what was taken out of the text of the model.</summary>
internal sealed record ViewWork(int Read, int Live, int Remedies)
{
    /// <summary>The model wrote it; it failed; there is none; there was nothing to write.</summary>
    internal const string Wrote = "wrote", Failed = "failed", Absent = "absent", Spared = "spared";

    public string Model { get; init; } = Absent;
    public IReadOnlyList<ViewAside> Aside { get; init; } = [];
    public IReadOnlyList<ViewRemoved> Removed { get; init; } = [];
    /// <summary>The model reached its limit before it ended: only its whole sentences were read.</summary>
    public bool Cut { get; init; }
    /// <summary>GLPI could not be read when it was needed.</summary>
    public bool Unreachable { get; init; }
    /// <summary>A ticket held a sentence that spoke to the assistant. It was not followed.</summary>
    public bool Ordered { get; init; }
}

/// <summary>A ticket that was read and is not proposed: it does not say how it was settled, it speaks of something else, or its remedy was already tried.</summary>
internal sealed record ViewAside(string Ticket, string Title, string Url, string Reason)
{
    internal const string Silent = "silent", Far = "far", Tried = "tried";
}

internal sealed record ViewRemoved(string Text, string Reason);
