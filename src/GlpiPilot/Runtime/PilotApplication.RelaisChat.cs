using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private static string RelaisChatFile => Path.Combine(AppPaths.DataRoot, RelaisChatPolicy.FileName);
    // Only the server can restore a durable conversation. No actions, browser state or rights are rehydrated.
    private readonly AsyncLocal<RelaisThread?> _relaisHistoryThread = new();
    private RelaisChatSnapshot CurrentRelaisChat() => RelaisChatPolicy.Snapshot(RelaisChatPolicy.Load(RelaisChatFile), ConversationOnly ? "user" : "technical");

    private void RegisterRelaisChatOperations()
    {
        Register("relais.chat.status", (_, _) =>
        {
            if (SessionLocked) throw new InvalidOperationException("Déverrouillez le poste pour lire le contexte du chat.");
            var configuration = RelaisChatPolicy.Load(RelaisChatFile);
            var active = RelaisChatPolicy.Snapshot(configuration, ConversationOnly ? "user" : "technical");
            // The user chat never receives the private technical profile, even through a direct bridge call.
            return Task.FromResult<object?>(new { active, canConfigure = !ConversationOnly && !IsTestMode,
                configuration = ConversationOnly ? null : configuration,
                limits = new { main = RelaisChatPolicy.MainLimit, context = RelaisChatPolicy.ContextLimit, rules = RelaisChatPolicy.RulesLimit, name = RelaisChatPolicy.NameLimit } });
        });
        Register("relais.chat.save", async (args, ct) =>
        {
            RequireRelaisPreferences();
            if (ConversationOnly) throw new InvalidOperationException("La configuration des deux chats nécessite le profil Technicien ou Administrateur.");
            if (!args.TryGetProperty("configuration", out var raw) || raw.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("La configuration des chats est absente.");
            var value = raw.Deserialize<RelaisChatConfiguration>(Json) ?? throw new InvalidDataException("La configuration des chats est vide.");
            // Validate before stopping a component. An invalid edit must not interrupt a valid configuration.
            RelaisChatPolicy.Checked(value);
            ct.ThrowIfCancellationRequested();
            var saved = RelaisChatPolicy.Save(RelaisChatFile, value, value.Revision);
            lock (_relaisBackground) _relaisWarming?.Cancel();
            _relaisChats.Clear(); _relaisActionProof = null;
            Revision++; InvalidatePreparedActions();
            await StopRelaisHarnessAsync(ct).ConfigureAwait(false);
            var active = RelaisChatPolicy.Snapshot(saved, "technical");
            Publish("relais.chat.changed", new { revision = saved.Revision, audience = active.Audience, name = active.Name });
            return new { configuration = saved, active };
        });
        Register("relais.generation.status", (args, _) =>
        {
            var modelId = RelaisChatModelId(args);
            return Task.FromResult<object?>(new { modelId, generation = RelaisGenerationSettings.Describe(modelId, RelaisGenerationOf(args), RelaisReasoningOf(args)) });
        });
    }

    private string RelaisChatModelId(JsonElement args) => ConversationOnly
        ? RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory)
        : Text(args, "modelId", 80, RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory));

    private string RelaisReasoningOf(JsonElement args)
    {
        var value = ConversationOnly ? "fast" : Text(args, "reasoning", 16, "balanced");
        return value is "fast" or "balanced" or "deep" ? value : throw new InvalidDataException("Mode de recherche inconnu.");
    }

    private static RelaisGenerationChoice RelaisGenerationOf(JsonElement args)
    {
        double? temperature = null;
        if (args.TryGetProperty("temperature", out var value) && value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
                throw new InvalidDataException("La température doit être un nombre compris entre 0 et 2, ou automatique.");
            temperature = number;
        }
        return RelaisGenerationSettings.Create(Text(args, "thinking", 16, "auto"), temperature);
    }

    // Forward only explicit ACP activity to the current technical chat. This path
    // bypasses the trial journal, response object, search index and KBZA entirely.
    private void AttachOpenCodeActivity(RelaisTurnFacts facts, string requestId, CancellationToken ct)
    {
        if (requestId.Length == 0 || !facts.Interactive || facts.Measuring || ConversationOnly || IsTestMode) return;
        var revision = Revision;
        var audience = OperatorView().Active;
        var space = RelaisMemorySpace();
        bool Current() => !ct.IsCancellationRequested && !_disposed && !SessionLocked && !ConversationOnly && !IsTestMode
            && Revision == revision && audience == OperatorView().Active && RelaisMemorySpace() == space;
        facts.Activity = (phase, calls, tool, characters, cpuMs) =>
        {
            if (Current()) Publish("relais.opencode", new { requestId, phase, calls, tool, characters, cpuMs });
        };
        // Fragments can split a sensitive value. Hold a line until a newline
        // or the end of the ACP segment and suppress the whole line on doubt.
        var pending = "";
        var previous = "";
        var remaining = 16384;
        facts.ModelNote = fragment =>
        {
            if (remaining <= 0 || !Current()) return;
            if (fragment.Length > remaining) { pending = ""; remaining = 0; return; }
            remaining -= fragment.Length;
            var input = pending + fragment;
            var split = fragment.Length == 0 ? input.Length : input.LastIndexOf('\n') + 1;
            if (fragment.Length != 0)
                foreach (var boundary in new[] { ". ", "? ", "! ", "。", "！", "？" })
                {
                    var found = input.LastIndexOf(boundary, StringComparison.Ordinal);
                    if (found >= 0) split = Math.Max(split, found + boundary.Length);
                }
            pending = input[split..];
            if (split == 0) return;
            var note = input[..split];
            var safe = RelaisMemorySecrets.Found(previous + note) is null;
            previous = note.Length > 256 ? note[^256..] : note;
            if (Current()) Publish("relais.opencode", new { requestId, phase = "model.note",
                note = safe ? note : "[Passage sensible masqué] " });
        };
    }

    private async Task<object?> AnswerWithChatPolicyAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct)
    {
        if (SessionLocked) throw new InvalidOperationException("Déverrouillez le poste pour utiliser le chat.");
        var snapshot = CurrentRelaisChat();
        var choice = RelaisGenerationOf(args);
        var reasoning = RelaisReasoningOf(args);
        await PrepareKbzaForChatAsync(args, ct).ConfigureAwait(false);
        using var facts = new RelaisTurnFacts(reasoning) { Interactive = OpenCodeControlsChat, LiveQuestion = live };
        var requestId = Text(args, "requestId", 80);
        AttachOpenCodeActivity(facts, requestId, ct);
        if (live && requestId.Length > 0 && !RelaisPublic && !ConversationOnly)
        {
            facts.Progress = label =>
            {
                if (!ct.IsCancellationRequested && !SessionLocked && !RelaisPublic && !ConversationOnly)
                    Publish("relais.agent.progress", facts.ProgressEvent(requestId, label));
            };
            facts.FirstFact = text => { if (!ct.IsCancellationRequested && !SessionLocked) Publish("relais.answer.early", new { requestId, text }); };
        }
        using var policy = RelaisChatPolicy.Use(snapshot);
        using var generation = RelaisGenerationSettings.Use(choice, reasoning);
        // A foreground question cancels and drains the current native index page before it uses GLPI.
        using var indexing = await PauseTicketSearchIndexAsync(ct).ConfigureAwait(false);
        // So do the vectors prepared in the background. Resumed between two steps, they start a batch that the next step waits for and loses.
        using var quiet = QuietRelais();
        object? answer;
        string historyNotice = "";
        var revision = Revision;
        var memorySpace = RelaisMemorySpace();
        var previousThread = _relaisHistoryThread.Value;
        var previousTickets = _kbzaTickets.Value;
        _kbzaTickets.Value = new();
        try
        {
            try { _relaisHistoryThread.Value = KbzaOngoing(args, live) ? null : await KbzaHistoryThreadAsync(args, live, ct).ConfigureAwait(false); }
            catch (Exception error) when (RelaisRecall.Unreadable(error) || error is TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                if (SessionLocked || revision != Revision || memorySpace != RelaisMemorySpace()) throw;
                _relaisHistoryThread.Value = null;
                historyNotice = (error is KbzaUnreadException ? "Les tickets de cette conversation n’ont pas tous pu être revérifiés dans GLPI dans le temps prévu"
                    : "Historique KBZA temporairement indisponible") + " : la question actuelle est poursuivie sans reprise des anciens échanges.";
            }
            if (SessionLocked || revision != Revision || memorySpace != RelaisMemorySpace())
                throw new InvalidOperationException("L’identité ou les droits ont changé pendant la reprise de la conversation.");
            answer = await AskWithMemoryAsync(args, live, ask, ct).ConfigureAwait(false);
        }
        finally { _relaisHistoryThread.Value = previousThread; _kbzaTickets.Value = previousTickets; }
        if (JsonSerializer.SerializeToNode(answer, RelaisJson) is not JsonObject node) return answer;
        if (live && !RelaisPublic && !ConversationOnly)
            node["consultation"] = JsonSerializer.SerializeToNode(facts.Summary(), RelaisJson);
        node["chat"] = JsonSerializer.SerializeToNode(new { snapshot.Name, snapshot.Audience, snapshot.Revision }, RelaisJson);
        node["generation"] = JsonSerializer.SerializeToNode(RelaisGenerationSettings.Describe(RelaisChatModelId(args), choice, reasoning), RelaisJson);
        if (historyNotice.Length > 0) node["historyNotice"] = historyNotice;
        return node;
    }
}
