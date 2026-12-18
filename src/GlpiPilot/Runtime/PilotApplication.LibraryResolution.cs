using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private void RegisterLibraryResolutionOperations()
    {
        RegisterRelaisFileOperations();
        RegisterRelaisWorkOperations();
        RegisterRelaisChatOperations();
        RegisterRelaisAgentOperations();
        RegisterRelaisMeaningOperations();
        RegisterRelaisMemoryOperations();
        Register("library.relais.status", async (_, ct) =>
        {
            var installations = await RelaisInstallationsAsync(ct).ConfigureAwait(false);
            var documentsAvailable = !SessionLocked && !IsTestMode && !IsSimulationInstance && OperatorView().Active is "tech" or "admin"
                && await new RelaisDocumentRecall(RelaisDocuments).AnyAsync(ct).ConfigureAwait(false);
            return new { installations, documentsAvailable, installed = !IsSimulationInstance && RelaisModel().Installed, model = RelaisModel().Name };
        });
        Register("library.relais.ask", (args, ct) => AskWithChatPolicyAsync(args, live: false, async (asked, token) => await AskRelaisLibraryAsync(asked, token).ConfigureAwait(false), ct));
        Register("library.reference", async (args, ct) =>
        {
            var reference = new TicketReference(Text(args, "id", 20), Text(args, "url", 8192));
            var key = TicketLibraryRules.Key(reference);
            var document = await TicketLibrary.GetAsync(key, ct).ConfigureAwait(false);
            return new { found = document is not null, key = document?.Key, ticket = document?.Seed.Ticket ?? reference,
                installation = ObjectIdentity.Installation(reference.Url) };
        });
        Register("library.resolution", async (args, ct) => await TicketLibraryResolutionService.FindAsync(
            TicketLibrary, Text(args, "key", 200), args.TryGetProperty("text", out _) ? Text(args, "text", 300) : null, ct).ConfigureAwait(false));
    }

    // The kept tickets answer the Assistant page, and the test bench with the model it names.
    private async Task<RelaisLocalAnswer> AskRelaisLibraryAsync(JsonElement args, CancellationToken ct, TicketLibraryStore? fixture = null)
    {
        var installation = Text(args, "installation", 3000);
        var allowed = fixture is not null ? await fixture.ReadSourcesAsync(ct) : await RelaisInstallationsAsync(ct).ConfigureAwait(false);
        var documents = RelaisDocumentsForTalk(args, "cache");
        if (installation.Length > 0 && !allowed.Contains(installation, StringComparer.Ordinal))
            throw new InvalidOperationException("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.");
        var model = Text(args, "modelId", 80) is { Length: > 0 } id ? new RelaisLocalModel(RelaisModelCatalog.PackDirectory, id) : RelaisModel();
        // The conversation page shows the step in progress, as for a live answer.
        var requestId = Text(args, "requestId", 80);
        Action<string>? progress = requestId.Length == 0 ? null : label => Publish("relais.agent.progress", new { requestId, tool = "library", label });
        var useModel = (OpenCodeControlsChat || Flag(args, "useModel")) && (RelaisTestModel is not null || !IsSimulationInstance && model.Installed);
        using var quiet = QuietRelais();
        var talk = RelaisTalkOf(args, "cache", model, useModel && !OpenCodeControlsChat ? RelaisWriterOf(model) : null);
        if (OpenCodeControlsChat) talk = talk with { Quotes = true };
        var notice = "";
        var componentModel = Text(args, "modelId", 80, RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory));
        var reasoning = Text(args, "reasoning", 16, "balanced");
        if (reasoning is not ("fast" or "balanced" or "deep")) throw new InvalidDataException("Mode de raisonnement inconnu.");
        var orchestrated = useModel && OperatorView().Active != "user";
        DescribeRelaisHarnessUse(componentModel, useModel);
        if (OpenCodeControlsChat && RelaisModelBarrier() is not null) orchestrated = false;
        using var again = orchestrated ? RelaisDeepAgain(componentModel, ct) : null;
        if (orchestrated && RelaisHarnessReady(componentModel))
        {
            if (await FindRelaisLibraryEvidenceAsync(fixture ?? TicketLibrary, installation, args, componentModel, talk, progress, ct).ConfigureAwait(false) is { } evidence)
            {
                if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
                return Told(evidence, "");
            }
            (var deep, notice) = await AnswerRelaisLibraryDeepAsync(installation, Text(args, "question", 600), componentModel, reasoning, talk, progress, ct, fixture).ConfigureAwait(false);
            if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
            if (deep is not null) return Told(deep, "");
        }
        else if (orchestrated && RelaisHarnessServes(componentModel) && RelaisMessage.Alone(Text(args, "question", 600)) is null)
        {
            notice = RelaisHarnessAnswer.Suspended;
            ReportRelaisComponent("opencode", "fallback", notice);
        }
        // The thread is the end of this page's conversation: it goes to the local model only and is never kept.
        var answer = await TicketLibraryRelaisAssistant.AskAsync(fixture ?? TicketLibrary, installation, Text(args, "question", 600),
            Text(args, "previous", 600), ct, broad: Flag(args, "broad"), progress: progress,
            talk: talk).ConfigureAwait(false);
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        return Told(answer, notice);

        // What the application has to say before the answer: what it could not use, and what kept tickets cannot tell.
        RelaisLocalAnswer Told(RelaisLocalAnswer said, string before) =>
            RelaisPresent.ForDisplay(Text(args, "question", 600), said, before);
    }

    // A reported breakdown is looked for in the kept tickets before the model writes anything. Left to choose, it could conclude that no
    // solution exists without having searched, and it wrote a whole answer only to have it written again from the same passages. « Ça n’a
    // pas suffi » searches the first problem again, without what was proposed. Null leaves the message to the model and its tools.
    private async Task<RelaisLocalAnswer?> FindRelaisLibraryEvidenceAsync(TicketLibraryStore store, string installation, JsonElement args, string modelId, RelaisTalk talk,
        Action<string>? progress, CancellationToken ct)
    {
        if (!OpenCodeControlsChat || installation.Length == 0 || _relaisExecution.Value is not { } run || args.TryGetProperty("branchRefs", out _)) return null;
        var question = Text(args, "question", 600);
        var tried = LiveRetryFeedback(question) && talk.Thread is { IsOpen: false, Root.Length: > 0, Said.Count: > 0 } before && ReportsRelaisIncident(before.Root, null)
            ? before : null;
        if (tried is null && (RelaisIncidentIntent.Query(question) is not null || RelaisSecondRequest.IsMatch(DashboardService.Normalize(question)) ||
            !ReportsRelaisIncident(question, talk.Thread))) return null;
        var asked = tried?.Root ?? question;
        // Compared with its own exchange, the first question would be taken for a remark about the answer.
        if (tried is not null) talk = talk with { Thread = null, Tried = tried.Said };
        // A refinement that names no device keeps the subject of the questions before it.
        var previous = tried is not null || RelaisMessage.Distinctive(asked).Any(t => t.Subject) ? "" : Text(args, "previous", 600);
        WarmRelaisHarness(modelId, ct: ct);
        progress?.Invoke(tried is null ? "Recherche dans les fiches conservées sur ce poste" : "Recherche d’une autre solution dans les fiches conservées sur ce poste");
        var found = await TicketLibraryRelaisAssistant.AskAsync(store, installation, asked, previous, ct, broad: true, progress: progress, talk: talk).ConfigureAwait(false);
        if (found.Mode is not ("sources" or "undocumented" or "empty" or "incidents")) return null;
        foreach (var source in found.Sources.Take(8))
            if (await store.GetAsync(source.Key, ct).ConfigureAwait(false) is { } ticket && ticket.ContentHash == source.ContentHash)
                run.Observed.Problems[source.Key] = RelaisTicketView.Description(ticket);
        run.PreparedIncident = true;
        if (tried is null) return found;
        run.FollowUpIncident = asked;
        run.AlternativeRequested = true;
        run.Proposed = RelaisDraftReview.DescribesGesture(tried.Answer) ? tried.Answer : "";
        return found.Thread is not { } next ? found : found with
        {
            // The exchange is the one that was just written: the history of the conversation ends with the same words.
            Thread = next with { Question = RelaisVectors.Cut(question, RelaisThread.QuestionCharacters), Root = tried.Root, Said = tried.Said.Concat(next.Said).Distinct(StringComparer.Ordinal).TakeLast(RelaisThread.Keys).ToList() }
        };
    }

    private static RelaisLocalModel RelaisModel() => new(Path.Combine(AppContext.BaseDirectory, "wad", "relais"));

    private async Task<IReadOnlyList<string>> RelaisInstallationsAsync(CancellationToken ct)
    {
        if (SessionLocked || IsFileSource) return [];
        var sources = await TicketLibrary.ReadSourcesAsync(ct).ConfigureAwait(false);
        if (!IsCachedSource) return sources;
        var active = CachedCollectionInstallation();
        return sources.Contains(active, StringComparer.Ordinal) ? [active] : [];
    }
}
