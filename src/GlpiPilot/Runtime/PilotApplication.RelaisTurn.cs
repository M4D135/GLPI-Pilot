using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // One foreground request owns the deferred recall. It never writes into an already delivered result
    // and never runs concurrently with the host's scope checks, MCP tools or history commit.
    private sealed class DeferredRelaisRecall : IDisposable
    {
        private static readonly AsyncLocal<DeferredRelaisRecall?> Current = new();
        private readonly DeferredRelaisRecall? previous = Current.Value;
        private readonly RelaisRecall recall;
        private readonly PilotApplication host;
        private readonly JsonElement args;
        private readonly string question;
        private readonly long revision;
        private bool completing;
        internal DeferredRelaisRecall(PilotApplication app, RelaisRecall recall, bool live, JsonElement args, CancellationToken token)
        {
            this.recall = recall; host = app; this.args = args; revision = app.Revision;
            question = live && !app.RelaisPublic && !token.IsCancellationRequested ? Text(args, "question", 2000).Trim() : "";
            // Bare feedback has no standalone topic for a cross-conversation memory lookup.
            Current.Value = question.Length > 0 && !LiveRetryFeedback(question) && RelaisIncidentSubject(question, null).Length > 0 ? this : null;
        }
        internal static bool Postpone(string subject) => Current.Value is { completing: false } && subject.Length > 0;
        internal async Task CompleteAsync(object? result, CancellationToken ct)
        {
            if (Current.Value != this || result is null || host.SessionLocked || host.Revision != revision ||
                RelaisTurnFacts.Current is not { HasConsulted: true } facts || facts.Remaining <= TimeSpan.Zero) return;
            var reply = JsonSerializer.SerializeToElement(result, RelaisJson);
            var id = Text(reply, "conversationId", 64);
            if (host.FindRelaisConversation(id) is not { Scope.Length: > 0 } chat) return;
            using var finish = CancellationTokenSource.CreateLinkedTokenSource(ct);
            finish.CancelAfter(facts.Remaining);
            completing = true;
            try
            {
                var sight = new RelaisSight(id, Text(args, "requestId", 80)) { Scope = chat.Scope };
                var notes = await host.KbzaRecallAsync(chat.Installation, false, question, recall.Owner, true, sight, finish.Token, Flag(args, "rerank")).ConfigureAwait(false);
                finish.Token.ThrowIfCancellationRequested();
                if (host.FindRelaisConversation(id) != chat || chat.Scope != sight.Scope) throw new RelaisScopeChangedException("Périmètre modifié pendant le rappel.");
                recall.IncludeDeferred(notes);
            }
            catch (Exception ex) when (ex is not RelaisScopeChangedException &&
                (RelaisRecall.Unreadable(ex) || ex is TimeoutException || ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                ct.ThrowIfCancellationRequested();
                host.ReportRelaisComponent("kbza", "fallback", "Le rappel n’a pas abouti à temps. Seules les preuves déjà vérifiées sont conservées.");
            }
        }
        public void Dispose() => Current.Value = previous;
    }

    private readonly AsyncLocal<RelaisTurnTiming?> _relaisTiming = new();
    private sealed class RelaisTurnTiming
    {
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
            var documents = RelaisDocumentsForTalk(args, "live") ?? throw new InvalidOperationException("Activez les documents pour cette recherche sans GLPI.");
            var matches = await documents.SearchAsync(question, null, ct);
            var sources = matches.Select(m => RelaisDocumentPiece(m.Source).Source).ToList();
            if (!await documents.CurrentAsync(matches.Select(m => m.Source), ct)) throw new InvalidOperationException("Les documents ont changé.");
            RequireRelaisDocuments();
            await TrackGuidesAsync(question, matches.Select(m => m.Source.DocumentId).ToArray(), sources.Count == 0, ct);
            return new { conversationId = "", mode = "written", sources, steps = Array.Empty<RelaisAgentStep>(), hasMore = false,
                answer = sources.Count > 0 ? "Passages des documents de ce poste uniquement." : "Aucun passage correspondant dans les documents de ce poste.",
                points = sources.Select(s => new RelaisLocalPoint(s.Key, s.Text, []) { Document = s.Document }) };
        }
        var previous = _relaisTiming.Value;
        var timing = new RelaisTurnTiming();
        _relaisTiming.Value = timing;
        var proof = _relaisActionProof;
        try
        {
            using var observe = ConversationOnly || RelaisLocalModel.Observed ? null :
                RelaisLocalModel.Observe(m => timing.Record(m.Resident ? "Résident" : "Processus court", m.Loaded, m.LoadMs, m.TotalMs));
            var answer = await AskWithChatPolicyAsync(args, live: true, AskRelaisAgentAsync, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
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
        finally { _relaisTiming.Value = previous; }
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
                    current.Evidence.Any(e => e.Reserve.Length == 0 && e.Visibility != "Privée" && e.Event == original.Context!.Event &&
                    e.Date == original.Context.Date && e.Author == original.Context.Author && (e.Body.Length > 0 ? e.Body : e.Text) == original.Context.Anchor
                    && (!original.VerifiedSolution || e.IsSolution)))
                    kept.Add(new { original.TicketId, original.Label, original.Text });
        }
        await Browser.VerifyRelaisScopeAsync(settings, batch.Scope, ct);
        if (!Valid()) throw new InvalidOperationException("La session a changé.");
        _lastInterrupted = null;
        return new { count = kept.Count, sources = kept };
    }
}
