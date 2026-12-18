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
                var readings = Items(answer["sources"]).Where(s => ReadHere(Read(s, "ticketId"), Read(s, "url"))
                    && Read(s, "text").Length > 0 && s["administrativeClosure"]?.GetValue<bool>() != true
                    && !RelaisAdministrativeClosure.Only(Read(s, "text"))).ToArray();
                var observations = Items(answer["similar"]).Where(s => ReadHere(Read(s["ticket"], "id"), Read(s["ticket"], "url"))
                    && !Items(s["passages"]).Any(p => RelaisAdministrativeClosure.Only(Read(p, "texte")))).ToArray();
                answer["sources"] = new JsonArray(readings.Select(s => s.DeepClone()).ToArray());
                answer["similar"] = new JsonArray(observations.Select(s => s.DeepClone()).ToArray());
                if (readings.Length + observations.Length > 0)
                {
                    await Browser.VerifyRelaisScopeAsync(Settings.Copy(), scope, ct).ConfigureAwait(false);
                    Check();
                    answer["readingsVerified"] = true;
                }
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
            passages.Add((i + 1, kind + " · " + RelaisVectors.Cut(excerpt, 1100)
                + (confirmation.Length > 0 ? "\nRésultat rapporté ensuite dans le même ticket · " + confirmation : ""), problemContext));
        }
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
            return;
        }

        var clarify = run.NeedsSymptom || run.PreparedIncident && ordered.Length == 0;
        var positions = clarify ? Array.Empty<int>() : ordered.Select(p => p.Position).ToArray();
        // An earlier answer may contain display ordinals [1], [2] unrelated to
        // the final cards. Do not mix the two citation schemes or quote a title.
        var narrative = run.PreparedIncident || positions.Length > 0 ? null : RelaisVectors.Cut(original, 1800);
        var facts = clarify
            ? JsonSerializer.Serialize(new { question, autreSolutionDemandee = followUp && run.AlternativeRequested }, RelaisJson)
            : JsonSerializer.Serialize(new
            {
                question, autreSolutionDemandee = followUp && run.AlternativeRequested,
                resultat = narrative,
                modeDeRecherche = live ? "Session en direct, seuls les extraits ci-joints font preuve" : "Cache local uniquement",
                examenExhaustif = false,
                partiel = RelaisTurnFacts.Current?.Incomplete == true || answer["searchIncomplete"]?.GetValue<bool>() == true,
                sources = ordered.Select(p => new { repere = $"({(char)('A' + p.Position - 1)})", extrait = p.Text,
                    symptomeNonProbant = p.Problem.Length > 0 ? p.Problem : null }),
                pistesNonConfirmees = audience == "user" ? Array.Empty<string>() : Items(answer["similar"]).Take(3)
                    .Select(t => RelaisVectors.Cut(Read(t, "title") + " " + string.Join(" ", Items(t["passages"]).Select(p => Read(p, "texte"))), 480))
                    .Where(s => !string.IsNullOrWhiteSpace(s) && !RelaisAdministrativeClosure.Only(s)).ToArray()
            }, RelaisJson);
        var prompt = (clarify ? "" : AudiencePrompt(audience) + "\n") + RelaisHarnessText.FinalInstructions(positions, clarify);
        using var quiet = QuietRelais();
        var requestId = Text(args, "requestId", 80);
        // A slow GLPI lookup or CPU cannot expire an interactive generation.
        // Cancellation and changes of rights remain authoritative.
        // A value seen only in a lead or a symptom is not a verified parameter for a procedure.
        var known = clarify ? question : question + "\n" + narrative + "\n" + string.Join('\n', ordered.Select(p => p.Text));
        var draft = await AskRelaisHarnessAsync(model, RelaisReasoningOf(args), prompt + "\n" + RelaisLocalModel.Sealed(facts),
            known, new RelaisReviewTools { DraftPositions = positions, ClarificationOnly = clarify, RequireEvidence = run.PreparedIncident }, label =>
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
        text = numbered;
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
