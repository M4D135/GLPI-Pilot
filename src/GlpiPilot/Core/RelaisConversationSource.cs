using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>A dated original event. Its attribution is part of the evidence, not an assertion that its content is true today.</summary>
public sealed record RelaisConversationSource(string Key, string ConversationId, string Title, string Role, DateTimeOffset At,
    string Text, string Revision, string Hash)
{
    public const string Prefix = "conversation:";
    private const string Captured = Prefix + "glpi:", Asked = ":user", Answered = ":assistant";
    public string CorrectionNotice { get; init; } = "";
    public string RevisionGraph { get; init; } = "";
    public string Label => Title + " · " + At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string EvidenceText => "Conversation « " + Title + " », " + At.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
        + (Role == "assistant" ? " · réponse proposée par l’assistant, résultat non confirmé" : " · déclaration de l’utilisateur, à replacer dans son contexte")
        + (CorrectionNotice.Length > 0 ? "\nRelation de correction : " + CorrectionNotice : "") + " :\n" + Text;

    /// <summary>The answer that was kept with a question. The journal gives both the same sources: what is tied to the answer has the rights of
    /// the question too.</summary>
    internal static string? AnswerTo(string key) => key.StartsWith(Captured, StringComparison.Ordinal) && key.EndsWith(Asked, StringComparison.Ordinal)
        ? key[..^Asked.Length] + Answered : null;
    /// <summary>What a question and its answer have in common.</summary>
    internal static string Exchange(string key) => !key.StartsWith(Captured, StringComparison.Ordinal) ? key
        : key.EndsWith(Asked, StringComparison.Ordinal) ? key[..^Asked.Length] : key.EndsWith(Answered, StringComparison.Ordinal) ? key[..^Answered.Length] : key;
    /// <summary>Among the messages that an exchange draws on, those it is tied to: the others come with them. The journal checks a message again
    /// along each of the ways that lead to it, and a second way would count twice at every exchange that follows.</summary>
    internal static IReadOnlySet<string> Ties(IEnumerable<string> keys, RelaisThread? past)
    {
        var drawn = keys.ToHashSet(StringComparer.Ordinal);
        return drawn.Where(key => past?.Carries(key) != true && !(AnswerTo(key) is { } answer && drawn.Contains(answer))).ToHashSet(StringComparer.Ordinal);
    }
}

internal sealed record RelaisConversationArchive(
    Func<string, CancellationToken, Task<IReadOnlyList<RelaisConversationSource>>> Search,
    Func<string, CancellationToken, Task<IReadOnlyList<RelaisConversationSource>>> Read,
    Func<IReadOnlyList<RelaisConversationSource>, CancellationToken, Task<bool>> Current);
