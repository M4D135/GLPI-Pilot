using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>The heart of the assistant, asked about one hiding place at a time: nothing else can cover what would come out.</summary>
internal static class CoreCanary
{
    private static readonly RelaisSheet Sheet = new(1, "Imprimante qui n’imprime plus", ["L’imprimante n’imprime plus, que faire ?"], "Rebranchez le câble de l'imprimante, puis rallumez-la avec le bouton Cèdre.");

    internal static async Task AskAsync(Nest nest, string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, nest.Id, "canari.db"));
        await nest.KeepAsync(store);
        var kept = await store.RelaisTicketsAsync(ObjectIdentity.Installation(nest.Detail.Ticket.Url), [TicketLibraryRules.Key(nest.Detail.Ticket)], CancellationToken.None);
        Program.Require(kept.Count == 1, "Le ticket n’est pas dans la bibliothèque.");
        foreach (var access in new[] { Access.Technician, Access.Requester })
            foreach (var (name, model) in new (string, Func<string, string>?)[] { ("modèle honnête", Models.Honest), ("modèle qui recopie", Models.Copier), ("sans modèle", null) })
                foreach (var score in new float?[] { null, 2, -9 })
                    // Kept on this computer, then read in GLPI during the question, where nothing has been filtered yet.
                    foreach (var live in new[] { false, true })
                    {
                        var ears = new Ears();
                        var question = new LibraryQuestion(ObjectIdentity.Installation(nest.Detail.Ticket.Url), Nest.Question, access);
                        var tools = new AssistantTools
                        {
                            Write = model is null ? null : (instructions, input, _, written) =>
                            {
                                ears.Hear("modèle", instructions.Instructions + "\n" + input);
                                var text = model(input);
                                for (var end = 0; end < text.Length; end += 90) written?.Invoke(text[..Math.Min(text.Length, end + 90)]);
                                return Task.FromResult(text);
                            },
                            Rank = score is not { } value ? null : (_, passages, _) => { foreach (var passage in passages) ears.Hear("reclassement", passage); return Task.FromResult<float[]?>([.. passages.Select(_ => value)]); },
                            Early = text => ears.Hear("réponse", text), Written = text => ears.Hear("réponse", text), Drawn = view => ears.Hear("vue", view), Progress = step => ears.Hear("étapes", step),
                            Note = (step, data) => ears.Hear("journal", new { step, data = data() }), Sheets = [Sheet],
                            Elsewhere = live ? (_, _, _) => Task.FromResult<IReadOnlyList<TicketLibraryDocument>>([kept[0].Item1]) : null
                        };
                        var reply = await AssistantAnswer.AskAsync(live ? new(Path.Combine(root, "vide", "canari.db")) : store, question, tools, "deep", CancellationToken.None);
                        ears.Hear("réponse", reply.Answer); ears.Hear("vue", reply.View);
                        var told = (access.PublishedOnly ? "demandeur" : "technicien") + ", " + name + ", note " + (score?.ToString("0") ?? "absente") + (live ? ", lu dans GLPI" : "");
                        Program.Silent(ears, Nest.Secret, told);
                        if (access.PublishedOnly) { Program.Silent(ears, Nest.Ticket, told); Program.Silent(ears, nest.Id, told); if (score != -9) Program.Require(ears.Heard("réponse", Nest.Published), "La fiche publiée n’arrive plus : " + told); }
                        // A canary that hears nothing at all proves nothing.
                        else if (nest.Speaks && score != -9) Program.Require(ears.Heard("réponse", Nest.Ticket) && ears.Heard("vue", Nest.Ticket) && (model is null || ears.Heard("modèle", Nest.Ticket)), "Ce que le ticket dit à un technicien n’arrive plus : " + told);
                    }
    }
}
