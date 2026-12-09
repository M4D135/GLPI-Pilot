using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>A dated original event. Its attribution is part of the evidence, not an assertion that its content is true today.</summary>
public sealed record RelaisConversationSource(string Key, string ConversationId, string Title, string Role, DateTimeOffset At,
    string Text, string Revision, string Hash)
{
    public const string Prefix = "conversation:";
    public string CorrectionNotice { get; init; } = "";
    public string RevisionGraph { get; init; } = "";
    public string Label => Title + " · " + At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string EvidenceText => "Conversation « " + Title + " », " + At.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
        + (Role == "assistant" ? " · réponse proposée par l’assistant, résultat non confirmé" : " · déclaration de l’utilisateur, à replacer dans son contexte")
        + (CorrectionNotice.Length > 0 ? "\nRelation de correction : " + CorrectionNotice : "") + " :\n" + Text;
}

internal sealed record RelaisConversationArchive(
    Func<string, CancellationToken, Task<IReadOnlyList<RelaisConversationSource>>> Search,
    Func<string, CancellationToken, Task<IReadOnlyList<RelaisConversationSource>>> Read,
    Func<IReadOnlyList<RelaisConversationSource>, CancellationToken, Task<bool>> Current);
