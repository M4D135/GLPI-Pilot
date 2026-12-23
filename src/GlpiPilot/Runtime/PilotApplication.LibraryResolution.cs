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
        RegisterAssistant();
        RegisterStudy();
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
        // The assistant also reads the GLPI that is open, which may have no ticket here yet.
        var open = Way == AnswerWay.Assistant && RelaisOnline && installation == ObjectIdentity.Installation(Settings.PortalUrl);
        if (installation.Length > 0 && !open && !allowed.Contains(installation, StringComparer.Ordinal))
            throw new InvalidOperationException("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.");
        var model = Text(args, "modelId", 80) is { Length: > 0 } id ? new RelaisLocalModel(RelaisModelCatalog.PackDirectory, id) : RelaisModel();
        // The conversation page shows the step in progress, as for a live answer.
        var requestId = Text(args, "requestId", 80);
        Action<string>? progress = requestId.Length == 0 ? null : label => Publish("relais.agent.progress", new { requestId, tool = "library", label });
        // The bench can ask what the search alone finds: the model is then neither loaded nor asked.
        var useModel = !Flag(args, "searchOnly") && (OpenCodeControlsChat || Flag(args, "useModel")) && (RelaisTestModel is not null || !IsSimulationInstance && model.Installed);
        using var quiet = QuietRelais();
        var talk = RelaisTalkOf(args, "cache", model, useModel && !OpenCodeControlsChat ? RelaisWriterOf(model) : null);
        if (OpenCodeControlsChat) talk = talk with { Quotes = true };
        var notice = "";
        var componentModel = Text(args, "modelId", 80, RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory));
        var reasoning = Text(args, "reasoning", 16, "balanced");
        if (reasoning is not ("fast" or "balanced" or "deep")) throw new InvalidDataException("Mode de raisonnement inconnu.");
        if (Way == AnswerWay.Assistant)
        {
            var told = await AnswerAssistantAsync(args, fixture ?? TicketLibrary, installation, talk, reasoning, progress, ct).ConfigureAwait(false);
            if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
            return Told(told, "");
        }
        var orchestrated = useModel && OperatorView().Active != "user";
        DescribeRelaisHarnessUse(componentModel, useModel);
        if (OpenCodeControlsChat && RelaisModelBarrier() is not null) orchestrated = false;
        using var again = orchestrated ? RelaisDeepAgain(componentModel, ct) : null;
        if (orchestrated && RelaisHarnessReady(componentModel))
        {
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
            RelaisPresent.ForDisplay(Text(args, "question", LongestMessage), said, before);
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

    /// <summary>The GLPI whose exchanges this computer keeps: those of its tickets, and the one that is open, which may have no ticket here yet.</summary>
    private async Task<IReadOnlyList<string>> RelaisMemoryInstallationsAsync(CancellationToken ct)
    {
        var kept = await RelaisInstallationsAsync(ct).ConfigureAwait(false);
        return RelaisOnline && ObjectIdentity.Installation(Settings.PortalUrl) is var open && !kept.Contains(open, StringComparer.Ordinal) ? [.. kept, open] : kept;
    }
}
