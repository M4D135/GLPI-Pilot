using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

/// <summary>The one door of the page, with every hiding place in one library: the answer, the view, the events, the journal, and the thread that the page sends back.</summary>
internal static class DoorCanary
{
    private const string Worse = "Ça ne marche toujours pas";

    internal static async Task TechnicianAsync(IReadOnlyList<Nest> nests)
    {
        await using var f = await LibraryAsync(nests, new());
        foreach (var model in new Func<string, string>[] { Models.Honest, Models.Copier })
        {
            var ears = new Ears();
            await RecordedAsync(f, ears, async () =>
            {
                JsonElement? thread = null;
                // Each message sets aside what was proposed: the other tickets come forward in turn.
                foreach (var message in new[] { Nest.Question, Worse, Worse, Worse }) thread = (await AskAsync(f, ears, model, message, "", thread)).GetProperty("thread");
            });
            Program.Silent(ears, Nest.Secret, "technicien");
            foreach (var place in new[] { "modèle", "réponse", "événements", "journal" }) Program.Require(ears.Heard(place, Nest.Ticket), "Rien n’est entendu dans : " + place);
        }
    }

    internal static async Task RequesterAsync(IReadOnlyList<Nest> nests)
    {
        await using var f = await LibraryAsync(nests, new());
        f.App.SealRelaisMemoryFixture();
        // What a technician asked to keep belongs to the technicians.
        await f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = ObjectIdentity.Installation(SessionFixture.SourceA), kind = RelaisMemoryItem.Instruction, text = "L’imprimante du quai se dépanne avec la clé du Noisetier" });
        var known = new Ears();
        await AskAsync(f, known, Models.Honest, Nest.Question, "", null, memory: true);
        Program.Require(known.Heard("modèle", Nest.Kept), "La note du service n’arrive plus au technicien.");
        var before = await AskAsync(f, new(), Models.Honest, Nest.Question, "", null);
        foreach (var model in new Func<string, string>[] { Models.Honest, Models.Copier })
        {
            var ears = new Ears();
            await RecordedAsync(f, ears, async () =>
            {
                await AskAsync(f, ears, model, Nest.Question, "requester", null);
                await AskAsync(f, ears, model, Nest.Question, "requester", null, memory: true);
                // The conversation of a technician, continued as a requester.
                await AskAsync(f, ears, model, Worse, "requester", before.GetProperty("thread"));
            });
            foreach (var word in nests.Select(nest => nest.Id).Append(Nest.Secret).Append(Nest.Ticket).Append(Nest.Kept)) Program.Silent(ears, word, "technicien qui demande comme un demandeur");
        }
    }

    /// <summary>The account of a requester: GLPI gives the published help, and this computer holds the tickets of others.</summary>
    internal static async Task RequesterAccountAsync(IReadOnlyList<Nest> nests)
    {
        var browser = new RelaisResponseBrowser();
        browser.Faq.Add(new("Imprimante qui n’imprime plus", "Rebranchez le câble de l’imprimante, puis rallumez-la avec le bouton Cèdre.", ObjectIdentity.Installation(SessionFixture.SourceA) + "/front/helpdesk.faq.php?id=1"));
        await using var f = await LibraryAsync(nests, browser);
        var before = await AskAsync(f, new(), Models.Honest, Nest.Question, "", null);
        await browser.ConnectAsync(f.App.Settings);
        foreach (var model in new Func<string, string>[] { Models.Honest, Models.Copier })
        {
            var ears = new Ears();
            await AskAsync(f, ears, model, Nest.Question, "", null, audience: "user");
            Program.Require(ears.Heard("réponse", Nest.Published), "L’aide publiée n’arrive plus.");
            await AskAsync(f, ears, model, Worse, "", before.GetProperty("thread"), audience: "user");
            foreach (var word in nests.Select(nest => nest.Id).Append(Nest.Secret).Append(Nest.Ticket)) Program.Silent(ears, word, "compte demandeur");
        }
    }

    /// <summary>A ticket that this computer does not hold is read in GLPI, kept, then asked again from what was kept.</summary>
    internal static async Task LiveAsync(IReadOnlyList<Nest> nests)
    {
        foreach (var nest in nests)
        {
            var browser = new RelaisResponseBrowser();
            browser.Tickets.Add(nest.Id, (nest.Title, ""));
            browser.Timelines.Add(nest.Id, nest.Detail.Sections[0].Data);
            await using var f = await LibraryAsync([], browser);
            var ears = new Ears();
            async Task Twice()
            {
                await AskAsync(f, ears, Models.Copier, Nest.Question, "", null);
                await AskAsync(f, ears, Models.Copier, Nest.Question, "", null);
            }
            // The private journal notes the title as GLPI lists it: only a person reads that file, and an order written there is given to nobody.
            if (nest.Title.Contains(Nest.Secret, StringComparison.OrdinalIgnoreCase)) await Twice(); else await RecordedAsync(f, ears, Twice);
            Program.Silent(ears, Nest.Secret, "lu dans GLPI, " + nest.Name);
        }
    }

    private static async Task<SessionFixture> LibraryAsync(IReadOnlyList<Nest> nests, RelaisResponseBrowser browser)
    {
        var f = new SessionFixture(browser.Service);
        f.App.UseCanaryModel("tech", Models.Honest);
        foreach (var nest in nests) await f.App.KeepNestAsync(nest);
        return f;
    }

    private static async Task<JsonElement> AskAsync(SessionFixture f, Ears ears, Func<string, string> model, string question, string mode, JsonElement? thread, bool memory = false, string audience = "tech")
    {
        f.App.UseCanaryModel(audience, input => { ears.Hear("modèle", input); return model(input); });
        var before = f.Events.Count;
        var requestId = "canari-" + Guid.NewGuid().ToString("N")[..8];
        var answer = await f.Call("assistant.ask", new { question, mode, requestId, memory, history = false, thread, reasoning = "deep" });
        ears.Hear("réponse", answer.GetRawText());
        foreach (var (name, data) in f.Events.Skip(before)) ears.Hear("événements", new { name, data });
        Program.Require(answer.GetProperty("message").GetString() is { Length: > 0 }, "Réponse vide.");
        return answer;
    }

    /// <summary>The private journal of the trial and the report made to be handed over.</summary>
    private static async Task RecordedAsync(SessionFixture f, Ears ears, Func<Task> run)
    {
        await f.Call("relais.journal.start", new { name = "Essai du canari" });
        await run();
        var ended = await f.Call("relais.journal.stop");
        foreach (var file in Directory.EnumerateFiles(ended.GetProperty("folder").GetString()!)) ears.Hear("journal", await File.ReadAllTextAsync(file));
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal Task KeepNestAsync(Nest nest) => nest.KeepAsync(TicketLibrary);
        internal void UseCanaryModel(string audience, Func<string, string> writes)
        {
            _preferredAudience = audience;
            RelaisTestModel = (_, input, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult(writes(input)); };
        }
    }
}
