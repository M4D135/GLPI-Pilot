using System.Buffers.Binary;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Ticket status commands and the local model status must preserve their public contracts.
internal static class RelaisStatusChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: the six GLPI statuses, including assigned and planned, map to their native codes", () =>
        {
            foreach (var (question, value) in new[]
            {
                ("Passe le ticket #42 en nouveau", "1"),
                ("Passe le ticket #42 en attribué", "2"),
                ("Passe le ticket #42 en cours (attribué)", "2"),
                ("Mets le statut du ticket 42 à « En cours (Attribué) »", "2"),
                ("Passe le ticket #42 en planifié", "3"),
                ("Passe le ticket #42 au statut Planifié", "3"),
                ("Change le statut du ticket 42 en en cours (planifié)", "3"),
                ("Passe le ticket #42 en attente", "4"),
                ("Passe le ticket #42 en résolu", "5"),
                ("Passe le ticket #42 en clos", "6"),
                ("Passe le ticket #42 en cours", "cours")
            })
            {
                var parsed = PilotApplication.ParseRelaisCommand(question);
                if (parsed.Kind != "status" || parsed.Id != "42" || parsed.Value != value)
                    throw new InvalidOperationException(question + " → " + parsed.Kind + " " + parsed.Id + " " + parsed.Value);
            }
            return Task.CompletedTask;
        }),
        ("Relais downloads: selected model status preserves a legacy installation without adding a catalogue card", async () =>
        {
            await using var f = new SessionFixture();
            var absent = await f.Call("relais.agent.status");
            var absentModel = absent.GetProperty("selectedModel");
            if (absentModel.GetProperty("id").GetString() != RelaisModelCatalog.DistilledId
                || absentModel.GetProperty("installed").GetBoolean())
                throw new InvalidOperationException("An empty profile must expose the mini default without claiming installed weights.");

            var model = RelaisModelCatalog.Language(RelaisModelCatalog.FastId);
            var path = Path.Combine(f.Root, "Relais", "models", model.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteWeights(path, model);
            RelaisModelCatalog.Select(RelaisModelCatalog.PackDirectory, model.Id);
            var installed = await f.Call("relais.agent.status");
            var selected = installed.GetProperty("selectedModel");
            var ids = installed.GetProperty("models").EnumerateArray().Select(value => value.GetProperty("id").GetString()).ToArray();
            if (selected.GetProperty("id").GetString() != model.Id || selected.GetProperty("name").GetString() != model.Name
                || !selected.GetProperty("installed").GetBoolean() || installed.GetProperty("modelId").GetString() != model.Id
                || installed.GetProperty("selectedId").GetString() != model.Id
                || !ids.SequenceEqual(RelaisModelCatalog.ChatIds) || ids.Contains(model.Id)
                || installed.GetProperty("selectionNotice").GetString() != RelaisModelCatalog.SelectionNotice(model.Id))
                throw new InvalidOperationException("The selected legacy model must remain installed and named outside the three current choices, with its migration notice.");

            using (var file = File.OpenWrite(path)) file.SetLength(24);
            var damaged = await f.Call("relais.agent.status");
            if (damaged.GetProperty("selectedModel").GetProperty("installed").GetBoolean()
                || damaged.GetProperty("selectedModel").GetProperty("id").GetString() != RelaisModelCatalog.DistilledId)
                throw new InvalidOperationException("A saved legacy choice with truncated weights must not remain reported as installed.");
        }),
        ("Relais downloads: the user profile does not expose the selected model or the technical catalogue", async () =>
        {
            await using var f = new SessionFixture();
            await f.Call("profile.select", new { audience = "user" });
            var status = await f.Call("relais.agent.status");
            if (status.GetProperty("profile").GetProperty("active").GetString() != "user"
                || status.TryGetProperty("models", out _) || status.TryGetProperty("legacyModels", out _) || status.TryGetProperty("selectedModel", out _)
                || status.TryGetProperty("modelId", out _) || status.TryGetProperty("selectedId", out _)
                || status.TryGetProperty("selectionNotice", out _) || status.TryGetProperty("ranking", out _))
                throw new InvalidOperationException("The conversation-only status must retain its restricted fields.");
        }),
        ("Relais downloads: chat removal binds confirmation to the selected files and protects other models", async () =>
        {
            await using var f = new SessionFixture();
            var dir = Path.Combine(f.Root, "Relais", "models");
            Directory.CreateDirectory(dir);
            var id = RelaisModelCatalog.DistilledId;
            var target = Path.Combine(dir, RelaisModelCatalog.Language(id).FileName) + ".partial";
            var keep = Path.Combine(dir, RelaisModelCatalog.Language(RelaisModelCatalog.MediumId).FileName) + ".partial";
            File.WriteAllText(target, "1");
            File.WriteAllText(keep, "2");
            async Task<string> Preview() => (await f.Call("relais.model.removal.plan", new { modelId = id })).GetProperty("confirmation").GetString()!;
            async Task Reject(string confirmation, bool confirmed)
            {
                try { await f.Call("relais.model.remove", new { modelId = id, confirmation, confirmed }); throw new Exception("Stale or absent consent accepted"); }
                catch (InvalidOperationException) { }
                if (!File.Exists(target) || !File.Exists(keep)) throw new Exception("Files removed without confirmation");
            }
            await Reject(await Preview(), false);
            var stale = await Preview();
            File.AppendAllText(target, "3");
            await Reject(stale, true);
            var valid = await Preview();
            await f.Call("relais.model.remove", new { modelId = id, confirmation = valid, confirmed = true });
            if (File.Exists(target) || File.ReadAllText(keep) != "2") throw new Exception("Incorrect chat model removal");
            File.WriteAllText(target, "4");
            await Reject(valid, true);
        }),
        ("Relais downloads: ranking status and confirmed removal preserve chat and BGE", async () =>
        {
            await using var f = new SessionFixture();
            var absent = (await f.Call("relais.agent.status")).GetProperty("ranking");
            if (absent.GetProperty("id").GetString() != RelaisModelCatalog.RankingId
                || absent.GetProperty("installed").GetBoolean() || absent.GetProperty("recommended").GetBoolean()
                || absent.GetProperty("downloadBytes").GetInt64() != RelaisModelCatalog.Ranking.Bytes)
                throw new InvalidOperationException("The optional ranker must have its own uninstalled status.");
            var directory = Path.Combine(f.Root, "Relais", "models");
            Directory.CreateDirectory(directory);
            var rankPath = Path.Combine(directory, RelaisModelCatalog.Ranking.FileName);
            var meaningPath = Path.Combine(directory, RelaisModelCatalog.Meaning.FileName);
            var chat = RelaisModelCatalog.Language(RelaisModelCatalog.FastId);
            var chatPath = Path.Combine(directory, chat.FileName);
            WriteWeights(rankPath, RelaisModelCatalog.Ranking);
            WriteWeights(meaningPath, RelaisModelCatalog.Meaning);
            WriteWeights(chatPath, chat);
            RelaisModelCatalog.Select(RelaisModelCatalog.PackDirectory, chat.Id);
            var installed = await f.Call("relais.agent.status");
            if (!installed.GetProperty("ranking").GetProperty("installed").GetBoolean()
                || installed.GetProperty("models").EnumerateArray().Any(row => row.GetProperty("id").GetString() == RelaisModelCatalog.RankingId)
                || installed.GetProperty("selectedId").GetString() != chat.Id)
                throw new InvalidOperationException("Installing the ranker must not change the selected chat model or its catalogue.");
            try { await f.Call("relais.agent.remove", new { modelId = RelaisModelCatalog.RankingId }); throw new Exception("Unconfirmed removal accepted."); }
            catch (InvalidOperationException) { }
            foreach (var refused in new[] { chat.Id, RelaisModelCatalog.MeaningId, "../weights" })
            {
                try { await f.Call("relais.agent.remove", new { modelId = refused, confirmed = true }); throw new Exception("Non-ranker removal accepted."); }
                catch (InvalidDataException) { }
            }
            if (!File.Exists(rankPath) || !File.Exists(meaningPath) || !File.Exists(chatPath))
                throw new InvalidOperationException("Rejected removals must leave every component intact.");
            using (var file = File.OpenWrite(rankPath)) file.SetLength(24);
            var damaged = (await f.Call("relais.agent.status")).GetProperty("ranking");
            if (damaged.GetProperty("installed").GetBoolean() || string.IsNullOrEmpty(damaged.GetProperty("issue").GetString()))
                throw new InvalidOperationException("A damaged ranker must be reported for repair.");
            var removed = await f.Call("relais.agent.remove", new { modelId = RelaisModelCatalog.RankingId, confirmed = true });
            var after = await f.Call("relais.agent.status");
            if (!removed.GetProperty("removed").GetBoolean() || File.Exists(rankPath)
                || after.GetProperty("ranking").GetProperty("installed").GetBoolean()
                || !after.GetProperty("meaning").GetProperty("installed").GetBoolean()
                || after.GetProperty("selectedId").GetString() != chat.Id || !File.Exists(chatPath)
                || RelaisLocalModel.PackWrites != 0)
                throw new InvalidOperationException("Removing a damaged ranker must preserve BGE, the selected chat model and the released pack lease.");
        })
    ];

    private static void WriteWeights(string path, RelaisModelFile model)
    {
        // Only the structural inventory is exercised; no real weights are downloaded or loaded.
        using var file = File.Create(path);
        file.SetLength(model.Bytes);
        Span<byte> header = stackalloc byte[24];
        "GGUF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 3);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], 1);
        file.Write(header);
    }
}
