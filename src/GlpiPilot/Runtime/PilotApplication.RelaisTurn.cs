using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private readonly AsyncLocal<RelaisTurnTiming?> _relaisTiming = new();
    private sealed class RelaisTurnTiming
    {
        internal RelaisConversation? ActiveChat { get; set; }
        internal DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
        internal object? Sample { get; private set; }
        // Count only the first actual inference of a question. Additional calls of a long turn
        // must never turn a single cold start into a sample of several hot questions.
        internal void Record(string engine, bool cold, double loadMs, double totalMs)
        {
            if (!double.IsFinite(loadMs) || !double.IsFinite(totalMs) || totalMs <= 0 || cold && loadMs <= 0) return;
            Sample ??= new { engine, cold, loadMs = cold ? Math.Round(loadMs, 1) : 0, totalMs = Math.Round(totalMs, 1) };
        }
    }

    private async Task<object?> AskRelaisWithTurnAsync(JsonElement args, CancellationToken ct)
    {
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        _lastInterrupted = null;
        var question = Text(args, "question", 2000).Trim();
        if (!args.TryGetProperty("branchRefs", out _) && RelaisDocumentsOnly(DashboardService.Normalize(question)))
        {
            // The same exclusion applies to a direct bridge call, before history or a memory
            // reference could cause an incidental GLPI lookup.
            RequireRelaisDocuments();
            return await AskWithComponentsAsync(args, async () =>
            {
                var documents = RelaisDocumentsForTalk(args, "live") ?? throw new InvalidOperationException("Activez les documents pour cette recherche sans GLPI.");
                var talk = RelaisAgentTalk();
                var matches = await documents.SearchAsync(question, await RelaisAnswer.VectorAsync(talk, question, ct), ct, talk.Meaning, rank: talk.Rank);
                var sources = matches.Select(m => RelaisDocumentPiece(m.Source).Source).ToList();
                if (!await documents.CurrentAsync(matches.Select(m => m.Source), ct)) throw new InvalidOperationException("Les documents ont changé.");
                RequireRelaisDocuments();
                await TrackGuidesAsync(question, matches.Select(m => m.Source.DocumentId).ToArray(), sources.Count == 0, ct);
                return new { conversationId = "", mode = "written", sources, steps = Array.Empty<RelaisAgentStep>(), hasMore = false,
                    answer = sources.Count > 0 ? "Passages des documents de ce poste uniquement." : "Aucun passage correspondant dans les documents de ce poste.",
                    points = sources.Select(s => new RelaisLocalPoint(s.Key, s.Text, []) { Document = s.Document }) };
            }, ct).ConfigureAwait(false);
        }
        var previous = _relaisTiming.Value;
        var id = Text(args, "conversationId", 64);
        var timing = new RelaisTurnTiming { ActiveChat = id.Length == 0 ? null : FindRelaisConversation(id) };
        _relaisTiming.Value = timing;
        var proof = _relaisActionProof;
        try
        {
            using var observe = ConversationOnly || RelaisLocalModel.Observed ? null :
                RelaisLocalModel.Observe(m => timing.Record(m.Resident ? "Résident" : "Processus court", m.Loaded, m.LoadMs, m.TotalMs));
            var answer = await AskWithChatPolicyAsync(args, live: true, AskRelaisAgentAsync, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (timing.ActiveChat is { } chat && ReferenceEquals(chat, FindRelaisConversation(chat.Id)))
            {
                chat.LastUse = DateTimeOffset.UtcNow;
                // A long CPU decode is not user inactivity. Only pending IDs
                // can be resumed later, never extend the native GLPI cursor.
                if (chat.PendingReads.Count > 0 && chat.ResumeScope == chat.Scope && chat.ResumeUntil >= timing.Started)
                {
                    if (chat.ResumeUntil <= chat.LastUse) chat.ResumePage = null;
                    chat.ResumeUntil = chat.LastUse.AddMinutes(10);
                    if (!RelaisPublic && !ConversationOnly && chat.CanResume && answer is JsonObject result &&
                        result["conversationId"]?.GetValue<string>() == chat.Id && result["action"] is null &&
                        result["ticketDraft"] is null && chat.ResumeIncident.Length > 0)
                    {
                        result["resume"] = true;
                        result["hasMore"] = true;
                        result["searchIncomplete"] = true;
                    }
                }
            }
            if (!ConversationOnly && answer is JsonObject node && timing.Sample is { } sample)
                node["timing"] = JsonSerializer.SerializeToNode(sample, RelaisJson);
            return answer;
        }
        catch
        {
            if (_relaisActionProof is { } prepared && prepared != proof)
            {
                _workplacePreviews.Remove(prepared.Token);
                _relaisActionProof = null;
            }
            throw;
        }
        finally { timing.ActiveChat = null; _relaisTiming.Value = previous; }
    }

    // Only the last cancelled request, briefly and in memory. No draft, summary, preview,
    // conversation text or memory is part of this receipt. Revalidate each exact block on opt-in.
    private sealed record InterruptedRelaisRead(string Request, string Installation, string Profile, string Audience, long Revision,
        string Scope, DateTimeOffset Expires, RelaisAgentCitation[] Sources);
    private volatile InterruptedRelaisRead? _lastInterrupted;
    private void SaveInterruptedRelais(RelaisConversation chat, string request, int first)
    {
        if (request.Length == 0 || chat.Audience == "user" || chat.Scope.Length == 0 || SessionLocked || chat.Revision != Revision) return;
        var verified = chat.Citations.Where(c => NumberRelaisSource(c) > first && c.TicketId.Length > 0 &&
            c.Context is { Anchor.Length: > 0, Reserve.Length: 0, Private: false } && c.Context.Anchor.Contains(c.Text, StringComparison.Ordinal))
            .DistinctBy(c => (c.TicketId, c.Text)).Take(12).ToArray();
        if (verified.Length == 0) return;
        _lastInterrupted = new(request, chat.Installation, chat.Profile, chat.Audience, Revision, chat.Scope, DateTimeOffset.UtcNow.AddMinutes(5), verified);
        if (SessionLocked) _lastInterrupted = null;
    }
    private async Task<object?> RecoverRelaisAsync(JsonElement args, CancellationToken ct)
    {
        var request = Text(args, "requestId", 80);
        if (Flag(args, "dropPreview") && _relaisActionProof is { } pending)
        {
            _workplacePreviews.Remove(pending.Token);
            _relaisActionProof = null;
        }
        if (_lastInterrupted is not { } batch || batch.Request != request) return new { count = 0 };
        if (Flag(args, "discard")) { _lastInterrupted = null; return new { count = 0 }; }
        bool Valid() => _lastInterrupted == batch && !SessionLocked && !ConversationOnly && RelaisOnline && batch.Revision == Revision
            && batch.Audience == OperatorView().Active && batch.Profile == Settings.ActiveSourceId &&
            batch.Installation == ObjectIdentity.Installation(Settings.PortalUrl) && DateTimeOffset.UtcNow < batch.Expires;
        if (!Valid()) { _lastInterrupted = null; return new { count = 0 }; }
        if (!Flag(args, "confirmed")) return new { count = batch.Sources.Length };
        var settings = Settings.Copy();
        using var indexing = await PauseTicketSearchIndexAsync(ct);
        var kept = new List<object>();
        foreach (var group in batch.Sources.GroupBy(s => s.TicketId))
        {
            if (!Valid()) throw new InvalidOperationException("La session a changé.");
            var current = await Browser.ReadRelaisLiveTicketAsync(settings, group.Key, batch.Scope, ct);
            foreach (var original in group)
                if (current.Url == original.Url && current.Scope == batch.Scope && current.Reserve.Length == 0 &&
                    current.Evidence.Any(e => e.Reserve.Length == 0 && e.Visibility is not ("Privée" or "Ambiguë") && e.Event == original.Context!.Event &&
                    e.Date == original.Context.Date && e.Author == original.Context.Author && (e.Body.Length > 0 ? e.Body : e.Text) == original.Context.Anchor
                    && e.Confirmation == original.Context.Confirmation && (!original.VerifiedSolution || e.VerifiedRemedy)))
                    kept.Add(new { original.TicketId, original.Label, original.Text });
        }
        await Browser.VerifyRelaisScopeAsync(settings, batch.Scope, ct);
        if (!Valid()) throw new InvalidOperationException("La session a changé.");
        _lastInterrupted = null;
        return new { count = kept.Count, sources = kept };
    }
}
