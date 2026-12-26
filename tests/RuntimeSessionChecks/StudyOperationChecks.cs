using System.Text.Json;
using GlpiPilot.Runtime;

// The study of the solved tickets as the page and the clock of the application reach it: who may use it, when it works, and how it gives the computer back.
internal static class StudyOperationChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Assistant: a study asked by hand gives a card, and only a card read by a person is served", async () =>
        {
            await using var f = await OpenAsync();
            var view = await f.Call("study.view");
            Require(view.GetProperty("available").GetBoolean() && !view.GetProperty("atRest").GetProperty("allowed").GetBoolean() && view.GetProperty("cards").GetArrayLength() == 0
                && view.GetProperty("next").GetProperty("reason").GetString()!.Contains("tickets résolus", StringComparison.Ordinal), view.GetRawText());
            await f.Call("study.start", new { subject = Subject });
            view = await UntilAsync(f, view => view.GetProperty("cards").GetArrayLength() == 1 && !Working(view), "la fiche attend d’être relue");
            var card = view.GetProperty("cards")[0].GetProperty("card");
            Require(card.GetProperty("card").GetProperty("gestures")[0].GetProperty("text").GetString() == "Réencodage du badge du gardien depuis le poste d’accueil.", card.GetRawText());
            Require(view.GetProperty("last").GetProperty("exam").GetProperty("total").GetInt32() > 0, view.GetRawText());
            var progress = f.Events.Where(item => item.Name == "study.progress").Select(item => JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json)).ToList();
            Require(progress.Any(item => item.GetProperty("stage").GetString() == "read") && progress.Any(item => item.GetProperty("stage").GetString() == "exam") && !progress[^1].GetProperty("working").GetBoolean(), "Les étapes sont dites : " + progress.Count);
            async Task<string> Served() => (await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "savoir-1", history = false })).GetProperty("view").GetRawText();
            Require(!(await Served()).Contains("savoir:", StringComparison.Ordinal), "Une fiche non relue a été servie.");
            view = await f.Call("study.review", new { id = card.GetProperty("id").GetString(), verdict = "exact" });
            Require(view.GetProperty("cards").GetArrayLength() == 0 && view.GetProperty("topics")[0].GetProperty("card").GetProperty("status").GetString() == "kept", view.GetRawText());
            Require(await Served() is var after && after.Contains("savoir:", StringComparison.Ordinal), after);
            // Undo applies to the actual button press, even if a different conversation also failed in the meantime.
            var learned = "savoir:" + card.GetProperty("id").GetString();
            var first = await f.Call("study.feedback", new { key = learned, conversationId = "test-a", works = false });
            var second = await f.Call("study.feedback", new { key = learned, conversationId = "test-b", works = false });
            Require(!(await Served()).Contains("savoir:", StringComparison.Ordinal), "La seconde conversation doit retirer la fiche.");
            async Task Undo(string conversationId, JsonElement saved, bool expected)
            {
                var result = await f.Call("study.feedback", new { key = learned, conversationId, undo = saved.GetProperty("receipt").GetString() });
                Require(result.GetProperty("saved").GetBoolean() == expected, result.GetRawText());
            }
            await Undo("test-b", first, false);
            Require(!(await Served()).Contains("savoir:", StringComparison.Ordinal), "Une autre conversation a pu annuler le premier avis.");
            await Undo("test-a", first, true);
            await Undo("test-a", first, false);
            Require((await Served()).Contains("savoir:", StringComparison.Ordinal), "L’annulation du premier avis doit rétablir la fiche.");
            await Undo("test-b", second, true);
            // The message, then the button: one person, one failure. The card goes away with the second conversation.
            var key = "savoir:" + card.GetProperty("id").GetString();
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "savoir-2", conversationId = "essai-a", history = false });
            Require(answer.GetProperty("view").GetProperty("gestures")[0].GetProperty("key").GetString() == key, answer.GetRawText());
            await f.Call("assistant.ask", new { question = "Ça ne marche pas", requestId = "savoir-3", conversationId = "essai-a", history = false, thread = answer.GetProperty("thread") });
            await f.Call("study.feedback", new { key, conversationId = "essai-a", works = false });
            Require((await Served()).Contains("savoir:", StringComparison.Ordinal), "Un seul échec a retiré la fiche.");
            await f.Call("assistant.ask", new { question = "Ça ne marche pas", requestId = "savoir-4", conversationId = "essai-b", history = false, thread = answer.GetProperty("thread") });
            Require(!(await Served()).Contains("savoir:", StringComparison.Ordinal), "Une fiche deux fois sans effet a été servie.");
            foreach (var (verdict, id) in new[] { ("exact", card.GetProperty("id").GetString()!), ("exact", "inconnue"), ("autre", card.GetProperty("id").GetString()!) })
                await RefusedAsync(() => f.Call("study.review", new { id, verdict }), "Relecture acceptée : " + verdict);
        }),
        ("Assistant: a study is out of reach of a requester", async () =>
        {
            await using var f = await OpenAsync();
            f.App.UseStudyAudience("user");
            foreach (var operation in new[] { "study.view", "study.start", "study.stop", "study.idle", "study.review", "study.feedback" })
                await RefusedAsync(() => f.Call(operation), operation + " accepté pour un compte Utilisateur");
            f.App.StudyWorkstation = () => (TimeSpan.FromHours(1), true);
            await f.App.TickAsync();
            await Task.Delay(300);
            Require(f.Events.All(item => item.Name != "study.progress"), "Une étude a commencé pour un compte Utilisateur.");
        }),
        ("Assistant: a study gives way to a question at once, and goes on where it was", async () =>
        {
            await using var f = await OpenAsync();
            var (reading, stopped, read) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), 0);
            f.App.UseStudyModel(async (_, ct) =>
            {
                if (Interlocked.Increment(ref read) != 3) return "SIGNES : aucun\nCAUSE : aucun\nGESTES : aucun\nCONTROLE : aucun";
                reading.SetResult();
                try { await Task.Delay(Timeout.Infinite, ct); } finally { stopped.SetResult(); }
                return "";
            });
            await f.Call("study.start", new { subject = Subject });
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using (f.App.StudyQuiet())
            {
                await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(400);
                Require((await f.Call("study.view")).GetProperty("now") is var now && now.GetProperty("working").GetBoolean() && now.GetProperty("waits").GetString() == "busy" && Volatile.Read(ref read) == 3, now.GetRawText());
            }
            await UntilAsync(f, view => view.GetProperty("cards").GetArrayLength() == 1 && !Working(view), "l’étude reprend seule");
            Require(read == Tickets + 1, "Seul le ticket interrompu est relu : " + read);
        }),
        ("Assistant: a study is stopped by hand while something else runs", async () =>
        {
            await using var f = await OpenAsync();
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.App.UseStudyModel(async (_, ct) => { reading.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; });
            await f.Call("study.start", new { subject = Subject });
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Require((await f.Call("study.stop")).GetProperty("stopped").GetBoolean(), "Rien n’a été arrêté.");
            var view = await UntilAsync(f, view => !Working(view), "l’étude s’arrête");
            Require(view.GetProperty("next").GetProperty("begun").GetBoolean() && view.GetProperty("next").GetProperty("subject").GetString() == Subject, view.GetRawText());
        }),
        ("Assistant: a study asked again just after it was stopped begins again", async () =>
        {
            await using var f = await OpenAsync();
            var (reading, read) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), 0);
            f.App.UseStudyModel(async (_, ct) =>
            {
                if (Interlocked.Increment(ref read) > 1) return "";
                reading.SetResult();
                // An engine that takes its time to stop.
                try { await Task.Delay(Timeout.Infinite, ct); } finally { await Task.Delay(700, CancellationToken.None); }
                return "";
            });
            await f.Call("study.start", new { subject = Subject });
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await f.Call("study.stop");
            await f.Call("study.start", new { subject = Subject });
            await UntilAsync(f, view => view.GetProperty("cards").GetArrayLength() == 1 && !Working(view), "l’étude redemandée se termine");
        }),
        ("Assistant: a study that fails says so", async () =>
        {
            await using var f = await OpenAsync();
            // An engine that gives up by itself is no order to stop.
            f.App.UseStudyModel((_, _) => throw new OperationCanceledException());
            await f.Call("study.start", new { subject = Subject });
            var view = await UntilAsync(f, view => !Working(view), "l’étude s’arrête");
            Require(view.GetProperty("now").GetProperty("failed").GetBoolean() && view.GetProperty("next").GetProperty("subject").GetString() == Subject, view.GetRawText());
            f.App.UseStudyModel((_, _) => Task.FromResult(""));
            await f.Call("study.start");
            view = await UntilAsync(f, view => view.GetProperty("cards").GetArrayLength() == 1 && !Working(view), "l’étude reprend");
            Require(!view.GetProperty("now").GetProperty("failed").GetBoolean(), view.GetRawText());
        }),
        ("Assistant: at rest, the study works only when allowed and while nobody needs the computer", async () =>
        {
            await using var f = await OpenAsync();
            var idle = TimeSpan.FromMinutes(10);
            var (mains, looks) = (true, 0);
            f.App.StudyWorkstation = () => { if (idle == TimeSpan.Zero) Interlocked.Increment(ref looks); return (idle, mains); };
            async Task<bool> Starts() { await f.App.TickAsync(); await Task.Delay(400); return f.Events.Any(item => item.Name == "study.progress" && JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json).GetProperty("stage").GetString() is { Length: > 0 }); }
            Require(!await Starts() && f.Events.All(item => item.Name != "study.progress" || JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json).GetProperty("subject").GetString() == ""), "L’étude a commencé sans permission.");
            var view = await f.Call("study.idle", new { enabled = true });
            Require(view.GetProperty("atRest").GetProperty("waits").GetString() == "", view.GetRawText());
            mains = false; Require(!await Starts() && await WaitsAsync(f) == "battery", "Sur batterie.");
            mains = true; idle = TimeSpan.FromSeconds(5); Require(!await Starts() && await WaitsAsync(f) == "used", "Poste utilisé.");
            idle = TimeSpan.FromMinutes(10);
            var (reading, stopped) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));
            f.App.UseStudyModel(async (_, ct) =>
            {
                if (stopped.Task.IsCompleted) return "";
                reading.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, ct); } finally { stopped.TrySetResult(Volatile.Read(ref looks)); }
                return "";
            });
            await f.App.TickAsync();
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(20));
            idle = TimeSpan.Zero;
            // The time it takes depends on the machine that runs this check: 0.25 s as a rule, over a second when it stalls. The number of looks does not.
            Require(await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)) == 1, "Le poste n’est pas rendu au premier regard.");
            await UntilAsync(f, view => !Working(view) && view.GetProperty("next").GetProperty("begun").GetBoolean(), "l’étude garde sa place");
            idle = TimeSpan.FromMinutes(10);
            await f.App.TickAsync();
            await UntilAsync(f, view => view.GetProperty("cards").GetArrayLength() > 0, "l’étude reprend au repos suivant");
            await f.Call("study.idle", new { enabled = false });
            await UntilAsync(f, view => !Working(view), "la permission retirée l’arrête");
        })
    ];

    private const string Subject = "badge refusé au portillon";
    private const int Tickets = 6;
    // The same solution everywhere would be taken for a habit of the house, which documents nothing.
    private static readonly string[] Doors = ["Orvane", "Belmor", "Cadrin", "Dorsal", "Estival", "Falguier"];

    private static async Task<SessionFixture> OpenAsync()
    {
        var f = new SessionFixture(new RelaisResponseBrowser().Service);
        f.App.UseStudyAudience("tech");
        for (var index = 0; index < Tickets; index++)
            await f.App.SeedRelaisComposedFixtureAsync((101 + 50 * index).ToString(System.Globalization.CultureInfo.InvariantCulture), "Badge du gardien refusé au portillon " + (index % 2 == 0 ? "nord" : "sud"),
                (index % 3 == 2 ? "Remplacement du lecteur de badge du portillon par le fournisseur Orion." : "Réencodage du badge du gardien depuis le poste d’accueil.") + " Test de passage concluant à l’entrée " + Doors[index] + ".");
        f.App.UseStudyModel((_, _) => Task.FromResult(""));
        return f;
    }

    private static bool Working(JsonElement view) => view.GetProperty("now").GetProperty("working").GetBoolean();
    private static async Task<string> WaitsAsync(SessionFixture f) => (await f.Call("study.view")).GetProperty("atRest").GetProperty("waits").GetString()!;

    private static async Task<JsonElement> UntilAsync(SessionFixture f, Func<JsonElement, bool> holds, string what)
    {
        JsonElement view = default;
        for (var look = 0; look < 200; look++)
        {
            view = await f.Call("study.view");
            if (holds(view)) return view;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("Attendu : " + what + ". Vu : " + view.GetRawText());
    }

    private static async Task RefusedAsync(Func<Task> call, string message)
    {
        try { await call(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseStudyAudience(string audience) => _preferredAudience = audience;
        internal void UseStudyModel(Func<string, CancellationToken, Task<string>> reads) => RelaisTestModel = (stage, input, ct) => stage == "study" ? reads(input, ct) : Task.FromResult("UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
        internal IDisposable StudyQuiet() => QuietRelais();
    }
}
