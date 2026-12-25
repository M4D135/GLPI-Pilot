using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Runtime;

// The memory of the assistant: what a message asks to keep or to forget, the cards that confirm it, and what it does to a question of the
// page. Explicit instructions keep their confirmation flow; KBZA separately captures conversations when history is enabled.
public sealed partial class PilotApplication
{
    private static readonly TimeSpan RelaisSeenLife = TimeSpan.FromMinutes(5), RelaisSeenTime = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan RelaisProposalLife = TimeSpan.FromHours(12);
    private readonly AsyncLocal<RelaisRecall?> _relaisRecall = new();
    private RelaisMemoryStore? _relaisMemory;
    private RelaisMemoryStore RelaisMemory => _relaisMemory ??= new(DataPath(RelaisMemoryStore.FileName), RelaisTestCipher);
    // The runtime checks seal the memory where the account of Windows cannot, and say who uses the profile of end users.
    private RelaisMemoryCipher? RelaisTestCipher { get; set; }
    private string? RelaisTestIdentity { get; set; }

    /// <summary>What waits for a confirmation: sealed in memory as the file seals what is kept. The token and executable proposal are
    /// never written; conversation history may retain the person's request as an unconfirmed observation.</summary>
    private sealed record RelaisProposal(string Token, byte[] Closed, bool Live, bool Public, string Owner, DateTimeOffset ExpiresAt);
    /// <summary>What one preview showed to one person: the memories of the file, and what was waiting with them.</summary>
    private sealed record RelaisErasure(string StoreToken, bool All, HashSet<string> Identities, string Space, DateTimeOffset ExpiresAt);
    /// <summary>What one question asks GLPI about the tickets memories are tied to, and the rights it was told under.</summary>
    private sealed class RelaisSight(string conversation, string requestId)
    {
        public string Conversation { get; } = conversation;
        public string RequestId { get; } = requestId;
        public string Scope { get; set; } = "";
        public bool ScopeChanged { get; set; }
        public int Checks { get; set; }
        public int Skipped { get; set; }
        public System.Diagnostics.Stopwatch Asking { get; } = new();
    }
    // Windows locks the session on its own thread.
    private readonly ConcurrentDictionary<string, RelaisProposal> _relaisProposals = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RelaisErasure> _relaisErasures = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (bool Seen, DateTimeOffset At)> _relaisSeen = new(StringComparer.Ordinal);
    // The solved tickets that the assistant read in GLPI. A person says of one « A réglé » before this computer keeps it.
    private readonly ConcurrentDictionary<string, (string Installation, string Passage)> _relaisRead = new(StringComparer.Ordinal);
    // The texts shown lately, by audience: a sentence to keep is read against them.
    private readonly ConcurrentQueue<(bool Public, string Text)> _relaisShown = new();

    private void RegisterRelaisMemoryOperations()
    {
        RegisterRelaisKbzaOperations();
        // A file that is no memory any more says so in words.
        void Memory(string name, Func<JsonElement, CancellationToken, Task<object?>> run) => Register(name, (args, ct) => ReadableAsync(() => run(args, ct)));
        Memory("relais.memory.list", RelaisMemoryListAsync);
        Memory("relais.memory.save", RelaisMemorySaveAsync);
        Memory("relais.memory.dismiss", (args, _) => Task.FromResult<object?>(new { dismissed = _relaisProposals.TryRemove(Text(args, "token", 64), out RelaisProposal? _) }));
        Memory("relais.memory.feedback", RelaisMemoryFeedbackAsync);
        Memory("relais.memory.correct", RelaisMemoryCorrectAsync);
        Memory("relais.memory.forget.preview", RelaisMemoryForgetPreviewAsync);
        Memory("relais.memory.clear.preview", RelaisMemoryClearPreviewAsync);
        // Forgetting is always the click that follows a preview.
        Memory("relais.memory.forget", RelaisMemoryForgetAsync);
        Memory("relais.memory.export", RelaisMemoryExportAsync);
    }

    /// <summary>Nothing of the memory stays open while the session is locked.</summary>
    private void CloseRelaisMemory()
    {
        ClearRelaisFiles();
        CloseKbza();
        _ = (RelaisKbzaTest ?? _relaisKbza)?.StopAsync();
        _lastInterrupted = null;
        lock (_relaisDocumentsGate) { _documentScan = null; _relaisSelection = null; }
        _relaisMemory?.Close();
        _relaisSeen.Clear(); _relaisRead.Clear(); _relaisErasures.Clear(); _relaisShown.Clear();
    }

    private void RequireRelaisMemory(JsonElement args, bool confirmed = false)
    {
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        if (confirmed && !Flag(args, "confirmed")) throw new InvalidOperationException("Confirmez d’abord : la mémoire n’enregistre et n’oublie rien sans un clic.");
    }
    private bool RelaisPublic => ConversationOnly;
    /// <summary>Whose memory it is. The space of end users belongs to the GLPI account that was proven: without it there is none.</summary>
    private string RelaisMemoryOwner()
    {
        if (!RelaisPublic) return "";
        return RelaisMemoryRules.Fingerprint(RelaisTestIdentity ?? Browser.RequireRelaisSupportIdentity(Settings));
    }
    private string RelaisMemorySpace() => RelaisPublic + "|" + RelaisMemoryOwner();
    private bool IsMine(RelaisMemoryItem item, string owner) => item.Public == RelaisPublic && item.Owner == owner;
    private static async Task<object?> ReadableAsync(Func<Task<object?>> run)
    {
        try { return await run().ConfigureAwait(false); }
        catch (SqliteException) { throw new InvalidDataException(UnreadableMemory); }
    }
    private const string UnreadableMemory = "Le fichier de la mémoire ne peut pas être lu.";

    // ----- A question of the page -----
    /// <summary>Answers a question with the memory: what speaks to it makes a card, anything else is asked with what is kept. A message may
    /// be asked as it is, whatever it looks like.</summary>
    private Task<object?> AskWithMemoryAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct) =>
        AskWithComponentsAsync(args, () => AskWithKbzaAsync(args, live, (a, step) => AskWithMemoryCoreAsync(a, live, ask, step), ct), ct,
            skipPreparation: IsDirectLiveClarification(args, live));

    private static bool RecallRequested(JsonElement args) =>
        Flag(args, "memory", true) && !args.TryGetProperty("branchRefs", out _);

    private async Task<object?> AskWithMemoryCoreAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct)
    {
        var execution = _relaisExecution.Value;
        if (execution is not null) execution.KbzaConfirmed = false;
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        if (IsDirectLiveClarification(args, live))
        {
            ReportRelaisComponent("kbza", "skipped", "Clarification demandée avant toute recherche et sans rappel KBZA.");
            return await ask(args, ct).ConfigureAwait(false);
        }
        if (!RecallRequested(args))
        {
            // An examination leaves the memory out on purpose, since a conversation kept about the hidden ticket could give its answer away.
            // Nothing is left to confirm: the model answers as it does on the page.
            if (execution is not null && RelaisExamVeil.Active) execution.KbzaConfirmed = true;
            ReportRelaisComponent("kbza", "skipped", "Rappel des souvenirs désactivé pour cette demande.");
            return await ask(args, ct).ConfigureAwait(false);
        }
        // Validate the same actor and the same live conversation before any recall, including
        // short requests which never reach an agent search or an OpenCode tool.
        var published = RelaisPublic;
        var revision = Revision;
        var conversation = Text(args, "conversationId", 64);
        var chat = live && conversation.Length > 0 ? FindRelaisConversation(conversation) : null;
        if (live)
        {
            var audience = OperatorView().Active;
            var requested = Text(args, "audience", 16, audience);
            if (!RelaisOnline || (requested == "it" ? "tech" : requested) != audience || conversation.Length > 0 && chat is null)
                return await ask(args, ct).ConfigureAwait(false);
        }
        string owner;
        try { owner = RelaisMemoryOwner(); }
        catch (InvalidOperationException) { return await ask(args, ct).ConfigureAwait(false); }
        if (RelaisMemory.Available && !Flag(args, "plain") &&
            await ReadableAsync(() => RelaisMemoryReplyAsync(args, live, owner, ct)).ConfigureAwait(false) is { } card) return card;
        var sight = new RelaisSight(conversation, Text(args, "requestId", 80));
        void Current()
        {
            ct.ThrowIfCancellationRequested();
            if (sight.ScopeChanged || SessionLocked || revision != Revision || published != RelaisPublic ||
                live && !RelaisOnline ||
                owner != RelaisMemoryOwner() || chat is not null && FindRelaisConversation(conversation) != chat)
                throw new RelaisScopeChangedException("La session ou les droits ont changé pendant le rappel.");
        }
        var rerank = RelaisTurnFacts.Current?.Measuring != true || Flag(args, "rerank");
        var recall = RelaisRecallOf(live, owner, sight, rerank, Text(args, "omitMemory", 200));
        var previous = _relaisRecall.Value;
        object? result;
        _relaisRecall.Value = recall;
        try
        {
            var question = RelaisVectors.Cut(Text(args, "question", LongestMessage).Trim(), 2000);
            if (!published && chat is not null && LiveRetryFeedback(question) && LiveIncidentForRetry(chat).Length > 0)
                question = RetryQuestion(chat);
            if (question.Length > 0)
            {
                var installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false);
                Current();
                await RelaisRecall.SettleAsync(RelaisAgentTalk(), installation, published, question, ct).ConfigureAwait(false);
                Current();
                if (live && !published && sight.Scope.Length > 0)
                {
                    await Browser.VerifyRelaisScopeAsync(Settings.Copy(), sight.Scope, ct).ConfigureAwait(false);
                    Current();
                    if (chat is not null) BindRelaisScope(chat, sight.Scope);
                    recall.LiveScope = sight.Scope;
                }
                recall.KeepForTurn();
            }
            result = await ask(args, ct).ConfigureAwait(false);
            Current();
        }
        catch
        {
            if (execution is not null) execution.KbzaConfirmed = false;
            throw;
        }
        finally { _relaisRecall.Value = previous; }
        ShownRelais(result, live);
        var steps = sight.Skipped == 0 ? recall.Steps : [.. recall.Steps, $"Mémoire : {(sight.Skipped == 1 ? "un souvenir lié à un ticket n’a pas été vérifié" : sight.Skipped + " souvenirs liés à un ticket n’ont pas été vérifiés")} dans GLPI, et n’a pas servi."];
        if (recall.Notes.Count == 0 && steps.Count == 0) return result;
        await recall.CountAsync(ct).ConfigureAwait(false);
        if (result is RelaisLocalAnswer local)
            return local with { Memory = recall.Notes, Steps = [.. local.Steps, .. steps.Select(step => new RelaisLocalStep(step))] };
        var answer = JsonSerializer.SerializeToNode(result, RelaisJson) as JsonObject;
        if (answer is null) return result;
        answer["memory"] = JsonSerializer.SerializeToNode(recall.Notes, RelaisJson);
        if (answer["steps"] is JsonArray shown)
            foreach (var step in steps) shown.Add(JsonSerializer.SerializeToNode(new RelaisAgentStep("memory", step), RelaisJson));
        return answer;
    }

    private void ShownRelais(object? result, bool live)
    {
        IEnumerable<string> texts = result is RelaisLocalAnswer local
            ? local.Sources.Select(source => source.Excerpt).Concat(local.Points.Select(point => point.Quote)).Append(local.Message).Append(local.Sheet?.Text ?? "")
            : live && _relaisChats.Values.MaxBy(chat => chat.LastUse) is { } chat ? chat.Citations.TakeLast(24).Select(citation => citation.Text).Append(chat.PreviousAnswer) : [];
        foreach (var text in texts.Where(text => text.Length > 0)) _relaisShown.Enqueue((RelaisPublic, text));
        while (_relaisShown.Count > RelaisMemoryThresholds.Shown) _relaisShown.TryDequeue(out _);
    }

    /// <summary>The memory around one question. What is tied to a ticket is served only while it is seen: in the kept tickets, or in GLPI by
    /// this session. An end user sees no ticket of anyone, and nothing kept in that space names one.</summary>
    private RelaisRecall RelaisRecallOf(bool live, string owner, RelaisSight sight, bool rerank = false, string omitted = "") => new(RelaisMemory)
    {
        Vectors = RelaisMeaningVectors, Meaning = RelaisMeaningForTurn, Owner = owner,
        Sees = live ? (item, ct) => SeesRelaisTicketAsync(item, sight, ct) : (item, ct) => SeesKeptTicketAsync(item, sight, ct),
        Omitted = omitted, KeepsFailed = Way == AnswerWay.Assistant,
        Episodes = (installation, published, question, ct) => KbzaRecallAsync(installation, published, question, owner, live, sight, ct, rerank)
    };
    private async Task<bool> KeepsTicketAsync(RelaisMemoryItem item, CancellationToken ct) =>
        item.Ticket.Length == 0 || await TicketLibrary.GetAsync(item.Ticket, ct).ConfigureAwait(false) is { } kept && kept.Installation == item.Installation;

    /// <summary>A ticket that this computer keeps, else one that the open GLPI still shows to this account: the assistant answers from both.</summary>
    private async Task<bool> SeesKeptTicketAsync(RelaisMemoryItem item, RelaisSight sight, CancellationToken ct)
    {
        if (await KeepsTicketAsync(item, ct).ConfigureAwait(false)) return true;
        if (ConversationOnly || !RelaisOnline || item.Installation != ObjectIdentity.Installation(Settings.PortalUrl) || !Browser.HasMatchingBrowserContext(Settings)) return false;
        // What a slow GLPI could not tell in time does not serve this time.
        if (sight.Asking.Elapsed > RelaisSeenTime) { sight.Skipped++; return false; }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(RelaisSeenTime - sight.Asking.Elapsed);
        sight.Asking.Start();
        try { return await SeesRelaisTicketAsync(item, sight, limit.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is Microsoft.Playwright.PlaywrightException or OperationCanceledException) { ct.ThrowIfCancellationRequested(); sight.Skipped++; return false; }
        finally { sight.Asking.Stop(); }
    }

    private string RelaisTicketSeen(string scope, string ticket) => Settings.ActiveSourceId + "|" + Revision + "|" + scope + "|" + ticket;

    // The first answer of GLPI to a question tells under which rights it is asked: what was seen before counts only under the same ones.
    private async Task<bool> SeesRelaisTicketAsync(RelaisMemoryItem item, RelaisSight sight, CancellationToken ct)
    {
        string Session(string scope) => RelaisTicketSeen(scope, item.Ticket);
        if (sight.Scope.Length > 0 && _relaisSeen.TryGetValue(Session(sight.Scope), out var known) && known.At > DateTimeOffset.UtcNow - RelaisSeenLife) return known.Seen;
        if (sight.Checks == RelaisMemoryThresholds.Checks) { sight.Skipped++; return false; }
        if (sight.Checks++ == 0 && sight.RequestId.Length > 0) Publish("relais.agent.progress", new { requestId = sight.RequestId, tool = "stage", label = "Vérification de ce qui est retenu" });
        try
        {
            var page = await Browser.SearchRelaisLiveAsync(Settings.Copy(), new(TicketId: item.TicketId), null, ct);
            var expected = sight.Scope.Length > 0 ? sight.Scope : FindRelaisConversation(sight.Conversation)?.Scope ?? "";
            // Rights that changed since prove nothing.
            if (page.Scope.Length == 0) return false;
            if (expected.Length > 0 && page.Scope != expected)
            {
                // A failed bridge callback can otherwise look like a simple empty recall.
                sight.ScopeChanged = true;
                throw new RelaisScopeChangedException("Le périmètre GLPI a changé pendant le rappel.");
            }
            sight.Scope = page.Scope;
            var seen = page.Rows.Count == 1 && RelaisTicketKey(page.Rows[0].Id, page.Rows[0].Url) == item.Ticket;
            if (_relaisSeen.Count >= 64) _relaisSeen.Clear();
            _relaisSeen[Session(page.Scope)] = (seen, DateTimeOffset.UtcNow);
            return seen;
        }
        // Not proven is not seen.
        catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException) { ct.ThrowIfCancellationRequested(); return false; }
    }

    /// <summary>What a message asks of the memory. A long one is read by its first words, wherever this is asked.</summary>
    private static RelaisMemoryCommand? MemoryOrder(string question) => RelaisMemoryCommand.Read(RelaisVectors.Cut(question, 2000));

    private async Task<object?> RelaisMemoryReplyAsync(JsonElement args, bool live, string owner, CancellationToken ct)
    {
        var whole = Text(args, "question", LongestMessage).Trim();
        if (MemoryOrder(whole) is not { } command || Way == AnswerWay.Assistant && WarnsRequester(args, whole)) return null;
        var question = RelaisVectors.Cut(whole, 2000);
        var conversation = Text(args, "conversationId", 64);
        object Reply(string message, object? card) => new
        {
            mode = "memory", conversationId = conversation, message, answer = message, memoryCard = card, sources = Array.Empty<object>(), steps = Array.Empty<object>(), hasMore = false
        };
        if (command.Verb == RelaisMemoryCommand.Keep)
        {
            RelaisMemoryItem item;
            try
            {
                item = RelaisMemoryRules.Checked(new()
                {
                    Kind = command.Kind, Text = command.Text, Term = command.Term, Meaning = command.Meaning, Message = RelaisVectors.Cut(question, RelaisMemoryThresholds.Text), Conversation = conversation,
                    Installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), Public = RelaisPublic, Owner = owner, Author = Environment.UserName
                });
                var thread = RelaisThreadOf(args);
                await RefuseCopyAsync(item, [thread?.Answer ?? ""], ct).ConfigureAwait(false);
            }
            catch (RelaisMemoryRefusedException refused) { return Reply(refused.Message, new { action = "refused" }); }
            return Reply("À confirmer avant d’être retenu.", ProposalView(Propose(item, live)));
        }
        if (command.Verb == RelaisMemoryCommand.ForgetAll) return Reply("Tout effacer retire tous les souvenirs, définitivement.", new { action = "clear" });
        IReadOnlyList<RelaisMemoryItem> items;
        List<RelaisMemoryItem> mine;
        int tied;
        try { (items, mine, tied) = await RelaisMemoryHereAsync(args, live, owner, ct).ConfigureAwait(false); }
        // A message that may only be a search is one where nothing can be read.
        catch (Exception error) when (!command.Certain && RelaisRecall.Unreadable(error)) { ct.ThrowIfCancellationRequested(); return null; }
        var elsewhere = tied == 0 || RelaisPublic ? "" : (tied == 1 ? "Un souvenir lié à un ticket se revoit" : tied + " souvenirs liés à un ticket se revoient") + " dans Réglages › Assistant › Mémoire.";
        if (command.Verb == RelaisMemoryCommand.List)
            return Reply(mine.Count == 0 ? (tied == 0 ? "Aucun souvenir pour le moment. Écrivez par exemple « retiens que … » ou « chez nous, X veut dire Y »." : "Aucun souvenir à montrer ici.")
                : mine.Count == 1 ? "Un souvenir est retenu." : mine.Count + " souvenirs sont retenus.", new { action = "list", items = mine.OrderByDescending(i => i.CreatedAt).Take(RelaisMemoryThresholds.Pending).Select(item => MemoryView(item, items)).ToList(), total = mine.Count, elsewhere });
        var found = Matching(mine, command.Text);
        if (found.Count == 0 && !command.Certain) return null;
        return Reply(found.Count == 0 ? $"Aucun souvenir ne parle de « {command.Text} »." : found.Count == 1 ? "Ce souvenir correspond." : found.Count + " souvenirs correspondent.",
            found.Count == 0 ? new { action = "none", elsewhere } : new { action = "forget", items = found.Select(item => MemoryView(item, items)).ToList() });
    }

    /// <summary>What the conversation may show of the memory: one space, one installation, and no ticket that is not seen. A card asks GLPI
    /// for nothing: live, what is tied to a ticket is only counted.</summary>
    private async Task<(IReadOnlyList<RelaisMemoryItem> All, List<RelaisMemoryItem> Mine, int Tied)> RelaisMemoryHereAsync(JsonElement args, bool live, string owner, CancellationToken ct)
    {
        var installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false);
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        var mine = new List<RelaisMemoryItem>();
        var tied = 0;
        foreach (var item in items.Where(item => item.IsActive && item.Installation == installation && IsMine(item, owner)))
            if (item.Ticket.Length == 0 || !live && await KeepsTicketAsync(item, ct).ConfigureAwait(false)) mine.Add(item); else tied++;
        return (items, mine, tied);
    }

    /// <summary>Whether a message before an action on a ticket speaks to the memory: « note que … », and « oublie … » of something kept.</summary>
    private async Task<bool> SpeaksToMemoryAsync(JsonElement args, CancellationToken ct)
    {
        if (!Flag(args, "memory") || Flag(args, "plain") || RelaisMemoryCommand.Read(Text(args, "question", 2000)) is not { } command) return false;
        if (command.Certain) return true;
        if (!RelaisMemory.Available) return false;
        try { return Matching((await RelaisMemoryHereAsync(args, true, RelaisMemoryOwner(), ct).ConfigureAwait(false)).Mine, command.Text).Count > 0; }
        catch (Exception error) when (RelaisRecall.Unreadable(error)) { ct.ThrowIfCancellationRequested(); return false; }
    }

    // The memories that say at least half of the words given, the closest first.
    private static List<RelaisMemoryItem> Matching(IReadOnlyList<RelaisMemoryItem> items, string text)
    {
        var words = TicketLibraryResolutionService.RelaisContentWords(text);
        if (words.Length == 0) return [];
        return items.Select(item => (Item: item, Shared: words.Intersect(TicketLibraryResolutionService.RelaisContentWords(item.Text + " " + item.Term + " " + item.Meaning), StringComparer.Ordinal).Count()))
            .Where(x => x.Shared * 2 >= words.Length && x.Shared > 0).OrderByDescending(x => x.Shared).ThenByDescending(x => x.Item.CreatedAt).Take(5).Select(x => x.Item).ToList();
    }

    private RelaisProposal Propose(RelaisMemoryItem item, bool live)
    {
        Withdraw(other => RelaisMemoryRules.Identity(other) == RelaisMemoryRules.Identity(item));
        foreach (var old in Proposals().OrderByDescending(p => p.ExpiresAt).Skip(RelaisMemoryThresholds.Pending - 1)) _relaisProposals.TryRemove(old.Token, out RelaisProposal? _);
        var proposal = new RelaisProposal(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), RelaisMemory.Seal(item), live, item.Public, item.Owner, DateTimeOffset.UtcNow + RelaisProposalLife);
        return _relaisProposals[proposal.Token] = proposal;
    }
    private List<RelaisProposal> Proposals()
    {
        foreach (var old in _relaisProposals.Values.Where(p => p.ExpiresAt < DateTimeOffset.UtcNow)) _relaisProposals.TryRemove(old.Token, out RelaisProposal? _);
        return _relaisProposals.Values.OrderBy(p => p.ExpiresAt).ToList();
    }
    private List<RelaisProposal> MyProposals(string owner) => Proposals().Where(p => p.Public == RelaisPublic && p.Owner == owner).ToList();
    private RelaisMemoryItem ItemOf(RelaisProposal proposal) => RelaisMemory.Unseal(proposal.Closed);
    private int Withdraw(Func<RelaisMemoryItem, bool> which)
    {
        var withdrawn = Proposals().Where(p => which(ItemOf(p))).ToList();
        return withdrawn.Count(p => _relaisProposals.TryRemove(p.Token, out RelaisProposal? _));
    }
    private object ProposalView(RelaisProposal proposal)
    {
        var item = ItemOf(proposal);
        return new { action = "keep", token = proposal.Token, kind = item.Kind, text = item.Text, term = item.Term, meaning = item.Meaning, expiresAt = proposal.ExpiresAt };
    }

    // ----- Cards and settings -----
    private async Task<object?> RelaisMemoryListAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        if (!RelaisMemory.Available)
            return new { available = false, reason = "La mémoire est chiffrée par le compte Windows : elle n’existe pas sur ce système.", damaged = false, locked = "", items = Array.Empty<object>(), pending = Array.Empty<object>(), total = 0, unreadable = 0, limit = RelaisMemoryThresholds.Items };
        var owner = RelaisMemoryOwner();
        try
        {
            var (items, unreadable) = await RelaisMemory.ReadAsync(ct).ConfigureAwait(false);
            // Both profiles review only their own space. Historical technical
            // notes keep the empty owner of the current Windows account.
            var mine = items.Where(item => item.IsActive && IsMine(item, owner)).OrderByDescending(item => item.CreatedAt).ToList();
            return new
            {
                available = true, reason = "", damaged = false, locked = await RelaisMemory.WritableAsync(ct).ConfigureAwait(false) ? "" : RelaisMemoryRules.Sealed, items = mine.Select(item => MemoryView(item, items)).ToList(),
                pending = MyProposals(owner).Select(ProposalView).ToList(), total = mine.Count, unreadable = RelaisPublic ? 0 : unreadable, limit = RelaisMemoryThresholds.Items
            };
        }
        catch (Exception error) when (error is SqliteException or InvalidDataException)
        {
            ct.ThrowIfCancellationRequested();
            return new { available = false, reason = error is InvalidDataException ? error.Message : UnreadableMemory, damaged = error is not InvalidDataException, locked = "", items = Array.Empty<object>(), pending = Array.Empty<object>(), total = 0, unreadable = 0, limit = RelaisMemoryThresholds.Items };
        }
    }

    // What a memory shows of itself. An end user is shown no ticket number and no account.
    private object MemoryView(RelaisMemoryItem item, IReadOnlyList<RelaisMemoryItem> items) => new
    {
        id = item.Id, kind = item.Kind, label = RelaisMemoryRules.Label(item), text = item.Text, context = item.Context, term = item.Term, meaning = item.Meaning, works = item.Works, date = item.CreatedAt, uses = item.Uses, usedAt = item.UsedAt,
        source = MemorySource(item), author = RelaisPublic ? "" : item.Author, site = RelaisPublic ? "" : item.Installation, published = item.Public, ticket = RelaisPublic ? "" : item.TicketId,
        versions = RelaisMemoryStore.Versions(items, item).Select(version => new { id = version.Id, text = version.Text, date = version.CreatedAt }).ToList()
    };
    private string MemorySource(RelaisMemoryItem item)
    {
        if (item.Target.Length == 0) return item.Ticket.Length == 0 || RelaisPublic ? "" : "Retenu sous le ticket #" + item.TicketId;
        if (!RelaisAnswer.IsTicket(item.Target)) return RelaisSheets.All.FirstOrDefault(sheet => sheet.Key == item.Target) is { } sheet ? "Fiche intégrée « " + sheet.Title + " »" : "Fiche intégrée";
        if (item.Target.StartsWith("http", StringComparison.Ordinal)) return "Article de la FAQ";
        return RelaisPublic ? "Solution publiée" : "Ticket #" + item.Target[(item.Target.LastIndexOf(':') + 1)..];
    }

    private async Task<object?> RelaisMemorySaveAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var owner = RelaisMemoryOwner();
        var token = Text(args, "token", 64);
        var proposal = token.Length == 0 ? null : MyProposals(owner).FirstOrDefault(p => p.Token == token)
            ?? throw new InvalidOperationException("Cette proposition n’est plus valable. Écrivez-la de nouveau.");
        var proposed = proposal is null ? null : ItemOf(proposal);
        // What is kept is what the person read and may have changed in the card.
        var item = (proposed ?? new RelaisMemoryItem { Public = RelaisPublic, Owner = owner, Author = Environment.UserName, Conversation = Text(args, "conversationId", 64) }) with
        {
            Kind = Text(args, "kind", 20), Text = Text(args, "text", 2000), Context = proposed is null ? Text(args, "context", 2000) : "", Term = Text(args, "term", 400), Meaning = Text(args, "meaning", 400)
        };
        if (item.Kind == RelaisMemoryItem.Solution) throw new InvalidOperationException("Utilisez les boutons placés sous la réponse.");
        // A card carries where it was asked: it may be confirmed from Réglages, long after its conversation.
        var origin = proposed is null ? await RelaisMemoryOriginAsync(args, ct).ConfigureAwait(false)
            : await RelaisOriginAsync(args, proposal!.Live, proposed.Installation, proposed.Conversation, ct).ConfigureAwait(false);
        item = item with { Installation = origin.Installation };
        if (proposed is null)
        {
            // A source that was chosen and is not known any more is said, never dropped: the sentence would be shown for everything.
            if (Text(args, "key", 3000).Length > 0 && !origin.Found) throw new InvalidOperationException(GoneSource + " Sans lien choisi, la phrase peut être retenue seule.");
            item = item with { Ticket = origin.Ticket, Passage = origin.Passage };
        }
        // The message a card came from is not kept when the card was made to say something else.
        if (proposed is not null && RelaisMemoryRules.Identity(item) != RelaisMemoryRules.Identity(proposed)) item = item with { Message = "" };
        item = RelaisMemoryRules.Checked(item);
        await RefuseCopyAsync(item, origin.Shown, ct).ConfigureAwait(false);
        RelaisMemoryItem kept;
        bool known;
        try
        {
            var vector = await MemoryVectorAsync(item, ct).ConfigureAwait(false);
            var prior = item.Context.Length == 0 ? null : (await RelaisMemory.ServedAsync(item.Installation, item.Public, ct, item.Owner).ConfigureAwait(false))
                .FirstOrDefault(other => other.Kind == item.Kind && other.Ticket == item.Ticket && RelaisMemoryRules.Fold(other.Context) == RelaisMemoryRules.Fold(item.Context));
            if (prior is not null && RelaisMemoryRules.Identity(item) != RelaisMemoryRules.Identity(prior))
                (kept, known) = (await RelaisMemory.CorrectAsync(prior.Id, _ => item, vector, ct, Flag(args, "again")).ConfigureAwait(false), false);
            else
                (kept, known) = await RelaisMemory.AddAsync(item, vector, ct, Flag(args, "again")).ConfigureAwait(false);
        }
        catch (RelaisMemoryForgottenException forgotten) { return new { saved = false, forgotten = true, message = forgotten.Message }; }
        if (proposal is not null) _relaisProposals.TryRemove(token, out RelaisProposal? _);
        return new { saved = true, known, item = MemoryView(kept, [kept]) };
    }
    private const string GoneSource = "Cette source n’est plus dans la conversation. Posez de nouveau la question.";

    // A sentence is read against what was shown, sent with it or open now, and against every kept ticket of its installation.
    private async Task RefuseCopyAsync(RelaisMemoryItem item, IEnumerable<string> shown, CancellationToken ct)
    {
        var sentences = RelaisMemoryRules.Sentences(item).ToList();
        if (sentences.Count == 0) return;
        var texts = shown.Concat(_relaisShown.Where(text => text.Public == item.Public).Select(text => text.Text))
            .Concat(_relaisChats.Values.Where(chat => chat.Audience == "user" == item.Public).SelectMany(chat => chat.Citations.Select(citation => citation.Text).Append(chat.PreviousAnswer)))
            .Where(text => text.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (RelaisMemoryRules.Copies(item, texts) || await TicketLibrary.RelaisSaysAsync(item.Installation, sentences, item.Public, ct).ConfigureAwait(false))
            throw new RelaisMemoryRefusedException(RelaisMemoryRules.CopiedText);
    }

    // « Ça a marché » and « Ça n’a pas marché »: the question typed and the source it was answered from.
    private async Task<object?> RelaisMemoryFeedbackAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var owner = RelaisMemoryOwner();
        var origin = await RelaisMemoryOriginAsync(args, ct).ConfigureAwait(false);
        if (origin.Target.Length == 0) throw new InvalidOperationException(origin.Found ? "Cette source n’est pas une solution : ce retour ne la concerne pas." : GoneSource);
        var asked = Text(args, "question", 2000);
        var conversation = Text(args, "conversationId", 64);
        // The live exchange is the host's: the page sends the question its kept tickets were asked with.
        if (FindRelaisConversation(conversation)?.Thread is { Root.Length: > 0 } thread && thread.Question == RelaisVectors.Cut(asked.Trim(), RelaisThread.QuestionCharacters)) asked = thread.Root;
        var item = RelaisMemoryRules.Checked(new()
        {
            Kind = RelaisMemoryItem.Solution, Text = RelaisVectors.Cut(RelaisVectors.Flat(asked), RelaisMemoryThresholds.Text), Target = origin.Target, Works = Flag(args, "works"), Ticket = origin.Ticket, Passage = origin.Passage,
            Conversation = conversation, Installation = origin.Installation, Public = RelaisPublic, Owner = owner, Author = Environment.UserName
        });
        var vector = await MemoryVectorAsync(item, ct).ConfigureAwait(false);
        // Who changes their mind about the same source and the same question corrects what they said.
        var before = (await RelaisMemory.ServedAsync(item.Installation, item.Public, ct, owner).ConfigureAwait(false))
            .FirstOrDefault(other => other.Kind == item.Kind && other.Target == item.Target && other.Works != item.Works && RelaisMemoryRules.Fold(other.Text) == RelaisMemoryRules.Fold(item.Text));
        if (before is not null)
        {
            var corrected = await RelaisMemory.CorrectAsync(before.Id, _ => item, vector, ct, again: true).ConfigureAwait(false);
            return new { saved = true, known = false, item = MemoryView(corrected, [corrected]) };
        }
        // A click on the button is asked for again: a return that was taken back may be given anew.
        var (kept, known) = await RelaisMemory.AddAsync(item, vector, ct, again: true).ConfigureAwait(false);
        return new { saved = true, known, item = MemoryView(kept, [kept]) };
    }

    private async Task<object?> RelaisMemoryCorrectAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var id = Text(args, "id", 64);
        var owner = RelaisMemoryOwner();
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        var current = items.FirstOrDefault(item => item.Id == id && IsMine(item, owner)) ?? throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
        RelaisMemoryItem Corrected(RelaisMemoryItem item) => item with
        {
            Text = Text(args, "text", 2000, item.Text),
            Context = item.Kind == RelaisMemoryItem.Correction ? Text(args, "context", 2000, item.Context) : item.Context,
            Term = Text(args, "term", 400, item.Term), Meaning = Text(args, "meaning", 400, item.Meaning), Works = Flag(args, "works", item.Works),
            Message = "", Author = Environment.UserName
        };
        var corrected = RelaisMemoryRules.Checked(Corrected(current));
        await RefuseCopyAsync(corrected, [Text(args, "answer", 8000)], ct).ConfigureAwait(false);
        var vector = await MemoryVectorAsync(corrected, ct).ConfigureAwait(false);
        try
        {
            var kept = await RelaisMemory.CorrectAsync(id, Corrected, vector, ct, Flag(args, "again")).ConfigureAwait(false);
            return new { saved = true, item = MemoryView(kept, [.. items, kept]) };
        }
        catch (RelaisMemoryForgottenException forgotten) { return new { saved = false, forgotten = true, message = forgotten.Message }; }
    }

    private async Task<object?> RelaisMemoryForgetPreviewAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        var ids = args.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(RelaisMemoryThresholds.Items).Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!).ToList() : [];
        var owner = RelaisMemoryOwner();
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        if (ids.Any(id => !items.Any(item => item.Id == id && IsMine(item, owner)))) throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
        var preview = await RelaisMemory.ForgetPreviewAsync(ids, ct).ConfigureAwait(false);
        var identities = preview.Items.Select(RelaisMemoryRules.Identity).ToHashSet(StringComparer.Ordinal);
        return PreviewView(preview, all: false, identities, Proposals().Where(p => identities.Contains(RelaisMemoryRules.Identity(ItemOf(p)))).ToList());
    }

    // Every profile empties its own known space. A damaged technical-only file
    // retains the existing explicit repair flow; another known user's notes
    // must never be included in the technical preview.
    private async Task<object?> RelaisMemoryClearPreviewAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        var owner = RelaisMemoryOwner();
        IReadOnlyList<RelaisMemoryItem> items;
        try { items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items; }
        catch (Exception error) when (!RelaisPublic && error is SqliteException or InvalidDataException)
        { return PreviewView(await RelaisMemory.ClearPreviewAsync(ct).ConfigureAwait(false), all: true, [], MyProposals(owner)); }
        if (!RelaisPublic && items.All(item => IsMine(item, owner)))
            return PreviewView(await RelaisMemory.ClearPreviewAsync(ct).ConfigureAwait(false), all: true, [], MyProposals(owner));
        var mine = items.Where(item => IsMine(item, owner)).Select(item => item.Id).ToList();
        return PreviewView(mine.Count == 0 ? new("", [], DateTimeOffset.UtcNow) : await RelaisMemory.ForgetPreviewAsync(mine, ct).ConfigureAwait(false), all: true, [], MyProposals(owner));
    }
    private object PreviewView(RelaisMemoryPreview preview, bool all, HashSet<string> identities, List<RelaisProposal> waiting)
    {
        var token = preview.Token.Length > 0 ? preview.Token : waiting.Count > 0 ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() : "";
        var expires = preview.Token.Length > 0 ? preview.ExpiresAt : DateTimeOffset.UtcNow + RelaisMemoryThresholds.PreviewLife;
        foreach (var old in _relaisErasures.Where(erasure => erasure.Value.ExpiresAt < DateTimeOffset.UtcNow)) _relaisErasures.TryRemove(old.Key, out RelaisErasure? _);
        if (token.Length > 0) _relaisErasures[token] = new(preview.Token, all, identities, RelaisMemorySpace(), expires);
        var items = preview.Items.Select(item => new { id = item.Id, label = RelaisMemoryRules.Label(item), text = item.Text, date = item.CreatedAt, current = item.IsActive, pending = false })
            .Concat(waiting.Select(ItemOf).Select(item => new { id = "", label = RelaisMemoryRules.Label(item), text = item.Text, date = DateTimeOffset.UtcNow, current = true, pending = true }));
        return new { token, total = preview.Total + waiting.Count, unreadable = preview.Unreadable, all, expiresAt = expires, items = items.Take(30).ToList() };
    }
    private async Task<object?> RelaisMemoryForgetAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var owner = RelaisMemoryOwner();
        // A preview is used once, by who was shown it.
        if (!_relaisErasures.TryRemove(Text(args, "token", 64), out var erasure) || erasure.ExpiresAt < DateTimeOffset.UtcNow || erasure.Space != RelaisMemorySpace())
            throw new RelaisMemoryRefusedException("L’aperçu n’est plus valable. Relancez la demande.");
        var forgotten = erasure.StoreToken.Length == 0 ? 0 : await RelaisMemory.ForgetAsync(erasure.StoreToken, ct).ConfigureAwait(false);
        forgotten += erasure.All ? Withdraw(item => IsMine(item, owner)) : Withdraw(item => erasure.Identities.Contains(RelaisMemoryRules.Identity(item)));
        return new { forgotten };
    }

    private async Task<object?> RelaisMemoryExportAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        var owner = RelaisMemoryOwner();
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items.Where(item => IsMine(item, owner)).ToList();
        if (items.Count == 0) throw new InvalidOperationException("Aucun souvenir à exporter.");
        var path = await Host.SaveFileAsync("Exporter la mémoire de l’assistant", "Texte (*.txt)|*.txt", "GLPI-AIPilot-memoire-" + DateTime.Now.ToString("yyyyMMdd") + ".txt");
        if (path is null) return new { saved = false, name = "" };
        var text = new StringBuilder("Mémoire de l’assistant GLPI-AIPilot, exportée le " + RelaisMemoryRules.Day(DateTimeOffset.Now) + ".\r\nCe fichier n’est pas chiffré.\r\n");
        foreach (var item in items.Where(item => item.IsActive).OrderBy(item => RelaisMemoryRules.Label(item), StringComparer.CurrentCulture).ThenBy(item => item.CreatedAt))
        {
            text.Append("\r\n[" + RelaisMemoryRules.Label(item) + (item.Public ? " · profil Utilisateur" : "") + "] " + item.Text + "\r\n");
            text.Append("  Retenu le " + RelaisMemoryRules.Day(item.CreatedAt) + (item.Author.Length > 0 ? " par " + item.Author : "") + " · " + item.Installation + (MemorySource(item) is { Length: > 0 } source ? " · " + source : "") + " · servi " + item.Uses + " fois\r\n");
            foreach (var version in RelaisMemoryStore.Versions(items, item)) text.Append("  Remplace, le " + RelaisMemoryRules.Day(version.CreatedAt) + " : " + version.Text + "\r\n");
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllTextAsync(temporary, text.ToString(), new UTF8Encoding(true), ct).ConfigureAwait(false); File.Move(temporary, path, true); }
        finally { File.Delete(temporary); }
        return new { saved = true, name = Path.GetFileName(path) };
    }

    // ----- Where a memory comes from -----
    /// <summary>The installation, the source shown and the texts shown with it, as the host knows them: the page only names a key.</summary>
    private sealed record RelaisOrigin(string Installation, string Target = "", string Ticket = "", string Passage = "", bool Found = false)
    {
        public List<string> Shown { get; } = [];
    }
    private async Task<RelaisOrigin> RelaisMemoryOriginAsync(JsonElement args, CancellationToken ct)
    {
        var live = RelaisPublic || Text(args, "source", 10) == "live";
        var installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false);
        // Another portal may be open by now: what was said of one is not kept for the other.
        if (live && Text(args, "installation", 3000) is { Length: > 0 } told && told != installation && told != ObjectIdentity.InstallationKey(Settings.PortalUrl))
            throw new InvalidOperationException("Cette réponse vient d’une autre installation GLPI que celle qui est ouverte. Posez de nouveau la question.");
        return await RelaisOriginAsync(args, live, installation, Text(args, "conversationId", 64), ct).ConfigureAwait(false);
    }
    private async Task<RelaisOrigin> RelaisOriginAsync(JsonElement args, bool live, string installation, string conversation, CancellationToken ct)
    {
        var key = Text(args, "key", 3000);
        var sheet = key.StartsWith(RelaisSheet.Prefix, StringComparison.Ordinal) ? RelaisSheets.All.FirstOrDefault(s => s.Key == key) : null;
        var origin = new RelaisOrigin(installation);
        if (Text(args, "answer", 8000) is { Length: > 0 } answer) origin.Shown.Add(answer);
        if (sheet is not null) { origin = origin with { Target = sheet.Key, Passage = RelaisMemoryRules.Fingerprint(sheet.Answer), Found = true }; origin.Shown.Add(sheet.Answer); }
        if (live)
        {
            if (FindRelaisConversation(conversation) is not { } chat) return origin;
            origin.Shown.AddRange(chat.Citations.Select(citation => citation.Text).Append(chat.PreviousAnswer));
            if (sheet is not null || chat.Citations.FirstOrDefault(citation => citation.Key == key) is not { } cited) return origin;
            // A list, a page or a ticket read for something else is a source, and no solution.
            var ticket = cited.TicketId.Length > 0 ? RelaisTicketKey(cited.TicketId, cited.Url) : "";
            return Kept(origin, !cited.VerifiedSolution ? "" : ticket.Length > 0 ? ticket : cited.Url, RelaisPublic ? "" : ticket, cited.Text);
        }
        var keys = new[] { key }.Concat(args.TryGetProperty("cited", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(RelaisThread.Keys).Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!) : []).Where(k => k.Length is > 0 and <= 200 && RelaisAnswer.IsTicket(k)).Distinct().Take(8).ToList();
        foreach (var (document, solutions) in await TicketLibrary.RelaisTicketsAsync(origin.Installation, keys, ct).ConfigureAwait(false))
        {
            origin.Shown.AddRange(solutions.Select(s => s.Excerpt));
            if (document.Key != key) continue;
            var chunk = Text(args, "chunkKey", 200);
            origin = Kept(origin, key, key, (solutions.FirstOrDefault(s => s.ChunkKey == chunk) ?? solutions.FirstOrDefault())?.Excerpt ?? document.ContentHash);
        }
        if (origin.Found || !RelaisAnswer.IsTicket(key)) return origin;
        // The assistant also answers from the tickets that it reads in GLPI. After a restart, GLPI says again that this account sees this one.
        if (_relaisRead.TryGetValue(key, out var read) && read.Installation == installation) return Kept(origin, key, key, read.Passage);
        return await SeesKeptTicketAsync(new() { Installation = installation, Ticket = key }, new(conversation, ""), ct).ConfigureAwait(false) ? Kept(origin, key, key, key) : origin;

        static RelaisOrigin Kept(RelaisOrigin origin, string target, string ticket, string passage)
        {
            var kept = new RelaisOrigin(origin.Installation, target, ticket, RelaisMemoryRules.Fingerprint(passage), true);
            kept.Shown.AddRange(origin.Shown);
            return kept;
        }
    }

    private async Task<string> RelaisMemoryInstallationAsync(JsonElement args, bool live, CancellationToken ct)
    {
        if (live)
        {
            if (string.IsNullOrWhiteSpace(Settings.PortalUrl) || IsFileSource) throw new InvalidOperationException("Choisissez une source GLPI en ligne pour retenir quelque chose.");
            return ObjectIdentity.Installation(Settings.PortalUrl);
        }
        var installation = Text(args, "installation", 3000);
        if (installation.Length == 0 && !RelaisPublic) return RelaisKbzaScope.LocalInstallation;
        if (installation == RelaisKbzaScope.LocalInstallation && !RelaisPublic) return installation;
        if (!(await RelaisMemoryInstallationsAsync(ct).ConfigureAwait(false)).Contains(installation, StringComparer.Ordinal))
            throw new InvalidOperationException("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.");
        return installation;
    }

    // The vector of a sentence, where the search by meaning is installed. Without it, the sentence is found by its words.
    private async Task<byte[]?> MemoryVectorAsync(RelaisMemoryItem item, CancellationToken ct)
    {
        if (item.Kind == RelaisMemoryItem.Vocabulary || RelaisMeaningVectors is not { } vectors) return null;
        using var quiet = QuietRelais();
        try { return (await vectors([RelaisVectors.Cut(item.RecallText)], ct).ConfigureAwait(false))?[0]; }
        catch (Exception error) when (RelaisAnswer.Failed(error)) { ct.ThrowIfCancellationRequested(); return null; }
    }
}
