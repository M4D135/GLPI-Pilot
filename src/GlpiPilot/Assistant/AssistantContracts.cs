using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

// The assistant of version 6: one question, one search, one short file of cases, one text to write, every sentence checked against the
// case it cites. The application decides what is read and what may be shown. The model chooses among what it was given, and writes. A
// model that is absent, slow or wrong takes nothing away from what the tickets say.

/// <summary>What is asked of the kept tickets, and what the person who asks may see of them.</summary>
internal sealed record LibraryQuestion(string Installation, string Message, Access Access)
{
    internal bool PublishedOnly => Access.PublishedOnly;
    /// <summary>What the person already said of the problem in this conversation, which widens the search, and what was answered, which only the
    /// model reads. Neither gives a right.</summary>
    internal string Before { get; init; } = "";
    internal string Answered { get; init; } = "";
    /// <summary>What the words of the house in this message mean, from what the service taught the memory.</summary>
    internal IReadOnlyList<string> Meant { get; init; } = [];
    /// <summary>The tickets whose remedy was tried here without success, and those whose remedy worked for such a question.</summary>
    internal IReadOnlyCollection<string> Tried { get; init; } = [];
    internal IReadOnlyCollection<string> Worked { get; init; } = [];
    internal string Searched => string.Join('\n', new[] { Before, Message, string.Join(", ", Meant) }.Where(part => part.Length > 0));
}

/// <summary>Where a ticket says how it was settled: in its solution, or in a follow-up or a task that tells what was done.</summary>
internal enum RemedyProof { Solution, FollowUp }

/// <summary>One solved ticket that says how it was settled.</summary>
internal sealed record SolvedCase(TicketLibraryDocument Document, string Problem, string Remedy, RemedyProof Proof, string Section, IReadOnlySet<string> Words)
{
    internal string Key => Document.Key;
    internal string Id => Document.Seed.Ticket.Id;
    internal string Title => Document.Seed.Title;
    internal DateTimeOffset? Date => Document.Seed.LastModifiedAt;
    /// <summary>The indexed passage of the solution, by which the page finds it again. None for a follow-up.</summary>
    internal TicketLibraryCitation? Citation { get; init; }
}

/// <summary>One way this problem was settled: the closest ticket that says it, the others that say the same, and what the reranker thought
/// of it when it could read it.</summary>
internal sealed record KnownRemedy(SolvedCase Case, IReadOnlyList<SolvedCase> Also)
{
    internal float? Score { get; init; }
    internal int Times => 1 + Also.Count;
}

/// <summary>A text written to help, which speaks of no particular ticket: a general sheet of the application, or an article that the helpdesk
/// published in GLPI, with its address.</summary>
internal sealed record Guide(string Key, string Title, string Answer)
{
    internal string Url { get; init; } = "";
    internal static Guide Of(RelaisSheet sheet) => new(sheet.Key, sheet.Title, sheet.Answer);
}

/// <summary>What the search brought back: the remedies, the closest first, the guides close enough, and the tickets that are close
/// but do not say how they were settled.</summary>
internal sealed record Findings(IReadOnlyList<KnownRemedy> Remedies, IReadOnlyList<Guide> Guides, IReadOnlyList<RelaisTicketMention> Silent, int Opened)
{
    /// <summary>The tickets read in GLPI during this question, and whether GLPI could be read when it was needed.</summary>
    internal int Live { get; init; }
    internal bool Unreachable { get; init; }
    /// <summary>At least one engine gave its opinion of them. Otherwise they are only close by their words.</summary>
    internal bool Judged => Remedies.Any(remedy => remedy.Score is not null);
    /// <summary>The remedies close to the question. Once the reranker has read the first ones, those it calls foreign are not, nor those too far down for it to read.</summary>
    internal IReadOnlyList<KnownRemedy> Near => Judged ? Remedies.Where(remedy => remedy.Score >= AssistantAnswer.Close).ToList() : Remedies;
    internal static readonly Findings None = new([], [], [], 0);
}

/// <summary>What the assistant may use for one question. Each one can be missing: the answer is then plainer, never empty.</summary>
internal sealed record AssistantTools
{
    /// <summary>The vector of a text, for the search by meaning.</summary>
    internal Func<string, CancellationToken, Task<byte[]?>>? Vector { get; init; }
    /// <summary>One score for each passage, for a question. Null keeps the order of the search.</summary>
    internal Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? Rank { get; init; }
    internal RelaisWriter? Write { get; init; }
    /// <summary>The remedies found, before a word is written.</summary>
    internal Action<string>? Early { get; init; }
    /// <summary>The checked text so far, each time a line is complete.</summary>
    internal Action<string>? Written { get; init; }
    /// <summary>The step in progress, in the words of the page.</summary>
    internal Action<string>? Progress { get; init; }
    internal IReadOnlyList<RelaisSheet> Sheets { get; init; } = [];
    internal RelaisMeaningRun Meaning { get; init; } = new();
    /// <summary>Goes and reads in GLPI the solved tickets of this problem that this computer does not hold. The keys it holds already are
    /// given. It throws when GLPI cannot be read.</summary>
    internal Func<LibraryQuestion, IReadOnlySet<string>, CancellationToken, Task<IReadOnlyList<TicketLibraryDocument>>>? Elsewhere { get; init; }
    /// <summary>Goes and reads in GLPI the articles that the helpdesk published on this subject. It throws when GLPI cannot be read.</summary>
    internal Func<LibraryQuestion, CancellationToken, Task<IReadOnlyList<Guide>>>? Published { get; init; }
    /// <summary>What the operator wrote about the service, for the instructions.</summary>
    internal string Service { get; init; } = "";
    /// <summary>What happened, for the private journal of this computer.</summary>
    internal Action<string, Func<object>>? Note { get; init; }
    /// <summary>The tickets that the search retained, for the measures of this question.</summary>
    internal Action<IEnumerable<string>>? Retained { get; init; }
}

/// <summary>The answer as the page shows it, and all that the search found, in the order it was found.</summary>
internal sealed record AssistantReply(RelaisLocalAnswer Answer, Findings Found);
