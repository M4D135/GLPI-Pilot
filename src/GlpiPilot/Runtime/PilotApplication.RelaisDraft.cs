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
        var revision = Revision;
        var audience = OperatorView().Active;
        var space = RelaisMemorySpace();
        var chat = live ? FindRelaisConversation(Read(answer, "conversationId")) : null;
        var scope = chat?.Scope ?? "";
        var followUp = run.FollowUpIncident.Length > 0 && (live ? chat is { Audience: not "user" } && scope.Length > 0 : audience != "user");
        if (followUp) question = RelaisVectors.Cut(run.FollowUpIncident, 2000);
        var prior = run.Snapshot["opencode"];
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (SessionLocked || revision != Revision || audience != OperatorView().Active || space != RelaisMemorySpace() ||
                chat is not null && (!ReferenceEquals(chat, FindRelaisConversation(chat.Id)) || chat.Scope != scope))
                throw new RelaisScopeChangedException("L’identité ou les droits ont changé pendant la rédaction.");
        }
        // « Ça n’a pas suffi » answers what was told, not all that was read. A solution left out of the text, cited for its cause alone, or lost
        // with a draft that was refused, was never proposed: the next turn may still find it. Null when the text tells all that it cites.
        void Remember(string told, HashSet<string>? tickets)
        {
            if (chat is null || chat.Audience == "user" || chat.PreviousAnswer != original || chat.Thread is not { } thread) return;
            if (tickets is not null)
            {
                var focus = new RelaisTitleFocus(question, []);
                bool Untold(string id) => !tickets.Contains(id) && (chat.Cited.Any(p => p.Source.TicketId == id && p.Source.VerifiedSolution) ||
                    run.Observed.Checked.TryGetValue(id, out var detail) && detail.Evidence.Any(e => e.VerifiedRemedy &&
                        (focus.ExactIncident(RelaisConfirmedTitle(detail, "") + "\n" + detail.Problem + "\n" + e.Text)
                            || focus.SameReport(RelaisConfirmedTitle(detail, "") + "\n" + detail.Problem))));
                chat.CompletedReads.RemoveWhere(Untold);
                chat.Thread = thread with { Said = chat.SaidBefore.Concat(chat.Cited
                    .Where(p => p.Source.TicketId.Length == 0 || tickets.Contains(p.Source.TicketId)).Select(p => p.Key))
                    .Distinct().TakeLast(RelaisThread.Keys).ToList() };
            }
            var gestures = !RelaisDraftReview.DescribesGesture(told) ? ""
                : RelaisVectors.Cut(RelaisVectors.Flat(RelaisHarnessText.DraftMarker.Replace(told, "")), 350);
            chat.Proposed = !run.AlternativeRequested || chat.Proposed.Length == 0 ? gestures
                : gestures.Length == 0 ? chat.Proposed : chat.Proposed + "\n" + gestures;
        }
        // The page keeps the thread of the kept tickets and sends it back. It holds the text that was shown, and of the solutions on the cards
        // only those which this text told: the others may still be proposed.
        void Keep(string told, HashSet<string> keys)
        {
            if (live || answer["thread"] is not JsonObject kept) return;
            var cards = Items(answer["points"]).Select(p => Read(p, "sourceKey")).Concat(Items(answer["sources"]).Select(s => Read(s, "key"))).ToHashSet(StringComparer.Ordinal);
            if (kept["said"] is JsonArray said)
                kept["said"] = new JsonArray(said.Select(key => key?.ToString() ?? "").Where(key => !cards.Contains(key) || keys.Contains(key))
                    .Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
            if (told.Length > 0) kept["answer"] = RelaisThread.Kept(told);
        }
        async Task Unavailable(string reason)
        {
            Check();
            Remember("", []);
            Keep("", []);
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
            answer["draftIssue"] = reason;
            answer[field] = "";
            // Nothing was written from them after all: the passages stand as they are.
            foreach (var step in Items(answer["steps"]).Where(s => Read(s, "label") == RelaisAnswer.Gathered)) step["label"] = RelaisAnswer.Quoted;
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
        var named = new RelaisTitleFocus(question, []);
        // The title carries the symptom in a few words. An end user never sees the one of somebody else.
        string TitleIn(JsonNode? source) => audience == "user" ? "" : !live ? Read(source, "title") : RelaisTitlePrefix + Read(source, "ticketId") + " · " is var prefix &&
            Read(source, "label").StartsWith(prefix, StringComparison.Ordinal) ? Read(source, "label")[prefix.Length..] : "";
        string TicketOf(JsonNode? source) => Read(source, "ticketId") is { Length: > 0 } id ? id : Read(source?["ticket"], "id");
        JsonObject? SourceAt(int position) => points.Length == 0 ? sources.ElementAtOrDefault(position - 1)
            : points.ElementAtOrDefault(position - 1) is { } point ? sources.FirstOrDefault(x => Read(x, "key") == Read(point, "sourceKey")) : null;
        var titles = new Dictionary<int, string>();
        bool documented = false;
        var same = new HashSet<int>();
        var passages = new List<(int Position, string Text, string Problem)>();
        for (int i = 0; i < Math.Min(8, points.Length > 0 ? points.Length : sources.Length); i++)
        {
            var point = points.ElementAtOrDefault(i);
            var source = point is null ? sources[i] : sources.FirstOrDefault(x => Read(x, "key") == Read(point, "sourceKey"));
            // The quotation of a card may hold the result alone: the gesture is in the same passage, which is short enough to be read whole.
            var ticket = TicketOf(source);
            var passage = Read(source, live ? "text" : "excerpt");
            var whole = ticket.Length > 0 && passage.Length <= 1100 ? passage : "";
            var excerpt = new[] { whole, Read(point, "quote"), Read(source, "text"), Read(source, "excerpt"),
                Read(point?["document"], "excerpt"), Read(point?["sheet"], "text"), Read(point?["conversation"], "text") }
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            if (excerpt is null) continue;
            var origin = Read(source?["context"], "event");
            if (origin.Length == 0) origin = Read(source, "section");
            var kind = point?["sheet"] is not null ? RelaisDraftRequest.FromSheet : point?["document"] is not null ? RelaisDraftRequest.FromDocument
                : point?["conversation"] is not null ? "Conversation, non probante"
                : source?["administrativeClosure"]?.GetValue<bool>() == true ? "Clôture administrative sans résolution technique"
                : origin is "Suivi" or "Tâche" && source?["verifiedSolution"]?.GetValue<bool>() != false
                    ? RelaisDraftRequest.FromHistory + " · " + origin
                : source?["verifiedSolution"]?.GetValue<bool>() == true ? RelaisDraftRequest.FromSolution : "Observation";
            // « Même correctif que le ticket #42 » documents nothing: nobody read that other ticket here.
            if (ticket.Length > 0 && RelaisHarnessText.Mentions(excerpt).Any(m => m.Sure && m.Id != ticket) && !RelaisDraftReview.DescribesGesture(excerpt))
                kind = "Observation";
            var confirmation = Read(source?["context"]?["confirmation"], "text");
            var problemContext = live && scope.Length > 0 && (audience is "tech" or "admin") &&
                chat?.Audience == audience && Read(source, "ticketId").Length > 0 &&
                source?["verifiedSolution"]?.GetValue<bool>() == true && source?["administrativeClosure"]?.GetValue<bool>() != true
                ? RelaisVectors.Cut(Read(source?["context"], "problem"), 350) : "";
            if (!live && audience is "tech" or "admin" && source?["administrativeClosure"]?.GetValue<bool>() != true)
                problemContext = RelaisVectors.Cut(run.Observed.Problems.GetValueOrDefault(Read(source, "key")) ?? "", 350);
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
            titles[i + 1] = TitleIn(source);
            if (kind is not ("Observation" or "Conversation, non probante" or "Clôture administrative sans résolution technique"))
            {
                documented = true;
                var reported = titles[i + 1] + "\n" + Read(source?["context"], "problem") + "\n" + problemContext;
                if (fit.DiagnosticTerm.Length > 0 ? fit.MatchesDiagnostic(reported + "\n" + excerpt, confirmation)
                    : named.ExactIncident(reported + "\n" + excerpt) || named.SameReport(reported)) same.Add(i + 1);
            }
            passages.Add((i + 1, kind + " · " + RelaisVectors.Cut(excerpt, 1100)
                + (confirmation.Length > 0 ? "\nRésultat rapporté ensuite dans le même ticket · " + confirmation : ""), problemContext));
        }
        var matched = same.Count > 0;
        var ordered = passages.ToArray();
        if (ordered.Length > 0 && run.Rank.View.State == "skipped")
            ordered = await RankRelaisCandidatesAsync(RelaisAgentTalk(), question, ordered, x => x.Text, ct);
        Check();
        if (RelaisModelBarrier() is { } problem) { await Unavailable(problem); return; }
        if (prior.State == "used" && original.Length is >= 3 and <= 6000 && run.ModelWording.Contains(original) &&
            !Regex.IsMatch(original, @"https?://|\bwww\.|\S+@\S+|<[^>]+>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            !original.StartsWith("Voici les passages vérifiés", StringComparison.Ordinal))
        {
            if (scope.Length != 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
            Check();
            answer["modelDraft"] = true;
            Remember(original, null);
            return;
        }

        var clarify = run.NeedsSymptom;
        // An incident for which nothing verified was found: the answer says so, and asks for what would help. A list, a count or a form
        // that is being prepared is no such answer.
        var limits = !clarify && !documented && (run.PreparedIncident || answer["ticketDraft"] is null && answer["action"] is null &&
            ReportsRelaisIncident(question, null) && !RelaisAgentProtocol.NamesStatus(question) &&
            !Regex.IsMatch(DashboardService.Normalize(question), @"\b(?:quels? tickets?|(?:derniers?|tous les|mes) tickets?)\b", RegexOptions.CultureInvariant));
        // A small model told that a ticket is only a lead still names its application and its workstation. Where the answer is a limit or a
        // documented gesture, the near tickets stay on the page, under their own title.
        var leads = audience == "user" || clarify || limits || matched ? Array.Empty<string>() : Items(answer["similar"]).Take(3)
            .Select(t => RelaisVectors.Cut(Read(t, "title") + " " + string.Join(" ", Items(t["passages"]).Select(p => Read(p, "texte"))), 480))
            .Where(s => !string.IsNullOrWhiteSpace(s) && !RelaisAdministrativeClosure.Only(s)).ToArray();
        // « Aucune solution n’a été trouvée » is no conclusion of a search that GLPI never answered.
        var unanswered = live && RelaisTurnFacts.Current is { HasConsulted: false };
        var request = RelaisDraftRequest.Create(question, RelaisHarnessText.DraftAudience(audience), ordered, leads, original,
            live, run.PreparedIncident, clarify, followUp && run.AlternativeRequested,
            unanswered || RelaisTurnFacts.Current is { Incomplete: true } || answer["searchIncomplete"]?.GetValue<bool>() == true,
            limits, !followUp ? "" : live ? chat!.Proposed : run.Proposed, titles,
            unanswered ? "GLPI n’a renvoyé aucune lecture" : "toutes les fiches proches n’ont pas été relues") with { Matched = matched, Same = same };
        var positions = request.Positions;
        using var quiet = QuietRelais();
        var requestId = Text(args, "requestId", 80);
        // A slow GLPI lookup or CPU cannot expire an interactive generation.
        // Cancellation and changes of rights remain authoritative.
        var draft = await AskRelaisHarnessAsync(model, RelaisReasoningOf(args), request.Prompt,
            request.Known, new RelaisReviewTools { DraftPositions = positions, ClarificationOnly = clarify, RequireEvidence = run.PreparedIncident, Draft = request }, label =>
            {
                if (requestId.Length > 0) Publish("relais.agent.progress", new { requestId, tool = "stage", label });
            }, null, ct).ConfigureAwait(false);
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
        var lettered = text;
        text = numbered;
        if (scope.Length != 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
        Check();
        if (RelaisModelBarrier() is { } issue) { await Unavailable(issue); return; }
        Remember(request.Mode == RelaisDraftMode.Answer ? lettered : "", RelaisDraftReview.ToldPositions(lettered, request)
            .Select(position => Read(SourceAt(position), "ticketId")).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal));
        Keep(text, RelaisDraftReview.ToldPositions(lettered, request)
            .Select(position => points.Length == 0 ? Read(sources.ElementAtOrDefault(position - 1), "key") : Read(points.ElementAtOrDefault(position - 1), "sourceKey"))
            .ToHashSet(StringComparer.Ordinal));
        answer["modelDraft"] = true;
        answer["modelExplanation"] = true;
        foreach (var step in Items(answer["steps"]).Where(s => Read(s, "label") == RelaisAnswer.Quoted)) step["label"] = RelaisAnswer.Gathered;
        answer[field] = text;
        // The page shows the text with its numbered sources, no longer the bare passages it was written from.
        if (!live && points.Length > 0 && Read(answer, "mode") == "sources") answer["mode"] = text == lettered ? "advice" : "written";
        // A thread keeps its answer without the numbers of the sources.
        bool Replaced(string answered) => answered == original || answered == RelaisThread.Kept(original);
        if (live && answer["thread"] is JsonObject thread && Replaced(Read(thread, "answer"))) thread["answer"] = RelaisThread.Kept(text);
        if (chat is not null && chat.PreviousAnswer == original)
        {
            chat.PreviousAnswer = text;
            if (chat.Thread is { } previous && Replaced(previous.Answer)) chat.Thread = previous with { Answer = RelaisThread.Kept(text) };
        }
        ReportRelaisComponent("opencode", "used", "Réponse rédigée par le modèle local dans OpenCode après rappel KBZA.", prior.Calls);
    }
}
