using System.Diagnostics;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// A question to the assistant lasts as long as the model needs. What the person does meanwhile succeeds at once, gives the state it would
// have given alone, and never lets the answer of a session that was left reach the page.
internal static class QuestionLaneChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private const string Answer = "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]";

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Lanes: during a question of a minute the planning, the library, a ticket and a setting answer within a second", async () =>
        {
            await using var f = await FixtureAsync(); var question = await AskAsync(f);
            await FastAsync(f, "session.get"); await FastAsync(f, "settings.get");
            await FastAsync(f, "workplace.overview", new { revision = f.App.Revision });
            await FastAsync(f, "calendar.get", Range);
            await FastAsync(f, "calendar.save", new { intervention = Visit("Visite du site", 2) });
            Require((await FastAsync(f, "calendar.get", Range)).GetRawText().Contains("Visite du site", StringComparison.Ordinal), "Le planning garde l’intervention.");
            // Données and Réglages show nothing before these reads: the library and the settings are reached through them.
            foreach (var operation in new[] { "cache.state", "records.quality", "deployment.state" }) await FastAsync(f, operation);
            await FastAsync(f, "library.get");
            Require((await FastAsync(f, "library.search", new { text = "badge" })).GetRawText().Contains("Badge du gardien", StringComparison.Ordinal), "La bibliothèque répond.");
            await FastAsync(f, "records.list", new { revision = f.App.Revision, page = 0, pageSize = 50 });
            var opened = await FastAsync(f, "workplace.ticket.open", new { revision = f.App.Revision, rowIndex = 1 });
            Require(opened.GetProperty("personal").GetProperty("id").GetString() == "42", opened.GetRawText());
            var before = f.App.Settings; var settings = before.Copy(); settings.InterfaceZoomPercent = 110;
            await FastAsync(f, "settings.save", new { revision = f.App.Revision, settings });
            await FastAsync(f, "app.appearance", new { zoom = 120 });
            Require(f.App.Settings.InterfaceZoomPercent == 120 && before.InterfaceZoomPercent == 100, "Les réglages lus par la question sont remplacés, jamais modifiés sur place.");
            Require(!question.Reply.IsCompleted && f.App.IsBusy && f.App.CurrentOperation == "assistant.ask", "La question dure encore.");
            await question.AnsweredAsync();
            Require(!f.App.IsBusy && f.App.CurrentOperation == "", "Rien ne reste occupé.");
        }),
        ("Lanes: two hundred short operations at random during a question give the same state as one after the other", async () =>
        {
            async Task<(string State, List<string> Outcomes)> RunAsync(bool asking)
            {
                await using var f = await FixtureAsync(); var question = asking ? await AskAsync(f) : null;
                var random = new Random(612); var pending = new List<Task<string>>(); var outcomes = new List<string>();
                async Task SettleAsync() { outcomes.AddRange(await Task.WhenAll(pending).WaitAsync(Limit)); pending.Clear(); }
                var keys = new List<string>();
                for (var row = 0; row < f.App.Result!.Rows.Count; row++)
                    keys.Add((await f.Call("workplace.ticket.open", new { revision = f.App.Revision, rowIndex = row }).WaitAsync(Limit)).GetProperty("personal").GetProperty("key").GetString()!);
                for (var index = 0; index < 200; index++)
                {
                    var key = keys[random.Next(keys.Count)]; var row = random.Next(keys.Count); var pick = random.Next(12);
                    // The page sends the whole settings back: it has read those of the previous save.
                    if (pick == 0) await SettleAsync();
                    var settings = f.App.Settings.Copy(); settings.InterfaceZoomPercent = 75 + random.Next(75);
                    var (operation, arguments) = pick switch
                    {
                        0 => ("settings.save", (object)new { revision = f.App.Revision, settings }),
                        1 => ("app.appearance", new { theme = random.Next(2) == 0 ? "light" : "dark" }),
                        2 => ("workplace.personal.save", new { ticketKey = key, notes = "Note " + index, pinned = random.Next(2) == 0 }),
                        3 => ("workplace.personal.save", new { ticketKey = key, queued = random.Next(3) > 0 }),
                        4 => ("workplace.draft.save", new { ticketKey = key, text = "Brouillon " + index }),
                        5 => ("workplace.preferences.save", new { daySearch = "recherche " + index, dayScope = random.Next(6) }),
                        6 => ("workplace.ticket.open", new { revision = f.App.Revision, rowIndex = row }),
                        7 => ("workplace.ticket.close", new { ticketKey = key }),
                        8 => ("calendar.save", new { intervention = Visit("Visite " + index, random.Next(1, 27)) }),
                        9 => ("workplace.queue.move", new { ticketKey = key, direction = random.Next(2) == 0 ? -1 : 1 }),
                        10 => ("library.search", new { text = "badge" }),
                        _ => ("records.list", new { revision = f.App.Revision, page = 0, pageSize = 50 })
                    };
                    pending.Add(OutcomeAsync(f, operation, arguments));
                    if (pending.Count == 8) await SettleAsync();
                }
                await SettleAsync();
                if (question is not null) { Require(!question.Reply.IsCompleted, "La question dure pendant toutes ces opérations."); await question.AnsweredAsync(); }
                var planning = System.Text.RegularExpressions.Regex.Matches((await f.Call("calendar.get", Range)).GetRawText(), "Visite \\d+").Select(match => match.Value).Distinct().Order(StringComparer.Ordinal);
                return (string.Join("\n", planning) + "\n" + f.App.LaneStateFixture(), outcomes);
            }
            var alone = await RunAsync(false); var beside = await RunAsync(true);
            Require(alone.Outcomes.SequenceEqual(beside.Outcomes), "Une opération a répondu autrement pendant la question :\n" + string.Join("\n", alone.Outcomes.Zip(beside.Outcomes).Where(pair => pair.First != pair.Second)));
            Require(alone.State == beside.State, alone.State + "\n‖\n" + beside.State);
            Require(alone.Outcomes.Count(outcome => outcome.EndsWith(" ok", StringComparison.Ordinal)) > 170 && alone.State.Contains("Visite", StringComparison.Ordinal), "Le tirage exerce bien les opérations : " + string.Join(" ‖ ", alone.Outcomes.Distinct()));
        }),
        ("Lanes: what changes the observation waits for the answer, says so, and a second question waits too", async () =>
        {
            await using var f = await FixtureAsync(); var ran = false;
            f.App.RegisterSessionFixture("test.mutate", (_, _) => { ran = true; return Task.FromResult<object?>(null); });
            var question = await AskAsync(f);
            var exclusive = f.Call("test.mutate"); var second = f.Call("assistant.ask", Question("essai-2"));
            var rules = f.App.Settings.Copy(); rules.MaxRows = 1234; var revision = f.App.Revision; var kept = f.Call("settings.save", new { revision, settings = rules });
            await FastAsync(f, "session.get");
            Require(!ran && !exclusive.IsCompleted && !second.IsCompleted && !kept.IsCompleted && f.App.Revision == revision, "Rien de tout cela ne commence avant la réponse.");
            Require(f.Events.Any(item => item.Name == "operation.waiting" && Seen(item).GetProperty("operation").GetString() == "test.mutate"), "La page sait ce qui attend.");
            await question.AnsweredAsync(); await exclusive.WaitAsync(Limit); await second.WaitAsync(Limit); await kept.WaitAsync(Limit);
            Require(ran && f.App.Settings.MaxRows == 1234, "Tout aboutit ensuite, dans l’ordre d’arrivée.");
        }),
        ("Lanes: changing the profile or the source stops the question, whose answer never arrives", async () =>
        {
            foreach (var (operation, arguments) in new (string, Func<SessionFixture, object>)[]
            {
                ("profile.select", _ => new { audience = "user" }), ("sources.select", f => new { id = SessionFixture.ProfileB, revision = f.App.Revision }),
                ("settings.save", f => { var next = f.App.Settings.Copy(); next.PortalUrl = SessionFixture.SourceB; return new { revision = f.App.Revision, settings = next }; })
            })
            {
                await using var f = await FixtureAsync(); var question = await AskAsync(f); var revision = f.App.Revision;
                await f.Call(operation, arguments(f)).WaitAsync(Limit);
                await StoppedAsync(question); Require(f.App.Revision > revision, operation + " a changé de session.");
                var at = f.Events.Count; question.Release.TrySetResult(); await f.Call("session.get").WaitAsync(Limit);
                Require(!f.Events.Skip(at).Any(item => item.Name is "relais.answer.text" or "assistant.view"), "Rien de l’ancienne session n’est montré.");
            }
        }),
        ("Lanes: an answer finished just when the session changes is thrown away", async () =>
        {
            await using var f = await FixtureAsync(); using var stopped = new CancellationTokenSource();
            f.App.ReplaceSessionFixture("assistant.ask", async (_, ct) => { ct.Register(stopped.Cancel); try { await Task.Delay(Timeout.Infinite, stopped.Token); } catch (OperationCanceledException) { } return new { message = "Trop tard" }; });
            var question = f.Call("assistant.ask", Question("essai-1")); await UntilAsync(() => f.App.CurrentOperation == "assistant.ask");
            await f.Call("profile.select", new { audience = "user" }).WaitAsync(Limit); await CancelledAsync(question);
        }),
        ("Lanes: locking the session stops the question, and a new one is answered once it is open again", async () =>
        {
            await using var f = await FixtureAsync(); var question = await AskAsync(f); var waiting = f.Call("assistant.ask", Question("essai-2"));
            f.App.SessionLocked = true; await StoppedAsync(question); await CancelledAsync(waiting);
            try { await f.Call("assistant.ask", Question("essai-3")).WaitAsync(Limit); throw new InvalidOperationException("Une question est partie d’une session verrouillée."); } catch (OperationCanceledException) { }
            await FastAsync(f, "settings.get");
            f.App.SessionLocked = false; await (await AskAsync(f, "essai-4")).AnsweredAsync();
        }),
        ("Lanes: closing the application during a question and short operations ends everything", async () =>
        {
            var f = await FixtureAsync(); var question = await AskAsync(f);
            f.App.ReplaceSessionFixture("workplace.get", async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null; });
            var running = f.Call("workplace.get"); var queued = f.Call("library.get"); var exclusive = f.Call("settings.backups");
            await f.DisposeAsync().AsTask().WaitAsync(Limit);
            await CancelledAsync(running); await CancelledAsync(queued); await CancelledAsync(exclusive); await CancelledAsync(question.Reply);
        }),
        ("Lanes: Stop ends the question and what waits behind it at once", async () =>
        {
            await using var f = await FixtureAsync(); var question = await AskAsync(f);
            f.App.RegisterSessionFixture("test.mutate", (_, _) => throw new InvalidOperationException("Une opération arrêtée a commencé.")); var waiting = f.Call("test.mutate");
            var stopped = await f.Call("operations.cancel").WaitAsync(TimeSpan.FromSeconds(2));
            Require(stopped.GetProperty("count").GetInt32() == 2, stopped.GetRawText());
            await StoppedAsync(question); await CancelledAsync(waiting); Require(!f.App.IsBusy, "Plus rien ne court.");
        }),
        ("Lanes: without a question a short read ends before anything else is admitted, so the collection at startup never finds it pending", async () =>
        {
            await using var f = await FixtureAsync();
            Require(f.Call("session.get").IsCompletedSuccessfully && f.Call("workplace.get").IsCompletedSuccessfully && !f.App.IsBusy, "Une lecture de la mémoire est restée en attente.");
        }),
        ("Lanes: an operation is exclusive unless it is named", async () =>
        {
            await using var f = await FixtureAsync(); var lanes = f.App.LanesFixture();
            Require(lanes.Values.Count(lane => lane == "Question") == 6 && lanes.Values.Count(lane => lane == "Beside") is > 40 and < 80, string.Join(" ", lanes.Where(item => item.Value != "Exclusive")));
            foreach (var operation in new[] { "workplace.ticket.read", "workplace.ticket.browser", "workplace.actions.confirm", "collect.run", "records.import", "profile.select", "calendar.identity", "calendar.resource.save", "library.capture", "relais.agent.unload" })
                Require(lanes[operation] == "Exclusive", operation);
        })
    ];

    private static readonly object Range = new { from = "2026-11-01", to = "2026-12-01", timeZoneId = "Europe/Paris", scope = "all" };
    private static CalendarIntervention Visit(string title, int day) => new() { Title = title, StartLocal = $"2026-11-{day:00}T09:00", EndLocal = $"2026-11-{day:00}T10:00", TimeZoneId = "Europe/Paris" };
    private static object Question(string request) => new { question = "Le badge du gardien est refusé au portillon", requestId = request, memory = false, history = false };

    private static async Task<SessionFixture> FixtureAsync()
    {
        var f = new SessionFixture(new RelaisResponseBrowser().Service, loadResult: false); var data = SessionFixture.Data();
        f.App.LoadSessionFixture(new()
        {
            Headers = data.Headers, SourceUrl = data.SourceUrl, ExtractedAt = data.ExtractedAt, Complete = true, Provenance = data.Provenance,
            Rows = [.. Enumerable.Range(41, 6).Select(id => new[] { id.ToString(), "Observation " + id, "Nouveau", (id + 100).ToString(), "Autre interprétation" })]
        });
        await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
        return f;
    }

    private sealed record Asked(Task<JsonElement> Reply, TaskCompletionSource Release)
    {
        internal async Task AnsweredAsync()
        {
            Release.TrySetResult(); var reply = await Reply.WaitAsync(Limit);
            Require(reply.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal), reply.GetRawText());
        }
    }
    // The model writes for a minute unless the check lets it finish.
    private static async Task<Asked> AskAsync(SessionFixture f, string request = "essai-1")
    {
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.App.UseLastingAssistantFixture(async ct => { writing.TrySetResult(); await Task.WhenAny(release.Task, Task.Delay(TimeSpan.FromMinutes(1), ct)); ct.ThrowIfCancellationRequested(); return Answer; });
        var reply = f.Call("assistant.ask", Question(request)); await Task.WhenAny(writing.Task, reply).WaitAsync(Limit);
        if (reply.IsCompleted) throw new InvalidOperationException("La question s’est terminée sans écrire : " + (await reply).GetRawText());
        return new(reply, release);
    }
    private static async Task<JsonElement> FastAsync(SessionFixture f, string operation, object? arguments = null)
    {
        var clock = Stopwatch.StartNew(); var reply = await f.Call(operation, arguments).WaitAsync(Limit);
        // The first call of a handler also compiles it: on a busy machine only a repetition measures the wait.
        if (clock.ElapsedMilliseconds >= 1000 && !operation.EndsWith(".save", StringComparison.Ordinal)) { clock.Restart(); reply = await f.Call(operation, arguments).WaitAsync(Limit); }
        Console.WriteLine($"  {operation} : {clock.ElapsedMilliseconds} ms pendant la question");
        Require(clock.ElapsedMilliseconds < 1000, operation + " a attendu " + clock.ElapsedMilliseconds + " ms."); return reply;
    }
    private static async Task<string> OutcomeAsync(SessionFixture f, string operation, object arguments)
    {
        try { await f.Call(operation, arguments); return operation + " ok"; }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return operation + " " + error.Message; }
    }
    private static Task StoppedAsync(Asked question) => CancelledAsync(question.Reply);
    private static async Task CancelledAsync(Task task)
    {
        try { await task.WaitAsync(Limit); } catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Une opération devait être arrêtée.");
    }
    private static async Task UntilAsync(Func<bool> reached)
    {
        for (var clock = Stopwatch.StartNew(); !reached(); await Task.Delay(10)) Require(clock.Elapsed < Limit, "L’état attendu n’arrive pas.");
    }
    private static JsonElement Seen((string Name, object? Data) item) => JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json);
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseLastingAssistantFixture(Func<CancellationToken, Task<string>> writes) { _preferredAudience = "tech"; RelaisTestModel = (_, _, ct) => writes(ct); }
        internal void ReplaceSessionFixture(string operation, Func<JsonElement, CancellationToken, Task<object?>> handler) => _handlers[operation] = handler;
        internal Dictionary<string, string> LanesFixture() => Operations.ToDictionary(operation => operation, operation => LaneOf(operation, JsonSerializer.SerializeToElement(new { })).ToString());
        // What the short operations leave behind, without the moment at which each of them ran.
        internal string LaneStateFixture()
        {
            var document = WorkDocument(); var ids = document.Tickets.ToDictionary(ticket => ticket.Key, ticket => ticket.Id);
            return JsonSerializer.Serialize(new
            {
                tickets = document.Tickets.OrderBy(ticket => ticket.Id, StringComparer.Ordinal).Select(ticket => new { ticket.Id, ticket.Title, ticket.Notes, ticket.Pinned, ticket.QueueOrder, ticket.FollowupDraft }),
                open = document.OpenTicketKeys.Select(key => ids[key]), document.DaySearch, document.DayScope, Settings.Theme, Settings.InterfaceZoomPercent, Revision,
                saved = AppSettings.Load().InterfaceZoomPercent
            }, Json);
        }
    }
}
