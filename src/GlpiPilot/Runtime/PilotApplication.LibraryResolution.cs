using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private void RegisterLibraryResolutionOperations()
    {
        RegisterRelaisAgentOperations();
        Register("library.relais.status", async (_, ct) =>
        {
            var installations = await RelaisInstallationsAsync(ct).ConfigureAwait(false);
            return new { installations, installed = !IsSimulationInstance && RelaisModel().Installed, model = RelaisModel().Name };
        });
        Register("library.relais.ask", async (args, ct) =>
        {
            var installation = Text(args, "installation", 3000);
            var allowed = await RelaisInstallationsAsync(ct).ConfigureAwait(false);
            if (!allowed.Contains(installation, StringComparer.Ordinal))
                throw new InvalidOperationException("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.");
            var model = RelaisModel();
            // The conversation page shows the step in progress, as for a live answer.
            var requestId = Text(args, "requestId", 80);
            Action<string>? progress = requestId.Length == 0 ? null : label => Publish("relais.agent.progress", new { requestId, tool = "library", label });
            var useModel = Flag(args, "useModel") && !IsSimulationInstance && model.Installed;
            // The thread is the end of this page's conversation: it goes to the local model only and is never kept.
            var talk = new RelaisTalk(Text(args, "thread", 4000), Flag(args, "advice"))
            { Converse = useModel ? (input, token) => model.GenerateChatAsync(input, token) : null };
            var answer = await TicketLibraryRelaisAssistant.AskAsync(TicketLibrary, installation, Text(args, "question", 600),
                Text(args, "previous", 600), useModel ? model.GenerateAsync : null, ct, broad: Flag(args, "broad"), progress: progress, talk: talk).ConfigureAwait(false);
            if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
            return answer;
        });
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
