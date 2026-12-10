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
                || status.TryGetProperty("models", out _) || status.TryGetProperty("selectedModel", out _)
                || status.TryGetProperty("modelId", out _) || status.TryGetProperty("selectedId", out _)
                || status.TryGetProperty("selectionNotice", out _))
                throw new InvalidOperationException("The conversation-only status must retain its restricted fields.");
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
