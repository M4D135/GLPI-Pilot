using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Store only a one-way proof on the existing KBZA exchange. No extra event,
    // free memory, ticket text or parallel retention path is created.
    private const string KbzaSolutionKey = "solution:v1:";
    private sealed class KbzaTicketTurn(long revision, string profile, string audience, bool learning)
    {
        internal readonly long Revision = revision;
        internal readonly string Profile = profile, Audience = audience;
        internal readonly bool Learning = learning;
        internal bool PrimaryRecallStarted, Closed;
        internal readonly Dictionary<string, RelaisLiveDetail> Read = new(StringComparer.Ordinal);
        internal readonly List<(RelaisLiveDetail Detail, string Passage)> Solutions = [];
    }
    private readonly AsyncLocal<KbzaTicketTurn?> _kbzaTicketTurn = new();

    private bool CurrentKbzaTicketTurn(KbzaTicketTurn turn) =>
        !turn.Closed && !SessionLocked && !ConversationOnly && !KbzaSimulation && turn.Revision == Revision &&
        turn.Profile == Settings.ActiveSourceId && turn.Audience == CurrentAudience;

    private IReadOnlyList<(RelaisLiveDetail Detail, string Passage)> RelaisKbzaSolutions =>
        _kbzaTicketTurn.Value is { } turn && CurrentKbzaTicketTurn(turn) &&
        _relaisExecution.Value is { KbzaConfirmed: true } && Observation is not null
            ? turn.Solutions.Where(s => !RelaisRecall.Leaves(_relaisRecall.Value,
                RelaisTicketKey(s.Detail.Id, s.Detail.Url))).ToArray() : [];

    private void ObserveKbzaTicketRead(RelaisConversation chat, RelaisLiveDetail detail)
    {
        if (_kbzaTicketTurn.Value is not { Learning: true } turn || !CurrentKbzaTicketTurn(turn) ||
            chat.Revision != turn.Revision || chat.Audience != turn.Audience || chat.Profile != turn.Profile ||
            chat.Scope.Length == 0 || chat.Scope != detail.Scope || chat.Installation != ObjectIdentity.Installation(detail.Url)) return;
        // A subsequent read, including a withdrawal, supersedes any previous observation.
        turn.Read.Remove(detail.Id);
        if (turn.Read.Count < 40 && detail.StableScope.Length > 0 && detail.Reserve.Length == 0)
            turn.Read[detail.Id] = detail with { Document = null, Evidence = detail.Evidence.Where(KbzaEligibleSolution).ToArray() };
    }

    // GLPI has no private solution: like an unmarked follow-up, it is seen with its ticket. Only a technician learns from it.
    private static bool KbzaEligibleSolution(RelaisLiveEvidence block) =>
        block is { VerifiedRemedy: true, Visibility: "" or "Publique", Reserve.Length: 0, Body.Length: > 0 } &&
        (block.IsSolution || block.HistoryResolution && block.SessionHistory) &&
        (block.Confirmation is null || RelaisMemorySecrets.Found(block.Confirmation.Text) is null) &&
        block.Text.Length > 0 && !RelaisAdministrativeClosure.Only(block.Body) &&
        !LiveRetryFeedback(block.Body) && RelaisMemorySecrets.Found(block.Text) is null && RelaisMemorySecrets.Found(block.Body) is null;

    private static string KbzaSolutionHash(string profile, string audience, RelaisLiveDetail detail, RelaisLiveEvidence block) =>
        RelaisMemoryRules.Fingerprint(JsonSerializer.Serialize(new
        {
            profile, audience, detail.StableScope, detail.Id, detail.Url, block.Date, block.Event, block.Author, block.Text, block.Body
        }) + (block.Confirmation is null ? "" : JsonSerializer.Serialize(block.Confirmation)));

    private static KbzaSource KbzaLiveSource(KbzaSource source, RelaisAgentCitation citation, KbzaTicketTurn? turn, string eventHash)
    {
        if (turn is not { Learning: true } || source.Ticket.Length == 0 || source.Document.Length > 0 ||
            source.Conversation.Length > 0 || !citation.VerifiedSolution ||
            citation.Context is not { Private: false, Reserve.Length: 0, Anchor.Length: > 0 } context ||
            !turn.Read.TryGetValue(citation.TicketId, out var detail) || detail.Url != citation.Url || detail.Reserve.Length > 0)
            return source;
        var evidence = detail.Evidence.FirstOrDefault(e => e.Body == context.Anchor && e.Date == context.Date && e.Event == context.Event &&
            e.Confirmation == context.Confirmation &&
            (e.Text.Contains(citation.Text, StringComparison.Ordinal) || e.Body.Contains(citation.Text, StringComparison.Ordinal)));
        if (evidence is null || citation.Text.Length == 0) return source;
        // The bridge hides the opaque help field in user-facing results and
        // propagates it to every descendant for its next visibility check.
        return source with { Key = KbzaSolutionKey + source.Key,
            Help = eventHash + "|" + KbzaSolutionHash(turn.Profile, turn.Audience, detail, evidence) };
    }

    private sealed record KbzaSolutionMatch(RelaisLiveDetail Detail, string Passage, string EventHash);
    private sealed class KbzaSolutionMatches : Dictionary<string, List<KbzaSolutionMatch>> { }

    private async Task<KbzaSolutionMatch?> VerifyKbzaSolutionAsync(RelaisKbzaScope scope, JsonElement source, bool live,
        RelaisSight sight, Dictionary<string, RelaisLiveDetail?> checkedTickets, CancellationToken ct)
    {
        if (!live || scope.Public || ConversationOnly || SessionLocked || KbzaSimulation ||
            Text(source, "document", 3000).Length > 0 || Text(source, "conversation", 3000).Length > 0 ||
            Text(source, "help", 3000).Split('|') is not [var turn, var digest] || turn.Length != 64 || digest.Length != 64 ||
            scope.Installation != ObjectIdentity.Installation(Settings.PortalUrl)) return null;
        var ticket = Text(source, "ticket", 3000);
        var id = ticket[(ticket.LastIndexOf(':') + 1)..];
        if (id.Length is < 1 or > 20 || !id.All(char.IsAsciiDigit) || id[0] == '0' ||
            ticket != RelaisTicketKey(id, Settings.PortalUrl)) return null;
        if (!checkedTickets.TryGetValue(ticket, out var detail))
        {
            if (sight.Checks >= RelaisMemoryThresholds.Checks) { sight.Skipped++; return null; }
            sight.Checks++;
            checkedTickets[ticket] = null;
            var expected = sight.Scope.Length > 0 ? sight.Scope : FindRelaisConversation(sight.Conversation)?.Scope ?? "";
            try
            {
                detail = await ReadRememberedRelaisAsync(id, expected, ct).ConfigureAwait(false);
                if (detail.Scope.Length == 0 || detail.Id != id || RelaisTicketKey(id, detail.Url) != ticket) return null;
                if (expected.Length > 0 && expected != detail.Scope)
                    throw new RelaisScopeChangedException("Les droits ont changé pendant la vérification d’une solution.");
                sight.Scope = detail.Scope;
                checkedTickets[ticket] = detail;
            }
            catch (RelaisScopeChangedException) { sight.ScopeChanged = true; throw; }
            catch (Exception error) when (RelaisRecall.Unreadable(error) || error is TimeoutException)
            { ct.ThrowIfCancellationRequested(); return null; }
        }
        if (detail is null || detail.Scope != sight.Scope || detail.StableScope.Length == 0 || detail.Reserve.Length > 0) return null;
        foreach (var block in detail.Evidence)
            if (block.VerifiedRemedy && KbzaSolutionHash(Settings.ActiveSourceId, CurrentAudience, detail, block) == digest &&
                KbzaEligibleSolution(block)) return new(detail, block.Text, turn);
        return null;
    }
}
