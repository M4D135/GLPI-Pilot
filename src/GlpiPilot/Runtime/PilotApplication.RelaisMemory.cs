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
// page. The test bench asks its questions without it. Nothing is kept without a click.
public sealed partial class PilotApplication
{
    private static readonly TimeSpan RelaisSeenLife = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RelaisProposalLife = TimeSpan.FromHours(12);
    private readonly AsyncLocal<RelaisRecall?> _relaisRecall = new();
    private RelaisMemoryStore? _relaisMemory;
    private RelaisMemoryStore RelaisMemory => _relaisMemory ??= new(DataPath(RelaisMemoryStore.FileName), RelaisTestCipher);
    // The runtime checks seal the memory where the account of Windows cannot.
    private RelaisMemoryCipher? RelaisTestCipher { get; set; }

    /// <summary>What waits for a confirmation. It is never written anywhere.</summary>
    private sealed record RelaisProposal(string Token, RelaisMemoryItem Item, bool Live, DateTimeOffset ExpiresAt);
    // Windows locks the session on its own thread.
    private readonly ConcurrentDictionary<string, RelaisProposal> _relaisProposals = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (bool Seen, DateTimeOffset At, string Session)> _relaisSeen = new(StringComparer.Ordinal);
    // The question each live conversation started its subject with: « toujours pareil » is worth that one.
    private readonly ConcurrentDictionary<string, (string Root, string Last)> _relaisRoots = new(StringComparer.Ordinal);

    private void RegisterRelaisMemoryOperations()
    {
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
        Memory("relais.memory.forget", async (args, ct) =>
        {
            RequireRelaisMemory(args, confirmed: true);
            return new { forgotten = await RelaisMemory.ForgetAsync(Text(args, "token", 64), ct) };
        });
        Memory("relais.memory.export", RelaisMemoryExportAsync);
    }

    /// <summary>Nothing of the memory stays open while the session is locked.</summary>
    private void CloseRelaisMemory()
    {
        _relaisMemory?.Close();
        _relaisProposals.Clear(); _relaisSeen.Clear(); _relaisRoots.Clear();
    }

    private void RequireRelaisMemory(JsonElement args, bool confirmed = false)
    {
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        if (confirmed && !Flag(args, "confirmed")) throw new InvalidOperationException("Confirmez d’abord : la mémoire n’enregistre et n’oublie rien sans votre clic.");
    }
    private bool RelaisPublic => ConversationOnly;
    private static async Task<object?> ReadableAsync(Func<Task<object?>> run)
    {
        try { return await run().ConfigureAwait(false); }
        catch (SqliteException) { throw new InvalidDataException(UnreadableMemory); }
    }
    private const string UnreadableMemory = "Le fichier de la mémoire ne peut pas être lu.";

    // ----- A question of the page -----
    /// <summary>Answers a question with the memory: what speaks to it makes a card, anything else is asked with what is kept.</summary>
    private async Task<object?> AskWithMemoryAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct)
    {
        if (SessionLocked || !Flag(args, "memory", true) || !RelaisMemory.Available) return await ask(args, ct).ConfigureAwait(false);
        if (await ReadableAsync(() => RelaisMemoryReplyAsync(args, live, ct)).ConfigureAwait(false) is { } card) return card;
        var recall = RelaisRecallOf(live);
        object? result;
        _relaisRecall.Value = recall;
        try { result = await ask(args, ct).ConfigureAwait(false); }
        finally { _relaisRecall.Value = null; }
        if (live) KeepRelaisRoot(Text(args, "question", 2000).Trim());
        if (recall.Notes.Count == 0 && recall.Steps.Count == 0) return result;
        await recall.CountAsync(ct).ConfigureAwait(false);
        if (result is RelaisLocalAnswer local)
            return local with { Memory = recall.Notes, Steps = [.. local.Steps, .. recall.Steps.Select(step => new RelaisLocalStep(step))] };
        var answer = JsonSerializer.SerializeToNode(result, RelaisJson) as JsonObject;
        if (answer is null) return result;
        answer["memory"] = JsonSerializer.SerializeToNode(recall.Notes, RelaisJson);
        if (answer["steps"] is JsonArray steps)
            foreach (var step in recall.Steps) steps.Add(JsonSerializer.SerializeToNode(new RelaisAgentStep("memory", step), RelaisJson));
        return answer;
    }

    /// <summary>The memory around one question. What is tied to a ticket is served only while it is seen: in the kept tickets, or in GLPI by
    /// this session. An end user sees no ticket of anyone, and nothing kept in that space names one.</summary>
    private RelaisRecall RelaisRecallOf(bool live) => new(RelaisMemory)
    {
        Vectors = RelaisMeaningVectors,
        Sees = live ? SeesRelaisTicketAsync : async (item, ct) => await TicketLibrary.GetAsync(item.Ticket, ct).ConfigureAwait(false) is { } kept && kept.Installation == item.Installation
    };

    private async Task<bool> SeesRelaisTicketAsync(RelaisMemoryItem item, CancellationToken ct)
    {
        var session = Settings.ActiveSourceId + "|" + Revision;
        if (_relaisSeen.TryGetValue(item.Ticket, out var known) && known.Session == session && known.At > DateTimeOffset.UtcNow - RelaisSeenLife) return known.Seen;
        bool seen;
        try
        {
            var page = await Browser.SearchRelaisLiveAsync(Settings.Copy(), new(TicketId: item.TicketId), null, ct);
            seen = page.Rows.Count == 1 && RelaisTicketKey(page.Rows[0].Id, page.Rows[0].Url) == item.Ticket;
        }
        // Not proven is not seen.
        catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException) { ct.ThrowIfCancellationRequested(); seen = false; }
        if (_relaisSeen.Count >= 64) _relaisSeen.Clear();
        _relaisSeen[item.Ticket] = (seen, DateTimeOffset.UtcNow, session);
        return seen;
    }

    private void KeepRelaisRoot(string question)
    {
        if (_relaisChats.Values.MaxBy(chat => chat.LastUse) is not { Thread: { } thread } chat) return;
        if (_relaisRoots.Count >= 24) _relaisRoots.Clear();
        var root = thread.Said.Count > thread.Cited.Count && _relaisRoots.TryGetValue(chat.Id, out var known) ? known.Root : question;
        _relaisRoots[chat.Id] = (root, question);
    }

    private async Task<object?> RelaisMemoryReplyAsync(JsonElement args, bool live, CancellationToken ct)
    {
        var question = Text(args, "question", 2000).Trim();
        if (RelaisMemoryCommand.Read(question) is not { } command) return null;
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
                    Installation = await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), Public = RelaisPublic, Author = Environment.UserName
                });
            }
            catch (RelaisMemoryRefusedException refused) { return Reply(refused.Message, new { action = "refused" }); }
            var proposal = Propose(item, live);
            return Reply("À confirmer avant d’être retenu.", ProposalView(proposal));
        }
        if (command.Verb == RelaisMemoryCommand.ForgetAll) return Reply("Tout effacer retire tous les souvenirs, définitivement.", new { action = "clear" });
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        var mine = items.Where(item => item.IsActive && item.Public == RelaisPublic).ToList();
        if (command.Verb == RelaisMemoryCommand.List)
            return Reply(mine.Count == 0 ? "Aucun souvenir pour le moment. Écrivez par exemple « retiens que … » ou « chez nous, X veut dire Y »."
                : mine.Count == 1 ? "Un souvenir est retenu." : mine.Count + " souvenirs sont retenus.", new { action = "list", items = mine.OrderByDescending(i => i.CreatedAt).Take(RelaisMemoryThresholds.Pending).Select(item => MemoryView(item, items)).ToList(), total = mine.Count });
        var found = Matching(mine, command.Text);
        if (found.Count == 0 && !command.Certain) return null;
        return Reply(found.Count == 0 ? $"Aucun souvenir ne parle de « {command.Text} »." : found.Count == 1 ? "Ce souvenir correspond." : found.Count + " souvenirs correspondent.",
            found.Count == 0 ? new { action = "none" } : new { action = "forget", items = found.Select(item => MemoryView(item, items)).ToList() });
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
        foreach (var same in Proposals().Where(p => RelaisMemoryRules.Identity(p.Item) == RelaisMemoryRules.Identity(item))) _relaisProposals.TryRemove(same.Token, out RelaisProposal? _);
        foreach (var old in Proposals().OrderByDescending(p => p.ExpiresAt).Skip(RelaisMemoryThresholds.Pending - 1)) _relaisProposals.TryRemove(old.Token, out RelaisProposal? _);
        var proposal = new RelaisProposal(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), item, live, DateTimeOffset.UtcNow + RelaisProposalLife);
        return _relaisProposals[proposal.Token] = proposal;
    }
    private List<RelaisProposal> Proposals()
    {
        foreach (var old in _relaisProposals.Values.Where(p => p.ExpiresAt < DateTimeOffset.UtcNow)) _relaisProposals.TryRemove(old.Token, out RelaisProposal? _);
        return _relaisProposals.Values.OrderBy(p => p.ExpiresAt).ToList();
    }
    private static object ProposalView(RelaisProposal proposal) => new
    {
        action = "keep", token = proposal.Token, kind = proposal.Item.Kind, text = proposal.Item.Text, term = proposal.Item.Term, meaning = proposal.Item.Meaning, expiresAt = proposal.ExpiresAt
    };

    // ----- Cards and settings -----
    private async Task<object?> RelaisMemoryListAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        if (!RelaisMemory.Available)
            return new { available = false, reason = "La mémoire est chiffrée par le compte Windows : elle n’existe pas sur ce système.", damaged = false, items = Array.Empty<object>(), pending = Array.Empty<object>(), total = 0, unreadable = 0, limit = RelaisMemoryThresholds.Items };
        try
        {
            var (items, unreadable) = await RelaisMemory.ReadAsync(ct).ConfigureAwait(false);
            // A technician reviews both spaces, an end user their own.
            var mine = items.Where(item => item.IsActive && (!RelaisPublic || item.Public)).OrderByDescending(item => item.CreatedAt).ToList();
            return new
            {
                available = true, reason = "", damaged = false, items = mine.Select(item => MemoryView(item, items)).ToList(),
                pending = Proposals().Where(p => p.Item.Public == RelaisPublic).Select(ProposalView).ToList(), total = mine.Count, unreadable = RelaisPublic ? 0 : unreadable, limit = RelaisMemoryThresholds.Items
            };
        }
        catch (Exception error) when (error is SqliteException or InvalidDataException)
        {
            ct.ThrowIfCancellationRequested();
            return new { available = false, reason = error is InvalidDataException ? error.Message : UnreadableMemory, damaged = error is not InvalidDataException, items = Array.Empty<object>(), pending = Array.Empty<object>(), total = 0, unreadable = 0, limit = RelaisMemoryThresholds.Items };
        }
    }

    // What a memory shows of itself. An end user is shown no ticket number and no account.
    private object MemoryView(RelaisMemoryItem item, IReadOnlyList<RelaisMemoryItem> items) => new
    {
        id = item.Id, kind = item.Kind, label = RelaisMemoryRules.Label(item), text = item.Text, term = item.Term, meaning = item.Meaning, works = item.Works, date = item.CreatedAt, uses = item.Uses, usedAt = item.UsedAt,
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
        var token = Text(args, "token", 64);
        var proposal = token.Length == 0 ? null : Proposals().FirstOrDefault(p => p.Token == token && p.Item.Public == RelaisPublic)
            ?? throw new InvalidOperationException("Cette proposition n’est plus valable. Écrivez-la de nouveau.");
        // What is kept is what the person read and may have changed in the card.
        var item = (proposal?.Item ?? new RelaisMemoryItem { Public = RelaisPublic, Author = Environment.UserName, Conversation = Text(args, "conversationId", 64) }) with
        {
            Kind = Text(args, "kind", 20), Text = Text(args, "text", 2000), Term = Text(args, "term", 400), Meaning = Text(args, "meaning", 400)
        };
        if (item.Kind == RelaisMemoryItem.Solution) throw new InvalidOperationException("Utilisez les boutons placés sous la réponse.");
        // A card carries where it was asked: it may be confirmed from Réglages, long after its conversation.
        var origin = proposal is null ? await RelaisMemoryOriginAsync(args, ct).ConfigureAwait(false)
            : await RelaisOriginAsync(args, proposal.Live, proposal.Item.Installation, proposal.Item.Conversation, ct).ConfigureAwait(false);
        item = item with { Installation = origin.Installation };
        if (proposal is null) item = item with { Ticket = origin.Ticket, Passage = origin.Passage };
        if (item.Kind != RelaisMemoryItem.Vocabulary && RelaisMemoryRules.Copies(item.Text, origin.Shown)) throw new RelaisMemoryRefusedException(RelaisMemoryRules.CopiedText);
        // The message a card came from is not kept when the card was made to say something else.
        if (proposal is not null && RelaisMemoryRules.Identity(item) != RelaisMemoryRules.Identity(proposal.Item)) item = item with { Message = "" };
        item = RelaisMemoryRules.Checked(item);
        var (kept, known) = await RelaisMemory.AddAsync(item, await MemoryVectorAsync(item, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        if (proposal is not null) _relaisProposals.TryRemove(token, out RelaisProposal? _);
        return new { saved = true, known, item = MemoryView(kept, [kept]) };
    }

    // « Ça a marché » and « Ça n’a pas marché »: the question typed and the source it was answered from.
    private async Task<object?> RelaisMemoryFeedbackAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var origin = await RelaisMemoryOriginAsync(args, ct).ConfigureAwait(false);
        if (origin.Target.Length == 0) throw new InvalidOperationException("Cette source n’est plus dans la conversation. Posez de nouveau la question.");
        var asked = Text(args, "question", 2000);
        var conversation = Text(args, "conversationId", 64);
        if (_relaisRoots.TryGetValue(conversation, out var root) && root.Last == asked.Trim()) asked = root.Root;
        var item = RelaisMemoryRules.Checked(new()
        {
            Kind = RelaisMemoryItem.Solution, Text = RelaisVectors.Cut(RelaisVectors.Flat(asked), RelaisMemoryThresholds.Text), Target = origin.Target, Works = Flag(args, "works"), Ticket = origin.Ticket, Passage = origin.Passage,
            Conversation = conversation, Installation = origin.Installation, Public = RelaisPublic, Author = Environment.UserName
        });
        var vector = await MemoryVectorAsync(item, ct).ConfigureAwait(false);
        // Who changes their mind about the same source and the same question corrects what they said.
        var before = (await RelaisMemory.ServedAsync(item.Installation, item.Public, ct).ConfigureAwait(false))
            .FirstOrDefault(other => other.Kind == item.Kind && other.Target == item.Target && other.Works != item.Works && RelaisMemoryRules.Fold(other.Text) == RelaisMemoryRules.Fold(item.Text));
        if (before is not null)
        {
            var corrected = await RelaisMemory.CorrectAsync(before.Id, _ => item, vector, ct).ConfigureAwait(false);
            return new { saved = true, known = false, item = MemoryView(corrected, [corrected]) };
        }
        var (kept, known) = await RelaisMemory.AddAsync(item, vector, ct).ConfigureAwait(false);
        return new { saved = true, known, item = MemoryView(kept, [kept]) };
    }

    private async Task<object?> RelaisMemoryCorrectAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args, confirmed: true);
        var id = Text(args, "id", 64);
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        var current = items.FirstOrDefault(item => item.Id == id && (!RelaisPublic || item.Public)) ?? throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
        RelaisMemoryItem Corrected(RelaisMemoryItem item) => item with
        {
            Text = Text(args, "text", 2000, item.Text), Term = Text(args, "term", 400, item.Term), Meaning = Text(args, "meaning", 400, item.Meaning), Works = Flag(args, "works", item.Works),
            Message = "", Author = Environment.UserName
        };
        var vector = await MemoryVectorAsync(RelaisMemoryRules.Checked(Corrected(current)), ct).ConfigureAwait(false);
        var kept = await RelaisMemory.CorrectAsync(id, Corrected, vector, ct).ConfigureAwait(false);
        return new { saved = true, item = MemoryView(kept, [.. items, kept]) };
    }

    private async Task<object?> RelaisMemoryForgetPreviewAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        var ids = args.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(RelaisMemoryThresholds.Items).Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!).ToList() : [];
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
        if (ids.Any(id => !items.Any(item => item.Id == id && (!RelaisPublic || item.Public)))) throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
        return PreviewView(await RelaisMemory.ForgetPreviewAsync(ids, ct).ConfigureAwait(false), all: false);
    }

    // An end user empties their own space; a technician empties the file.
    private async Task<object?> RelaisMemoryClearPreviewAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        if (!RelaisPublic) return PreviewView(await RelaisMemory.ClearPreviewAsync(ct).ConfigureAwait(false), all: true);
        var mine = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items.Where(item => item.Public).Select(item => item.Id).ToList();
        return mine.Count == 0 ? new { token = "", total = 0, items = Array.Empty<object>(), all = true, expiresAt = DateTimeOffset.UtcNow }
            : PreviewView(await RelaisMemory.ForgetPreviewAsync(mine, ct).ConfigureAwait(false), all: true);
    }
    private static object PreviewView(RelaisMemoryPreview preview, bool all) => new
    {
        token = preview.Token, total = preview.Items.Count, all, expiresAt = preview.ExpiresAt,
        items = preview.Items.Take(30).Select(item => new { id = item.Id, label = RelaisMemoryRules.Label(item), text = item.Text, date = item.CreatedAt, current = item.IsActive }).ToList()
    };

    private async Task<object?> RelaisMemoryExportAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisMemory(args);
        var items = (await RelaisMemory.ReadAsync(ct).ConfigureAwait(false)).Items;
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
    private sealed record RelaisOrigin(string Installation, string Target = "", string Ticket = "", string Passage = "")
    {
        public List<string> Shown { get; } = [];
    }
    private async Task<RelaisOrigin> RelaisMemoryOriginAsync(JsonElement args, CancellationToken ct)
    {
        var live = RelaisPublic || Text(args, "source", 10) == "live";
        return await RelaisOriginAsync(args, live, await RelaisMemoryInstallationAsync(args, live, ct).ConfigureAwait(false), Text(args, "conversationId", 64), ct).ConfigureAwait(false);
    }
    private async Task<RelaisOrigin> RelaisOriginAsync(JsonElement args, bool live, string installation, string conversation, CancellationToken ct)
    {
        var key = Text(args, "key", 3000);
        var sheet = key.StartsWith(RelaisSheet.Prefix, StringComparison.Ordinal) ? RelaisSheets.All.FirstOrDefault(s => s.Key == key) : null;
        var origin = new RelaisOrigin(installation);
        if (Text(args, "answer", 8000) is { Length: > 0 } answer) origin.Shown.Add(answer);
        if (sheet is not null) { origin = origin with { Target = sheet.Key, Passage = RelaisMemoryRules.Fingerprint(sheet.Answer) }; origin.Shown.Add(sheet.Answer); }
        if (live)
        {
            if (FindRelaisConversation(conversation) is not { } chat) return origin;
            origin.Shown.AddRange(chat.Citations.Select(citation => citation.Text).Append(chat.PreviousAnswer));
            if (sheet is not null || chat.Citations.FirstOrDefault(citation => citation.Key == key) is not { } cited) return origin;
            var target = cited.TicketId.Length > 0 ? RelaisTicketKey(cited.TicketId, cited.Url) : cited.Url;
            return Kept(origin, target, cited.TicketId.Length > 0 && !RelaisPublic ? target : "", cited.Text);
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
        return origin;

        static RelaisOrigin Kept(RelaisOrigin origin, string target, string ticket, string passage)
        {
            var kept = new RelaisOrigin(origin.Installation, target, ticket, RelaisMemoryRules.Fingerprint(passage));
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
        if (!(await RelaisInstallationsAsync(ct).ConfigureAwait(false)).Contains(installation, StringComparer.Ordinal))
            throw new InvalidOperationException("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.");
        return installation;
    }

    // The vector of a sentence, where the search by meaning is installed. Without it, the sentence is found by its words.
    private async Task<byte[]?> MemoryVectorAsync(RelaisMemoryItem item, CancellationToken ct)
    {
        if (item.Kind == RelaisMemoryItem.Vocabulary || RelaisMeaningVectors is not { } vectors) return null;
        using var quiet = QuietRelais();
        try { return (await vectors([RelaisVectors.Cut(item.Text)], ct).ConfigureAwait(false))?[0]; }
        catch (Exception error) when (RelaisAnswer.Failed(error)) { ct.ThrowIfCancellationRequested(); return null; }
    }
}
