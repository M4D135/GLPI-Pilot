using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

// The assistant of version 6: one question, one search, one short file of cases, one text to write, every sentence checked against the
// case it cites. The application decides what is read and what may be shown. The model chooses among what it was given, and writes. A
// model that is absent, slow or wrong takes nothing away from what the tickets say.

/// <summary>What is asked of the kept tickets, and what the person who asks may see of them.</summary>
internal sealed record LibraryQuestion(string Installation, string Message)
{
    /// <summary>Only what the helpdesk published: no title, no number and no description of anybody's ticket.</summary>
    internal bool PublishedOnly { get; init; }
    /// <summary>What the conversation already said of the problem. It widens the search and gives no right.</summary>
    internal string Context { get; init; } = "";
    /// <summary>The tickets whose remedy was tried here without success.</summary>
    internal IReadOnlyCollection<string> Tried { get; init; } = [];
    internal string Searched => Context.Length == 0 ? Message : Context + "\n" + Message;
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

/// <summary>What the search brought back: the remedies, the closest first, the general sheets close enough, and the tickets that are close
/// but do not say how they were settled.</summary>
internal sealed record Findings(IReadOnlyList<KnownRemedy> Remedies, IReadOnlyList<RelaisSheet> Sheets, IReadOnlyList<RelaisTicketMention> Silent, int Opened);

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
}

/// <summary>The answer as the page shows it, and all that the search found, in the order it was found.</summary>
internal sealed record AssistantReply(RelaisLocalAnswer Answer, Findings Found);
