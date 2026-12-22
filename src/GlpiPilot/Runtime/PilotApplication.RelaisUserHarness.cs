using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Self-service has its own tools. It never enters the technician toolbox, even when both use the same component.
    private async Task<object?> AnswerRelaisUserHarnessAsync(RelaisTurn turn, string modelId, CancellationToken ct)
    {
        var chat = turn.Chat;
        await RequireRelaisUserTurnAsync(chat, ct, fresh: true);
        if (RelaisMessage.Alone(turn.Question) is { } courtesy)
            return TalkRelais(chat, RelaisMessage.Greeting, courtesy, turn.Steps, turn.Trace);
        await PrepareRelaisDocumentThreadAsync(turn, ct);
        var prior = await RelaisUserContextAsync(turn, ct);
        await RelaisRecall.SettleAsync(turn.Talk, chat.Installation, publicOnly: true, turn.Question, ct);
        await RequireRelaisUserTurnAsync(chat, ct);
        var kept = turn.Talk.Recall?.Lines ?? [];
        // No private ticket numbers are appended. Previous words are context, never a current source.
        var previous = RelaisHarnessAnswer.Previous(chat.PreviousAnswer, []);
        var known = string.Join('\n', kept.Prepend(chat.PreviousQuestion).Prepend(turn.Question));
        var tools = new RelaisUserTools(this, turn, prior);
        var result = await AskRelaisHarnessAsync(modelId, "fast", RelaisHarnessConfig.Prompt(turn.Question, chat.PreviousQuestion, previous, kept, past: turn.Talk.Recall?.Past),
            known + "\n" + previous, tools, label =>
            {
                turn.Stage(label);
                if (label.StartsWith("Je ", StringComparison.Ordinal) && label is not (RelaisHarness.Preparing or RelaisHarness.Thinking))
                    turn.Trace("harness", label);
            }, null, ct);
        turn.Stage("");
        if (!result.Answered)
        {
            turn.Talk.Recall?.Reopen();
            turn.Trace("harness-failed", RelaisHarnessAnswer.Failed(result.Stop));
            return null;
        }
        // CurrentAsync checked the sources after generation, including publication. Check the owner again even when only FAQ was read
        // and no ticket scope was established.
        await RequireRelaisUserTurnAsync(chat, ct);
        var (text, used, _) = RelaisHarnessAnswer.Sourced(result, tools, turn.Question, chat.Thread, turn.Talk.Recall);
        ReportRelaisComponent("opencode", "used", RelaisHarnessUseDetail(result.Calls), result.Calls);
        if (_relaisProbe is { } probe) { probe.SynthesisVerified = used.Count > 0; probe.Figures = null; }
        if (used.Count == 0)
        {
            chat.SupportIssue = turn.Request;
            var answer = turn.Refused ? RelaisNoAccess : RelaisNoSolution;
            KeepRelaisTurn(chat, turn.Question, answer, []);
            return new { conversationId = chat.Id, answer, ticketDraft = DraftFromRequest(turn.Request, ""), steps = turn.Steps,
                sources = Array.Empty<RelaisAgentCitation>(), hasMore = false };
        }
        var pieces = used.Select(source => source.Conversation is { } conversation
            ? new RelaisPiece(conversation.EvidenceText, new(conversation.Key, conversation.Label, conversation.EvidenceText, "", "") { Conversation = conversation }) { Title = conversation.Title }
            : tools.Piece(source.Help ?? throw new InvalidDataException("Une source non autorisée a été proposée pour ce profil."))).ToList();
        // Original provenance stays with the host for permission checks and persistence. Only public text and label are returned.
        var sources = pieces.Select(piece => piece.Source.Conversation is not null ? piece.Source
            : piece.Source with { TicketId = "", Url = "", Label = piece.Source.Help!.Label, Text = piece.Source.Help.Text }).ToList();
        if (chat.Thread is null || chat.SupportIssue.Length == 0) chat.SupportIssue = turn.Request;
        KeepRelaisTurn(chat, turn.Question, text, pieces, "", chat.Thread);
        return new
        {
            conversationId = chat.Id, mode = "written", answer = text,
            points = sources.Select(source => new RelaisLocalPoint(source.Key, source.Help?.Text ?? "", []) { Conversation = source.Conversation }).ToList(),
            sources, unverified = Array.Empty<string>(), mark = RelaisHarnessAnswer.Mark(tools, used.Count, result),
            steps = turn.Steps, stopReason = "", hasMore = false, observedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task RequireRelaisUserTurnAsync(RelaisConversation chat, CancellationToken ct, bool fresh = false)
    {
        ct.ThrowIfCancellationRequested();
        bool Holds() => chat.Audience == "user" && ConversationOnly && chat.SupportIdentity.Length > 0
            && ReferenceEquals(FindRelaisConversation(chat.Id), chat);
        if (!Holds()) throw new RelaisScopeChangedException("La session du portail ou le profil de cette conversation a changé.");
        if (fresh) await Browser.VerifyRelaisSupportIdentityAsync(Settings.Copy(), chat.SupportIdentity, ct);
        if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
        if (!Holds()) throw new RelaisScopeChangedException("La session du portail ou le profil de cette conversation a changé.");
    }

    private sealed record RelaisUserContext(IReadOnlyList<RelaisHelpReceipt> Help, IReadOnlyList<RelaisConversationSource> Conversations);

    private static string RelaisHelpDependencyKey(RelaisHelpReceipt receipt) => RelaisHelpReceipt.Prefix + RelaisMemoryRules.Fingerprint(receipt.Encode());

    private void ForgetRelaisUserContext(RelaisConversation chat, RelaisUserContext context)
    {
        var keys = context.Help.Select(RelaisHelpDependencyKey).Concat(context.Conversations.Select(source => source.Key)).ToHashSet(StringComparer.Ordinal);
        _kbzaObserved.Value?.RemoveAll(source => keys.Contains(source.Key));
        chat.Cited = []; chat.Thread = null; chat.PreviousQuestion = ""; chat.PreviousAnswer = "";
    }

    private async Task<RelaisUserContext> RelaisUserContextAsync(RelaisTurn turn, CancellationToken ct)
    {
        var receipts = turn.Chat.Cited.Where(piece => piece.Source.Conversation is null).Select(piece => piece.HelpReceipt).ToList();
        var conversations = turn.Chat.Cited.Select(piece => piece.Source.Conversation).OfType<RelaisConversationSource>()
            .Concat(turn.Chat.Thread?.ConversationSources ?? []).Distinct().ToList();
        var context = new RelaisUserContext(receipts.OfType<RelaisHelpReceipt>().ToList(), conversations);
        // Older live replies have no durable help receipt. An explicit new subject also drops Thread/Cited while the legacy planner
        // retains PreviousAnswer. Neither orphaned text nor an unproven passage is silently fed to the user model.
        if (turn.Chat.Thread is null && turn.Chat.PreviousAnswer.Length > 0 || receipts.Any(receipt => receipt is null)
            || !await RelaisUserContextCurrentAsync(turn, context, ct))
        {
            ForgetRelaisUserContext(turn.Chat, context);
            turn.Trace("sources", "Le contexte précédent n’est plus vérifiable ; la recherche repart des sources autorisées actuelles.");
            return new([], []);
        }
        _kbzaObserved.Value?.AddRange(context.Help.Select(receipt => new KbzaSource(RelaisHelpDependencyKey(receipt), "", "", Help: receipt.Encode())));
        _kbzaObserved.Value?.AddRange(context.Conversations.Select(KbzaDependency));
        return context;
    }

    private async Task<bool> RelaisUserContextCurrentAsync(RelaisTurn turn, RelaisUserContext context, CancellationToken ct)
    {
        var scope = RelaisKbzaScope.Of(turn.Chat.Installation, true, RelaisMemoryRules.Fingerprint(turn.Chat.SupportIdentity));
        foreach (var receipt in context.Help)
            if (!await RelaisHelpVisibleAsync(scope, receipt, live: true, ct)) return false;
        return context.Conversations.Count == 0 || turn.Talk.Conversations is { } archive && await archive.Current(context.Conversations, ct);
    }

    private sealed class RelaisUserTools(PilotApplication app, RelaisTurn turn, RelaisUserContext? prior = null)
        : RelaisToolbox(Recalls(app, turn), talk: PublicTalk(app, turn))
    {
        private sealed record Proof(RelaisHelpSource Help, RelaisPiece Piece);
        private readonly Dictionary<string, Proof> proofs = new(StringComparer.Ordinal);
        internal override IReadOnlyList<string> AllowedNames => UserNames;

        // AllowedNames prevents these calls; the methods also refuse if a future host calls them directly.
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) => throw Technical();
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) => throw Technical();
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => throw Technical();
        protected override Task<(object? Action, string Told)> PrepareAsync(string request, CancellationToken ct) => throw Technical();
        private static RelaisToolException Technical() => new("Cet outil n’est pas autorisé pour le profil Utilisateur.");

        protected override async Task<IReadOnlyList<RelaisHelpSource>> SearchHelpAsync(string question, CancellationToken ct)
        {
            return await HeldAsync(app, turn, async () =>
            {
                var asked = turn with { Question = question, Reading = new(RelaisReading.Question, "", question),
                    Vector = await RelaisRecall.VectorAsync(turn.Talk, turn.Chat.Installation, publicOnly: true, question, question, ct) };
                var found = await app.SearchRelaisPiecesAsync(asked, ct);
                turn.Refused |= asked.Refused;
                var beside = RelaisAnswer.Beside(asked.Asked, question, found.Select(piece => (piece.Title, piece.Closeness)).ToList(), found.Any(piece => piece.Precise),
                    await RelaisSheets.RankAsync(app.TicketLibrary, turn.Talk.Sheets, question, asked.Vector, ct, turn.Talk.Recall, turn.Talk.Meaning, turn.Talk.Rank), turn.Talk.Sheets);
                var sheets = beside.Sheets.Select(sheet => RelaisSheetPiece(turn.Chat, sheet));
                var pieces = (beside.First ? sheets.Concat(found) : found.Concat(sheets)).Where(piece => piece.Source.Text.Length > 0).Take(3);
                var result = new List<RelaisHelpSource>();
                foreach (var piece in pieces)
                {
                    var kind = piece.IsSheet ? "sheet" : piece.Source.TicketId.Length > 0 ? "solution" : "faq";
                    var label = kind == "solution" ? "Solution publique vérifiée" : kind == "sheet" ? "Fiche intégrée · " + piece.Source.Label : piece.Source.Label;
                    var previous = proofs.Values.FirstOrDefault(proof => proof.Piece.Key == piece.Key && proof.Piece.Source.Text == piece.Source.Text);
                    var help = new RelaisHelpSource(previous?.Help.Key ?? RelaisHelpReceipt.Prefix + Guid.NewGuid().ToString("N"), kind, label, RelaisHelpReceipt.Excerpt(piece.Source.Text));
                    proofs[help.Key] = new(help, piece);
                    result.Add(help);
                }
                return (IReadOnlyList<RelaisHelpSource>)result;
            }, ct);
        }

        internal RelaisPiece Piece(RelaisHelpSource source)
        {
            if (!proofs.TryGetValue(source.Key, out var proof) || proof.Help != source)
                throw new InvalidDataException("Le passage d’aide n’a pas été lu pour cette question.");
            var original = proof.Piece.Source;
            return proof.Piece with { Source = original with { Key = source.Key, Help = source } };
        }

        protected override Task<RelaisHelpSource?> ReadHelpAsync(string key, CancellationToken ct) => HeldAsync(app, turn, async () =>
        {
            if (!proofs.TryGetValue(key, out var proof)) return null;
            return await CurrentProofAsync(proof, new(StringComparer.Ordinal), ct) ? proof.Help : null;
        }, ct);

        protected override async Task<bool> HelpCurrentAsync(IReadOnlyList<RelaisHelpSource> sources, CancellationToken ct)
        {
            // Articles from one bounded FAQ search share this revalidation, never a stale result from a previous call.
            var articles = new Dictionary<string, IReadOnlyList<RelaisPublicFaqHit>>(StringComparer.Ordinal);
            foreach (var source in sources)
                if (!proofs.TryGetValue(source.Key, out var proof) || proof.Help != source || !await CurrentProofAsync(proof, articles, ct)) return false;
            return true;
        }

        private async Task<bool> CurrentProofAsync(Proof proof, Dictionary<string, IReadOnlyList<RelaisPublicFaqHit>> articles, CancellationToken ct)
        {
            var source = proof.Piece.Source;
            var receipt = proof.Piece.HelpReceipt;
            if (receipt is null || receipt.Kind != proof.Help.Kind || receipt.Passage != proof.Help.Text) return false;
            if (proof.Help.Kind == "sheet") return turn.Talk.Sheets.Any(sheet => sheet.Key == receipt.Source && sheet.Title == receipt.Title
                && sheet.Answer.Contains(receipt.Passage, StringComparison.Ordinal));
            if (proof.Help.Kind == "solution")
            {
                var held = new RelaisSolutionSource(proof.Piece.Key, new(source.TicketId, source.Url), "", "Solution", null, "", "", source.Text);
                return await app.CorroborateRelaisAsync(turn.Chat, held, ct) is { } checkedSource && checkedSource.Excerpt == source.Text;
            }
            if (proof.Help.Kind != "faq" || source.Url.Length == 0 || !source.Label.StartsWith("FAQ GLPI · ", StringComparison.Ordinal)) return false;
            if (!articles.TryGetValue(receipt.Query, out var current))
                articles[receipt.Query] = current = await app.Browser.SearchPublicFaqAsync(app.Settings.Copy(), receipt.Query, ct);
            return current.Any(article => article.Url == receipt.Source && article.Title == receipt.Title
                && article.Text.Contains(receipt.Passage, StringComparison.Ordinal));
        }

        internal override Task<bool> CurrentAsync(CancellationToken ct) => HeldAsync(app, turn, async () =>
        {
            if (prior is not null && !await app.RelaisUserContextCurrentAsync(turn, prior, ct))
            { app.ForgetRelaisUserContext(turn.Chat, prior); return false; }
            return await base.CurrentAsync(ct);
        }, ct);

        private static RelaisRecalling? Recalls(PilotApplication app, RelaisTurn turn) =>
            turn.Talk.Recall?.Recalling(turn.Chat.Installation, publicOnly: true) is not { } recall ? null
                : (subject, ct) => HeldAsync(app, turn, () => recall(subject, ct), ct);

        private static RelaisTalk PublicTalk(PilotApplication app, RelaisTurn turn)
        {
            if (!turn.User || turn.Talk.Where != "user") throw Technical();
            var archive = turn.Talk.Conversations;
            return turn.Talk with { Documents = null, Conversations = archive is null ? null : new(
                (query, ct) => HeldAsync(app, turn, () => archive.Search(query, ct), ct),
                (anchor, ct) => HeldAsync(app, turn, () => archive.Read(anchor, ct), ct),
                archive.Current) };
        }

        private static async Task<T> HeldAsync<T>(PilotApplication app, RelaisTurn turn, Func<Task<T>> read, CancellationToken ct)
        {
            await app.RequireRelaisUserTurnAsync(turn.Chat, ct);
            try { return await read(); }
            finally { await app.RequireRelaisUserTurnAsync(turn.Chat, ct, fresh: true); }
        }
    }
}
