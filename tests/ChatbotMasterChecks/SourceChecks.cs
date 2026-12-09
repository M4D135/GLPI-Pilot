using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Core;

internal static class SourceChecks
{
    internal static async Task RunAsync(string root)
    {
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(PolicyChecks.Configuration, "technical"));
        await DocumentsAsync(root);
        await MemoryAsync(root);
        await ConversationsAsync();
        await ConversationEvidenceChecks.RunAsync(root);
    }

    private static async Task DocumentsAsync(string root)
    {
        var documents = new RelaisDocumentStore(Path.Combine(root, "master-documents.sqlite"));
        var tickets = new TicketLibraryStore(Path.Combine(root, "master-source-tickets.sqlite"));
        const string original = "Le serveur Boréal utilise le port 443. La validation du certificat reste inconnue.";
        const string newer = "Le serveur Boréal utilise le port 8443. La validation du certificat a échoué.";
        var file = Path.Combine(root, "procedure-boreal.txt");
        await File.WriteAllTextAsync(file, original);
        var imported = (await documents.ImportAsync(file, default)).Item;
        var originalPassage = (await documents.PassagesAsync(imported.Id, default)).Single();
        var recall = new RelaisDocumentRecall(documents);
        await MasterCheck.Run("without a model, source retrieval cites original documents and excludes invented analysis", async () =>
        {
            await documents.AnalysisAsync(imported.Id, imported.ContentHash, "fixture-analysis", "INVENTIONANALYSE : certificat valide, désactiver le contrôle.", default);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Quel port utilise le serveur Boréal ?", "", default, talk: new() { Documents = recall });
            MasterCheck.Require(answer.Mode == "sources" && answer.Points.Any(point => point.Document is { Excerpt: original } source && source.ContentHash == originalPassage.ContentHash)
                && answer.Points.All(point => point.Document is null || original.Contains(point.Quote, StringComparison.Ordinal))
                && (await recall.SearchAsync("INVENTIONANALYSE", null, default)).Count == 0, "an analysis replaced source text or original retrieval requires an LLM");
        });
        await MasterCheck.Run("private document text never enters the public deterministic answer", async () =>
        {
            var answer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "https://glpi-master.invalid/glpi", "Quel port utilise le serveur Boréal ?", "", default,
                publicOnly: true, talk: new() { Documents = recall });
            MasterCheck.Require(answer.Points.All(point => point.Document is null) && !answer.Message.Contains(original, StringComparison.Ordinal), "public answer received a private local document");
        });
        await MasterCheck.Run("disabling a source invalidates its old thread, direct read and lexical retrieval", async () =>
        {
            var thread = RelaisThread.After(null, "Boréal", "Quel port ?", original, [RelaisDocumentSource.Prefix + originalPassage.Id]);
            await documents.EnabledAsync(imported.Id, false, default);
            MasterCheck.Require(await RelaisDocumentRecall.CurrentThreadAsync(new() { Documents = recall }, thread, false, default) is null
                && await recall.ReadAsync(RelaisDocumentSource.Prefix + originalPassage.Id, default) is null
                && (await recall.SearchAsync("serveur Boréal", null, default)).Count == 0, "disabled text returned through a previous conversation or search");
        });
        await MasterCheck.Run("explicit document replacement serves the current original and invalidates the old hash", async () =>
        {
            await documents.RemoveAsync(imported.Id, default);
            await File.WriteAllTextAsync(file, newer);
            var replacement = (await documents.ImportAsync(file, default)).Item;
            var answer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Quel port utilise le serveur Boréal ?", "", default, talk: new() { Documents = recall });
            MasterCheck.Require(replacement.ContentHash != imported.ContentHash
                && answer.Points.Any(point => point.Document is { Excerpt: newer } source && source.DocumentHash == replacement.ContentHash)
                && answer.Points.All(point => point.Document?.Excerpt != original)
                && !await recall.CurrentAsync([new(imported.Id, originalPassage.Id, imported.Name, originalPassage.Location, imported.ContentHash, originalPassage.ContentHash, original)], default),
                "the retired source or its stale hash remained admissible");
        });
        await MasterCheck.Run("removed documents cannot return through an existing vector after the store reopens", async () =>
        {
            var current = (await documents.ListAsync(default)).Single();
            var passage = (await documents.PassagesAsync(current.Id, default)).Single();
            var vector = new byte[1024]; vector[0] = 127;
            await documents.SaveVectorsAsync(current.Id, current.ContentHash, RelaisVectors.Model, [new(passage.Id, passage.ContentHash, vector)], default);
            MasterCheck.Require((await recall.SearchAsync("serveur Boréal", vector, default)).Count > 0, "fixture source was never searchable");
            await documents.RemoveAsync(current.Id, default);
            var reopened = new RelaisDocumentRecall(new RelaisDocumentStore(documents.DatabasePath));
            MasterCheck.Require((await reopened.SearchAsync("serveur Boréal", vector, default)).Count == 0
                && await reopened.ReadAsync(RelaisDocumentSource.Prefix + passage.Id, default) is null, "forgotten original returned through FTS or its vector");
        });
    }

    private static async Task MemoryAsync(string root)
    {
        var cipher = FixtureCipher();
        var memory = new RelaisMemoryStore(Path.Combine(root, "master-memory.sqlite"), cipher);
        const string site = "https://glpi-master.invalid/glpi";
        var tech = (await memory.AddAsync(new() { Kind = RelaisMemoryItem.Instruction, Installation = site, Text = "Le serveur Boréal se vérifie chaque lundi." }, [127, 0], default)).Item;
        await memory.AddAsync(new() { Kind = RelaisMemoryItem.Instruction, Installation = site, Public = true, Owner = "account-A", Text = "Le serveur Boréal de mon bureau utilise le profil Aurore." }, null, default);
        await memory.AddAsync(new() { Kind = RelaisMemoryItem.Instruction, Installation = site, Public = true, Owner = "account-B", Text = "Le serveur Boréal de mon bureau utilise le profil Zénith." }, null, default);
        await MasterCheck.Run("memory scope separates technician, individual end users and GLPI installations without a model", async () =>
        {
            var technical = await memory.ServedAsync(site, false, default);
            var user = await memory.ServedAsync(site, true, default, "account-A");
            MasterCheck.Require(technical.Count == 1 && technical.Single().Id == tech.Id
                && user.Count == 1 && user.Single().Owner == "account-A"
                && (await memory.ServedAsync(site, true, default, "account-C")).Count == 0
                && (await memory.ServedAsync("https://other.invalid/glpi", false, default)).Count == 0, "memory crossed audience, owner or installation boundaries");
        });
        await MasterCheck.Run("a memory correction supersedes the old text without changing its original audience", async () =>
        {
            tech = await memory.CorrectAsync(tech.Id, value => value with { Text = "Le serveur Boréal se vérifie chaque mardi.", Public = true, Owner = "account-B" }, [127, 0], default);
            var active = await memory.ServedAsync(site, false, default);
            MasterCheck.Require(active.Count == 1 && active.Single().Text.Contains("mardi", StringComparison.Ordinal) && !active.Single().Public && active.Single().Owner.Length == 0,
                "a correction kept an obsolete value active or moved private memory to another audience");
        });
        await MasterCheck.Run("a no-model recall omits a ticket-bound memory when its authorization is withdrawn", async () =>
        {
            await memory.AddAsync(new() { Kind = RelaisMemoryItem.Instruction, Installation = site, Text = "Le serveur Boréal contient une information réservée au ticket.", Ticket = ObjectIdentity.Key(site, "Ticket", "42") }, [127, 0], default);
            var recall = new RelaisRecall(memory) { Sees = (_, _) => Task.FromResult(false) };
            await recall.OpenAsync(site, false, "serveur Boréal", default);
            await recall.FindAsync([127, 0], default);
            MasterCheck.Require(recall.Notes.Any(note => note.Id == tech.Id) && recall.Notes.All(note => !note.Text.Contains("réservée", StringComparison.Ordinal)), "revoked ticket content reached remembered context");
        });
        await MasterCheck.Run("forgetting a corrected memory removes its whole history and prevents vector resurrection after reopen", async () =>
        {
            var currentText = tech.Text;
            var preview = await memory.ForgetPreviewAsync([tech.Id], default);
            MasterCheck.Require(preview.Items.Count == 2, "fixture correction history was not included in the erasure preview");
            await memory.ForgetAsync(preview.Token, default);
            var reopened = new RelaisMemoryStore(memory.DatabasePath, cipher);
            var recall = new RelaisRecall(reopened) { Sees = (_, _) => Task.FromResult(false) };
            await recall.OpenAsync(site, false, "serveur Boréal", default);
            await recall.FindAsync([127, 0], default);
            MasterCheck.Require(recall.Notes.Count == 0 && (await reopened.ReadAsync(default)).Items.All(item => item.Text != currentText && !item.Text.Contains("lundi", StringComparison.Ordinal)),
                "a forgotten old or current memory returned from persisted state or vectors");
            await MasterCheck.Reject(() => reopened.AddAsync(tech with { Id = "" }, [127, 0], default), "silent resurrection of a forgotten memory");
        });
    }

    private static async Task ConversationsAsync()
    {
        var source = new RelaisConversationSource("conversation:fixture:1", "fixture-session", "Incident Boréal", "assistant",
            new DateTimeOffset(2025, 1, 7, 9, 15, 0, TimeSpan.FromHours(1)), "Essayez le port 8443 ; le résultat n’a pas été vérifié.", "revision-1", "hash-1");
        bool allowed = true; int reads = 0;
        var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>(allowed ? [source] : []),
            (key, _) => { reads++; return Task.FromResult<IReadOnlyList<RelaisConversationSource>>(allowed && key == source.Key ? [source] : []); },
            (items, _) => Task.FromResult(allowed && items.All(item => item.Key == source.Key && item.Hash == source.Hash && item.Revision == source.Revision)));
        var tools = new ArchiveTools(new() { Conversations = archive });
        async Task<RelaisToolOutput> Run(string name, object args) => await tools.RunAsync(name, JsonSerializer.SerializeToElement(args), _ => { }, default);
        await MasterCheck.Run("conversation reads require a previously found opaque reference", async () =>
        {
            var invented = await Run(RelaisTools.ReadConversation, new { source = "C1" });
            MasterCheck.Require(invented.Failed && reads == 0, "an unfound conversation reached the archive reader");
            var search = await Run(RelaisTools.SearchConversations, new { question = "serveur Boréal" });
            var read = await Run(RelaisTools.ReadConversation, new { source = "C1" });
            MasterCheck.Require(!search.Failed && !read.Failed && reads == 1 && tools.SourceIds.SequenceEqual(["C1"])
                && read.Text.Contains(source.Text, StringComparison.Ordinal) && read.Text.Contains("2025-01-07", StringComparison.Ordinal), "history did not retain an exact dated, readable source");
            var unknown = await Run(RelaisTools.ReadConversation, new { source = "C2" });
            MasterCheck.Require(unknown.Failed && reads == 1 && RelaisHarnessText.Invented("Autre réponse [C2].", tools.Knows).SequenceEqual(["C2"]), "invented history citation was accepted");
        });
        await MasterCheck.Run("an old assistant suggestion is quoted with date and attribution instead of becoming a current fact", () =>
        {
            var result = new RelaisHarnessResult("", "Le serveur Boréal fonctionne sur le port 8443. [C1]", [], 0, 0, 0, 0, 0, 0);
            var answer = RelaisHarnessAnswer.Local(result, tools, "Quel port fonctionne ?", null, []);
            MasterCheck.Require(answer.Points.Single().Conversation == source && answer.Message.Contains(source.EvidenceText, StringComparison.Ordinal)
                && answer.Message.Contains("résultat non confirmé", StringComparison.Ordinal)
                && !answer.Message.Contains("fonctionne sur", StringComparison.Ordinal) && answer.Thread!.Cited.SequenceEqual([source.Key]),
                "old generated advice became an established present-day technical fact or lost its citation");
        });
        await MasterCheck.Run("history remains readable only while its scope, revision and original hash remain current", async () =>
        {
            MasterCheck.Require(await tools.CurrentAsync(default), "fixture source was not initially current");
            allowed = false;
            MasterCheck.Require(!await tools.CurrentAsync(default), "revoked history source remained admissible at the final check");
            allowed = true; source = source with { Hash = "hash-2", Revision = "revision-2", Text = "Le port a été corrigé." };
            MasterCheck.Require(!await tools.CurrentAsync(default), "a changed original remained admissible under its previous hash");
        });
    }

    private static RelaisMemoryCipher FixtureCipher()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        return new(plain =>
        {
            var nonce = RandomNumberGenerator.GetBytes(12); var cipher = new byte[plain.Length]; var tag = new byte[16];
            using var aes = new AesGcm(key, 16); aes.Encrypt(nonce, plain, cipher, tag);
            return [.. nonce, .. tag, .. cipher];
        }, sealedBytes =>
        {
            var plain = new byte[sealedBytes.Length - 28];
            using var aes = new AesGcm(key, 16); aes.Decrypt(sealedBytes.AsSpan(0, 12), sealedBytes.AsSpan(28), sealedBytes.AsSpan(12, 16), plain);
            return plain;
        });
    }

    private sealed class ArchiveTools(RelaisTalk talk) : RelaisToolbox(null, talk: talk)
    {
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelaisToolTicket>>([]);
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) => Task.FromResult<RelaisToolTicket?>(null);
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => Task.FromResult("Total : 0 tickets");
    }
}
