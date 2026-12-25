using System.Globalization;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

// The assistant of version 6: one question, one search, one short file of cases, one text to write, every sentence checked against the
// case it cites. The application decides what is read and what may be shown. The model chooses among what it was given, and writes. A
// model that is absent, slow or wrong takes nothing away from what the tickets say.

/// <summary>What is asked of the kept tickets, and what the person who asks may see of them.</summary>
internal sealed record LibraryQuestion(string Installation, string Message, Access Access)
{
    internal bool PublishedOnly => Access.PublishedOnly;
    /// <summary>What the person already said of the problem in this conversation, which widens the search, then what was answered and the question
    /// it ended with, which only the model reads. None of them gives a right.</summary>
    internal string Before { get; init; } = "";
    internal string Answered { get; init; } = "";
    internal string Asked { get; init; } = "";
    /// <summary>What this message adds to the problem, when it is not the message itself: nothing for « ça ne marche pas », the question and its
    /// answer for a « oui ».</summary>
    internal string? Adds { get; init; }
    /// <summary>The words of the house in this message, each with its usual name, from what the service taught the memory.</summary>
    internal IReadOnlyList<(string Said, string Means)> Words { get; init; } = [];
    /// <summary>What a person of the service wrote for the assistant to keep, and that concerns this message.</summary>
    internal IReadOnlyList<Guide> Notes { get; init; } = [];
    /// <summary>The gestures of the last answer, the first one first, when this message says that it did not help.</summary>
    internal IReadOnlyList<string> Offered { get; init; } = [];
    /// <summary>The tickets whose remedy was tried here without success. Then what a person noted for such a question another time: what worked, which
    /// goes first, and what did not help, which goes after the rest.</summary>
    internal IReadOnlyCollection<string> Tried { get; init; } = [];
    internal IReadOnlyCollection<string> Worked { get; init; } = [];
    internal IReadOnlyCollection<string> Failed { get; init; } = [];
    /// <summary>The ticket whose problem is asked about, when there is one.</summary>
    internal TicketInHand? Ticket { get; init; }
    /// <summary>The message as it was meant, when some of its words were misspelled. An engine that reads sentences is given both.</summary>
    internal string Meant { get; init; } = "";
    /// <summary>One word, which names a thing and says nothing of what is wrong with it.</summary>
    internal bool Bare { get; init; }
    /// <summary>The instruction that the words typed call for, which the person may have read already: whatever the ticket in hand says, the answer keeps it.</summary>
    internal string Alarm { get; init; } = "";
    /// <summary>What was proposed in this conversation, in the words that the person read.</summary>
    internal IReadOnlyList<RelaisStep> Proposed { get; init; } = [];
    internal string Searched => string.Join('\n', new[] { Before, Adds ?? Message, string.Join(", ", Words.Select(word => word.Means)) }.Where(part => part.Length > 0));
    internal string Asking => Meant.Length > 0 ? Searched + "\n" + Meant : Searched;
    /// <summary>What did not help, as it was told here: another ticket must not bring the same gesture back. « Ça ne marche pas » speaks of the gesture that
    /// it names, else of the first one.</summary>
    private IEnumerable<string> Unhelpful()
    {
        var said = new Attempts(Message);
        var last = Proposed.Where(step => Offered.Contains(step.Key)).ToList();
        var named = last.Where(step => said.Names(step.Text)).ToList();
        return Proposed.Where(step => Tried.Contains(step.Key)).Concat(named.Count > 0 ? named : last.Where(step => step.Key == Offered[0])).Select(step => step.Text);
    }
    /// <summary>What was tried: what the person says of it, what the ticket in hand says of it, and the remedies that did not help. What a settled ticket
    /// tells is what settled it.</summary>
    internal Attempts AllTried(IEnumerable<string>? refused = null) => new(Searched, [.. refused ?? [], .. Unhelpful()], Ticket is { Solved: false } open ? open.Steps : null, Ticket?.Refused);
    /// <summary>What the person typed, now and before: a ticket is written by anybody, and proves no address, no command and no number to call.</summary>
    internal string? Typed { get; init; }
}

/// <summary>Where a ticket says how it was settled: in its solution, or in a follow-up or a task that tells what was done.</summary>
internal enum RemedyProof { Solution, FollowUp }

/// <summary>One solved ticket that says how it was settled.</summary>
internal sealed record SolvedCase(TicketLibraryDocument Document, string Problem, string Remedy, RemedyProof Proof, string Section, IReadOnlySet<string> Words)
{
    internal string Key => Document.Key;
    internal string Id => Document.Seed.Ticket.Id;
    /// <summary>The title without what it says to the machine that reads it, as the problem and the remedy are.</summary>
    internal string Title { get; init; } = Safeguards.Title(Document.Seed).Text;
    internal DateTimeOffset? Date => RelaisTicketView.Solved(Document);
    /// <summary>The indexed passage of the solution, by which the page finds it again. None for a follow-up.</summary>
    internal TicketLibraryCitation? Citation { get; init; }
    /// <summary>This ticket held a sentence written for the machine that reads it. It was taken out.</summary>
    internal bool Ordered { get; init; }
}

/// <summary>One way this problem was settled: the closest ticket that says it, the others that say the same, and what the reranker thought
/// of it when it could read it.</summary>
internal sealed record KnownRemedy(SolvedCase Case, IReadOnlyList<SolvedCase> Also)
{
    internal float? Score { get; init; }
    /// <summary>How close its tickets are to the question in meaning, when the search could compare them.</summary>
    internal double? Meaning { get; init; }
    /// <summary>Its tickets give the code of an error, and the question gives another one. Two codes look alike to an engine that compares meanings, and
    /// they are two troubles.</summary>
    internal bool OtherCode { get; init; }
    /// <summary>Close to the question for the reranker. Another code of error is another trouble, unless it is sure all the same.</summary>
    internal bool Near => Score >= AssistantAnswer.Sure || Score >= AssistantAnswer.Close && !OtherCode;
    internal int Times => 1 + Also.Count;
    /// <summary>One of these tickets tells this remedy.</summary>
    internal bool ToldBy(IReadOnlyCollection<string> keys) => keys.Count > 0 && Also.Prepend(Case).Any(item => keys.Contains(item.Key));
}

/// <summary>A text written to help, which speaks of no particular ticket: a general sheet of the application, an article that the helpdesk
/// published in GLPI, with its address, or what a person of the service asked to keep.</summary>
internal sealed record Guide(string Key, string Title, string Answer)
{
    internal string Url { get; init; } = "";
    /// <summary>An article that the technicians keep among themselves in GLPI.</summary>
    internal bool Internal { get; init; }
    internal bool Note { get; init; }
    internal DateTimeOffset? Date { get; init; }
    internal static Guide Of(RelaisSheet sheet) => new(sheet.Key, sheet.Title, sheet.Answer);
    /// <summary>A sheet of the application: a few steps that somebody wrote with care.</summary>
    internal bool Sheet => Url.Length == 0 && !Note;

    // « … d'une clé USB 3. 3. Bluetooth »: a number that ends a sentence opens no step.
    private static readonly Regex Number = new(@"(?<=^|[.;:!?»)]\s)(\d{1,2})\. ", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    /// <summary>The steps of a text that numbers them in one line, « 1. … 2. … », without their numbers. What it says before the first is one of them.</summary>
    internal IReadOnlyList<string> Steps
    {
        get
        {
            var (steps, from, next) = (new List<string>(), 0, 1);
            foreach (Match number in Number.Matches(Answer))
            {
                if (number.Groups[1].Value != next.ToString(CultureInfo.InvariantCulture)) continue;
                if (Answer[from..number.Index].Trim() is { Length: > 0 } before) steps.Add(before);
                (from, next) = (number.Index + number.Length, next + 1);
            }
            if (Answer[from..].Trim() is { Length: > 0 } last) steps.Add(last);
            return steps;
        }
    }
}

/// <summary>Keeps, among the texts listed, those that speak of what is asked, the closest first.</summary>
internal delegate Task<IReadOnlyList<Guide>> GuideChoice(IReadOnlyList<Guide> listed, CancellationToken ct);

/// <summary>What the search brought back: the remedies, the closest first, the guides close enough, and the tickets that are close
/// but do not say how they were settled.</summary>
internal sealed record Findings(IReadOnlyList<KnownRemedy> Remedies, IReadOnlyList<Guide> Guides, IReadOnlyList<RelaisTicketMention> Silent, int Opened)
{
    /// <summary>The tickets read in GLPI during this question, and whether GLPI could be read when it was needed.</summary>
    internal int Live { get; init; }
    internal bool Unreachable { get; init; }
    /// <summary>The remedies that were tried here without success. They are not proposed again.</summary>
    internal IReadOnlyList<KnownRemedy> Dropped { get; init; } = [];
    /// <summary>The tickets not settled yet that tell the same problem. They prove nothing.</summary>
    internal IReadOnlyList<OpenCase> Ongoing { get; init; } = [];
    /// <summary>Those opened since yesterday, when there are too many of them for a chance. They are not listed twice.</summary>
    internal SharedTrouble? Shared { get; init; }
    /// <summary>At least one engine gave its opinion of them. Otherwise they are only close by their words.</summary>
    internal bool Judged => Remedies.Any(remedy => remedy.Score is not null);
    /// <summary>The remedies close to the question. Once the reranker has read the first ones, those it calls foreign are not, nor those too far down for it to
    /// read. It notes low a problem told in quite other words: when it calls them all foreign, the tickets that mean nearly the same stay near.</summary>
    internal IReadOnlyList<KnownRemedy> Near => !Judged ? Remedies : Remedies.Where(remedy => remedy.Near).ToList() is { Count: > 0 } near ? near
        : Remedies.Where(remedy => remedy.Score is not null && !remedy.OtherCode && remedy.Meaning >= AssistantAnswer.Same).Take(AssistantAnswer.Composed).ToList();
    /// <summary>When nothing is near, the remedy that comes closest in meaning. It is listed for the technician to compare: nothing is drawn from it.</summary>
    internal KnownRemedy? Closest => Near.Count > 0 ? null : Remedies.Where(remedy => remedy.Score is not null && !remedy.OtherCode && remedy.Meaning >= AssistantAnswer.Akin).MaxBy(remedy => remedy.Meaning);
    internal static readonly Findings None = new([], [], [], 0);
}

/// <summary>What the assistant may use for one question. Each one can be missing: the answer is then plainer, never empty.</summary>
internal sealed record AssistantTools
{
    /// <summary>The vector of a text, for the search by meaning.</summary>
    internal Func<string, CancellationToken, Task<byte[]?>>? Vector { get; init; }
    /// <summary>How far a message, given by its vector, leans to a danger rather than to an ordinary day. Null when nobody can say.</summary>
    internal Func<byte[], CancellationToken, Task<double?>>? Leaning { get; init; }
    /// <summary>One score for each passage, for a question. Null keeps the order of the search.</summary>
    internal Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? Rank { get; init; }
    internal RelaisWriter? Write { get; init; }
    /// <summary>What this computer found, before GLPI is read.</summary>
    internal Action<Findings>? Known { get; init; }
    /// <summary>What to do at once, as soon as the meaning of the message tells a danger. Null when nobody has to look for one.</summary>
    internal Action<string>? Danger { get; init; }
    /// <summary>The remedies found, before a word is written.</summary>
    internal Action<string>? Early { get; init; }
    /// <summary>The checked text so far, each time a line is complete.</summary>
    internal Action<string>? Written { get; init; }
    /// <summary>What the model thinks before it writes, each time it grows, when the person asked it to think. No case proves it, and it is no part of
    /// the answer. Never given to whoever asks as a requester.</summary>
    internal Action<string>? Thought { get; init; }
    /// <summary>What the page draws, each time a line is complete: first what the tickets say, then what the model writes.</summary>
    internal Action<AnswerView>? Drawn { get; init; }
    internal Action<InquiryStep>? Progress { get; init; }
    internal IReadOnlyList<RelaisSheet> Sheets { get; init; } = [];
    internal RelaisMeaningRun Meaning { get; init; } = new();
    /// <summary>Goes and reads in GLPI the solved tickets of this problem that this computer does not hold. The keys it holds already are
    /// given. It throws when GLPI cannot be read.</summary>
    internal Func<LibraryQuestion, IReadOnlySet<string>, CancellationToken, Task<IReadOnlyList<TicketLibraryDocument>>>? Elsewhere { get; init; }
    /// <summary>Goes and reads in GLPI the articles on this subject: for a requester, those that the helpdesk published; for a technician, the
    /// whole knowledge base. A reader that only gets extracts asks which ones to open. It throws when GLPI cannot be read.</summary>
    internal Func<LibraryQuestion, GuideChoice, CancellationToken, Task<IReadOnlyList<Guide>>>? Published { get; init; }
    /// <summary>The open tickets of the list that the application read last, for a technician.</summary>
    internal Func<IReadOnlyList<OpenCase>>? Listed { get; init; }
    /// <summary>The present hour, to compare with those that GLPI writes.</summary>
    internal DateTime Now { get; init; } = DateTime.Now;
    /// <summary>How long a technician waits for the articles once the solved tickets are ready.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>What the operator wrote about the service, for the instructions.</summary>
    internal string Service { get; init; } = "";
    /// <summary>What happened, for the private journal of this computer.</summary>
    internal Action<string, Func<object>>? Note { get; init; }
    /// <summary>The tickets that the search retained, for the measures of this question.</summary>
    internal Action<IEnumerable<string>>? Retained { get; init; }
}

/// <summary>The step in progress: its place in the inquiry, the same in words, and how far it went.</summary>
internal sealed record InquiryStep(string Stage, string Label)
{
    internal const string Search = "search", Read = "read", Live = "live", Compare = "compare", Write = "write", Text = "text";
    public int Count { get; init; }
    public int Total { get; init; }
    public string Ticket { get; init; } = "";
}

/// <summary>The answer as a text with its sources, the same as the page draws it, and all that the search found, in the order it was found.</summary>
internal sealed record AssistantReply(RelaisLocalAnswer Answer, AnswerView View, Findings Found);
