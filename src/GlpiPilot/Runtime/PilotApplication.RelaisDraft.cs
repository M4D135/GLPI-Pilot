using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Do not mistake a routing decision, tool call, or selection of a letter for authored prose.
    // The memory record and the chat must receive the same final text. Native source cards, counts,
    // draft forms, control tokens and confirmation handlers never come back from the language model.
    private async Task FinishRelaisOrchestrationAsync(JsonElement args, JsonObject answer, bool live, CancellationToken ct)
    {
        if (!OpenCodeControlsChat || _relaisExecution.Value is not { } run || answer["memoryCard"] is not null) return;
        var field = live ? "answer" : "message";
        static string Read(JsonNode? n, string key) =>
            n is JsonObject obj && obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";
        static IEnumerable<JsonObject> Items(JsonNode? n) => n is JsonArray a ? a.OfType<JsonObject>() : [];
        var original = Read(answer, field).Trim();
        var question = RelaisVectors.Cut(Text(args, "question", 128 * 1024).Trim(), 2000);
        if (question.Length == 0 || !answer.ContainsKey(field)) return;
        // A targeted, host-authored clarification is already the outcome. It
        // must reach the operator before any search or model drafting pass.
        if (Read(answer, "talk") == "describe" && (live && Read(answer, "stopReason") == "conversation" || !live && Read(answer, "mode") == "describe")) return;
        // GLPI gave the list or the count, and the application wrote it down. A second writing would only keep the person waiting,
        // and its failure would take the right answer away.
        if (live && answer["listed"]?.GetValue<bool>() == true)
        {
            ReportRelaisComponent("opencode", "skipped", "Liste donnée par GLPI : rien à rédiger.");
            return;
        }
        var revision = Revision;
        var audience = OperatorView().Active;
        var space = RelaisMemorySpace();
        var chat = live ? FindRelaisConversation(Read(answer, "conversationId")) : null;
        var scope = chat?.Scope ?? "";
        var followUp = chat is { Audience: not "user" } && scope.Length > 0 && run.FollowUpIncident.Length > 0;
        if (followUp) question = RelaisVectors.Cut(run.FollowUpIncident, 2000);
        var prior = run.Snapshot["opencode"];
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (SessionLocked || revision != Revision || audience != OperatorView().Active || space != RelaisMemorySpace() ||
                chat is not null && (!ReferenceEquals(chat, FindRelaisConversation(chat.Id)) || chat.Scope != scope))
                throw new RelaisScopeChangedException("L’identité ou les droits ont changé pendant la rédaction.");
        }
        async Task Unavailable(string reason)
        {
            Check();
            // The chat may still offer actual GLPI excerpts. A failed draft is not a
            // substitute for the live rights check, even when the cards are already local.
            answer.Remove("readingsVerified");
            if (live && !ConversationOnly && scope.Length > 0 && chat?.Audience == audience && (audience is "tech" or "admin"))
            {
                bool ReadHere(string id, string url) => id.Length > 0 && run.Observed.Checked.TryGetValue(id, out var detail)
                    && detail.Id == id && detail.Scope == scope && detail.Url == url;
                // Keep the original display order for valid drafts. Only the failure view
                // gets a reduced list, limited to tickets reread under this exact scope.
                // Documents and general help have their own receipts. A GLPI check
                // must neither discard them nor certify them as ticket evidence.
                var readings = Items(answer["sources"]).Where(s => Read(s, "ticketId").Length == 0 ||
                    (ReadHere(Read(s, "ticketId"), Read(s, "url")) && Read(s, "text").Length > 0 &&
                     s["administrativeClosure"]?.GetValue<bool>() != true && !RelaisAdministrativeClosure.Only(Read(s, "text")))).ToArray();
                var observations = Items(answer["similar"]).Where(s => ReadHere(Read(s["ticket"], "id"), Read(s["ticket"], "url"))
                    && !Items(s["passages"]).Any(p => RelaisAdministrativeClosure.Only(Read(p, "texte")))).ToArray();
                answer["sources"] = new JsonArray(readings.Select(s => s.DeepClone()).ToArray());
                answer["similar"] = new JsonArray(observations.Select(s => s.DeepClone()).ToArray());
                if (observations.Length > 0 || readings.Any(s => Read(s, "ticketId").Length > 0))
                {
                    await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
                    Check();
                    answer["readingsVerified"] = true;
                }
            }
            else if (live && ConversationOnly && audience == "user" && chat is { Audience: "user" })
            {
                // End-user fallback exposes only published FAQ articles re-verified under the live self-service identity.
                var articles = Items(answer["sources"]).Where(source => source["verifiedSolution"]?.GetValue<bool>() == true
                    && Read(source, "ticketId").Length == 0 && Read(source, "url").Length == 0
                    && Read(source, "label").StartsWith("FAQ GLPI · ", StringComparison.Ordinal)).ToArray();
                var faq = new List<JsonNode>();
                // Nothing to show is nothing to verify: a prepared request or a notice opens no GLPI page.
                if (articles.Length > 0)
                {
                    await RequireRelaisUserTurnAsync(chat, ct, fresh: true).ConfigureAwait(false);
                    Check();
                    var userScope = RelaisKbzaScope.Of(chat.Installation, true, RelaisMemoryRules.Fingerprint(chat.SupportIdentity));
                    foreach (var source in articles)
                    {
                        var key = Read(source, "key");
                        var piece = chat.HelpPieces.TryGetValue(key, out var found) ? found
                            : chat.Cited.FirstOrDefault(p => p.Source.Key == key);
                        if (piece?.HelpReceipt is not { Kind: "faq" } receipt) continue;
                        if (await RelaisHelpVisibleAsync(userScope, receipt, live: true, ct).ConfigureAwait(false))
                            faq.Add(source.DeepClone());
                        if (faq.Count >= 4) break;
                    }
                    Check();
                }
                answer["sources"] = new JsonArray(faq.ToArray());
                answer["similar"] = new JsonArray();
                answer["points"] = new JsonArray();
                if (faq.Count > 0) answer["readingsVerified"] = true;
            }
            answer["draftIssue"] = reason;
            answer[field] = "";
            ReportRelaisComponent("opencode", "fallback", reason, prior.Calls);
        }
        Check();
        if (RelaisModelBarrier() is { } blocked) { await Unavailable(blocked); return; }
        var model = RelaisChatModelId(args);
        if (model.Length == 0) model = RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory);
        if (!RelaisHarnessReady(model))
        {
            DescribeRelaisHarnessUse(model, model.Length > 0 && RelaisHarnessWeights(model) is not null);
            if (!RelaisHarnessReady(model)) { await Unavailable(run.Snapshot["opencode"].Detail); return; }
        }

        // Restrict evidence to the same visible passages and order as the cards. Never give the
        // drafting pass a serialized response, hidden identifiers or private action arguments.
        var sources = Items(answer["sources"]).ToArray();
        var points = Items(answer["points"]).ToArray();
        var fit = new RelaisRemedyFit(question);
        var passages = new List<(int Position, string Text, string Problem)>();
        for (int i = 0; i < Math.Min(8, points.Length > 0 ? points.Length : sources.Length); i++)
        {
            var point = points.ElementAtOrDefault(i);
            var source = point is null ? sources[i] : sources.FirstOrDefault(x => Read(x, "key") == Read(point, "sourceKey"));
            var excerpt = new[] { Read(point, "quote"), Read(source, "text"), Read(source, "excerpt"),
                Read(point?["document"], "excerpt"), Read(point?["sheet"], "text"), Read(point?["conversation"], "text") }
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            if (excerpt is null) continue;
            var origin = Read(source?["context"], "event");
            if (origin.Length == 0) origin = Read(source, "section");
            var kind = point?["sheet"] is not null ? "Fiche générale" : point?["document"] is not null ? "Document"
                : point?["conversation"] is not null ? "Conversation, non probante"
                : source?["administrativeClosure"]?.GetValue<bool>() == true ? "Clôture administrative sans résolution technique"
                : origin is "Suivi" or "Tâche" && source?["verifiedSolution"]?.GetValue<bool>() != false
                    ? "Résolution dans l’historique · " + origin
                : source?["verifiedSolution"]?.GetValue<bool>() == true ? "Solution documentée" : "Observation";
            var confirmation = Read(source?["context"]?["confirmation"], "text");
            var problemContext = live && scope.Length > 0 && (audience is "tech" or "admin") &&
                chat?.Audience == audience && Read(source, "ticketId").Length > 0 &&
                source?["verifiedSolution"]?.GetValue<bool>() == true && source?["administrativeClosure"]?.GetValue<bool>() != true
                ? RelaisVectors.Cut(Read(source?["context"], "problem"), 350) : "";
            // A public follow-up can identify the failure missed by the short
            // description. It remains separate from the action and its result.
            if (fit.DiagnosticTerm.Length > 0 && (audience is "tech" or "admin") &&
                source?["verifiedSolution"]?.GetValue<bool>() == true && source?["administrativeClosure"]?.GetValue<bool>() != true &&
                !fit.MatchesDiagnostic(problemContext, excerpt, confirmation))
            {
                var report = live
                    ? chat?.Audience == audience ? CheckedDiagnostic(fit, scope, Read(source, "ticketId"), Read(source, "url")) : ""
                    : run.Observed.DiagnosticReports.GetValueOrDefault((Read(source, "key"), Read(source, "chunkKey"), Read(source, "contentHash")));
                if (!string.IsNullOrEmpty(report) && fit.MatchesDiagnostic(report))
                    problemContext = "Suivi public · " + report;
            }
            if (live && scope.Length > 0 && (audience is "tech" or "admin") && chat?.Audience == audience &&
                Read(source, "ticketId") is { Length: > 0 } ticketId &&
                run.Observed.Checked.TryGetValue(ticketId, out var checkedDetail) && checkedDetail.Scope == scope)
            {
                var ticketExchanges = RelaisTicketExchanges(checkedDetail, maxEntries: 3)
                    .Where(e => !e.Contains(excerpt, StringComparison.Ordinal) && (confirmation.Length == 0 || !e.Contains(confirmation, StringComparison.Ordinal)))
                    .ToArray();
                if (ticketExchanges.Length > 0)
                {
                    var historyContext = "Échanges du ticket (contexte, hors solution validée) · " + RelaisVectors.Cut(string.Join(" | ", ticketExchanges), 600);
                    problemContext = problemContext.Length > 0 ? problemContext + "\n" + historyContext : historyContext;
                }
            }
            passages.Add((i + 1, kind + " · " + RelaisVectors.Cut(excerpt, 1100)
                + (confirmation.Length > 0 ? "\nRésultat rapporté ensuite dans le même ticket · " + confirmation : ""), problemContext));
        }
        var ordered = passages.ToArray();
        if (ordered.Length > 0 && run.Rank.View.State == "skipped")
            ordered = await RankRelaisCandidatesAsync(RelaisAgentTalk(), question, ordered, x => x.Text, ct);
        Check();
        if (RelaisModelBarrier() is { } problem) { await Unavailable(problem); return; }
        if (prior.State == "used" && original.Length is >= 3 and <= 6000 && run.ModelWording.Contains(original) &&
            (run.FreeText || !Regex.IsMatch(original, @"https?://|\bwww\.|\S+@\S+|<[^>]+>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) &&
            !original.StartsWith("Voici les passages vérifiés", StringComparison.Ordinal))
        {
            if (scope.Length != 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
            Check();
            answer["modelDraft"] = true;
            return;
        }

        var leads = audience == "user" || run.NeedsSymptom ? Array.Empty<string>() : Items(answer["similar"]).Take(4)
            .Select(t =>
            {
                var parts = new List<string>();
                var title = Read(t, "title");
                if (title.Length > 0) parts.Add(title);
                foreach (var p in Items(t["passages"]))
                {
                    var txt = Read(p, "texte");
                    if (!string.IsNullOrWhiteSpace(txt) && !RelaisAdministrativeClosure.Only(txt))
                        parts.Add((Read(p, "section") is { Length: > 0 } sec ? sec + " : " : "") + txt);
                }
                var tid = Read(t["ticket"], "id");
                if (live && tid.Length > 0 && scope.Length > 0 && run.Observed.Checked.TryGetValue(tid, out var detail) && detail.Scope == scope)
                {
                    foreach (var ex in RelaisTicketExchanges(detail, maxEntries: 4))
                    {
                        var body = ex.StartsWith('[') && ex.IndexOf(']') is > 1 and < 60 and var end ? ex[(end + 1)..].Trim() : ex;
                        if (!parts.Any(existing => existing.Contains(body, StringComparison.Ordinal)))
                            parts.Add(ex);
                    }
                }
                return RelaisVectors.Cut(string.Join("\n", parts), 1000);
            })
            .Where(s => !string.IsNullOrWhiteSpace(s) && !RelaisAdministrativeClosure.Only(s)).ToArray();
        var clarify = run.NeedsSymptom || run.PreparedIncident && ordered.Length == 0 && leads.Length == 0;
        var request = RelaisDraftRequest.Create(question, AudiencePrompt(audience), ordered, leads, original,
            live, run.PreparedIncident, clarify, followUp && run.AlternativeRequested,
            RelaisTurnFacts.Current?.Incomplete == true || answer["searchIncomplete"]?.GetValue<bool>() == true);
        var positions = request.Positions;
        using var quiet = QuietRelais();
        var requestId = Text(args, "requestId", 80);
        // This is a second, optional writing pass over already checked facts.
        // Do not spend another whole interactive turn on it after the search.
        // On expiry the same verified readings remain available, never the draft.
        var reasoning = RelaisReasoningOf(args);
        using var writing = new RelaisWritingTime(RelaisDraftRequest.FinalPassBudgetOverride ?? RelaisDraftRequest.FinalPassBudget(reasoning), ct);
        var finalWatch = System.Diagnostics.Stopwatch.StartNew();
        RelaisHarnessResult draft;
        try
        {
            draft = await AskRelaisHarnessAsync(model, reasoning, request.Prompt,
                request.Known, new RelaisReviewTools { DraftPositions = positions, ClarificationOnly = clarify, RequireEvidence = run.PreparedIncident && ordered.Length > 0 }, label =>
                {
                    writing.At(label);
                    if (requestId.Length > 0) Publish("relais.agent.progress", new { requestId, tool = "stage", label });
                }, null, writing.Token, finalPass: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && writing.Over)
        {
            draft = RelaisHarnessResult.Failed(RelaisHarnessStop.Time);
        }
        var timedOut = writing.Over && !ct.IsCancellationRequested;
        if (timedOut)
            draft = RelaisHarnessResult.Failed(RelaisHarnessStop.Time);
        RelaisTurnFacts.Current?.MarkFinalPass(finalWatch.ElapsedMilliseconds, timedOut);
        Check();
        if (!draft.Answered || draft.Claimed || draft.Refused != 0)
        {
            await Unavailable(draft.Refused != 0
                ? "OpenCode a demandé un accès non autorisé pendant la rédaction. La demande d’accès a été refusée."
                : draft.Claimed || draft.Stop == RelaisHarnessStop.ActionClaim
                    ? "Impossible de valider la rédaction. Elle attribuait une intervention non vérifiée à l’assistant."
                    : RelaisHarnessAnswer.Failed(draft.Stop));
            return;
        }
        var text = draft.Text.Trim();
        var rejected = RelaisHarnessText.DraftStop(text, draft.Unverified.Count);
        if (rejected.Length != 0)
        {
            await Unavailable(RelaisHarnessAnswer.Failed(rejected));
            return;
        }
        var numbered = RelaisHarnessText.NumberDraft(text, positions, points.Length != 0);
        if (numbered is null) { await Unavailable("La réponse mentionne une source qui n’a pas été relue."); return; }
        text = numbered;
        text = RelaisDraftRequest.Reserved(text, run.PreparedIncident, ordered.Length, leads.Length);
        if (scope.Length != 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
        Check();
        if (RelaisModelBarrier() is { } issue) { await Unavailable(issue); return; }
        answer["modelDraft"] = true;
        answer["modelExplanation"] = true;
        answer[field] = text;
        if (answer["thread"] is JsonObject thread && Read(thread, "answer") == original) thread["answer"] = text;
        if (chat is not null && chat.PreviousAnswer == original)
        {
            chat.PreviousAnswer = text;
            if (chat.Thread is { } previous && previous.Answer == original) chat.Thread = previous with { Answer = text };
        }
        ReportRelaisComponent("opencode", "used", "Réponse rédigée par le modèle local dans OpenCode après rappel KBZA.", prior.Calls);
    }
}
