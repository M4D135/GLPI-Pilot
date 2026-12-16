using System.Text.Json;
using GlpiPilot.Core;

// The observe → decide loop, driven by scripted delegates: each scenario checks the exact calls and the stop reason.
internal static class RelaisAgentHarnessChecks
{
    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Plans are decisions or exceptions to throw, in order. Calls read "plan", "plan!" (retry with a rejection),
    // "exec <move>" with " ~" when a recoverable failure may be observed, "answer" and "answer!" (retry with the rule).
    private sealed class Script(params object[] plans)
    {
        public readonly List<string> Calls = [];
        public readonly List<RelaisPlanContext> Contexts = [];
        public readonly Queue<object> Plans = new(plans);
        public readonly Queue<RelaisAnswerAttempt> Answers = new();
        public readonly List<string> Reminders = [];
        public readonly FixedClock Clock = new();
        public Func<RelaisAgentMove, bool, RelaisAgentObservation> Run = (move, _) => new(move.Tool, 1, 1);
        public int PlanSeconds, RunSeconds;
        public RelaisAgentHarness Harness(string reasoning, int budgetSeconds = 180) => new()
        {
            Reasoning = reasoning, Clock = Clock, TimeBudget = TimeSpan.FromSeconds(budgetSeconds),
            Plan = async (context, ct) =>
            {
                await Task.Yield(); ct.ThrowIfCancellationRequested();
                Contexts.Add(context); Calls.Add(context.Rejection.Length > 0 ? "plan!" : "plan");
                Clock.Now += TimeSpan.FromSeconds(PlanSeconds);
                var next = Plans.Dequeue();
                return next is Exception error ? throw error : (RelaisAgentDecision)next;
            },
            Execute = async (move, recoverable, ct) =>
            {
                await Task.Yield();
                Calls.Add("exec " + Describe(move) + (recoverable ? " ~" : ""));
                Clock.Now += TimeSpan.FromSeconds(RunSeconds);
                return Run(move, recoverable);
            },
            Synthesize = async (reminder, ct) =>
            {
                await Task.Yield();
                Calls.Add(reminder.Length > 0 ? "answer!" : "answer"); Reminders.Add(reminder);
                return Answers.Dequeue();
            }
        };
    }

    private static string Describe(RelaisAgentMove move) => move.Tool + (move.Text.Length > 0 ? ":" + move.Text : "") + (move.TicketId.Length > 0 ? "#" + move.TicketId : "");
    private static RelaisAgentDecision M(string tool, string text = "", string ticket = "", bool final = false, string origin = "modele") =>
        new(new RelaisAgentMove(tool, Text: text, TicketId: ticket), origin, final);
    private static RelaisPlanRejection Invalid(bool retry = true) => new("La décision contient un outil ou un filtre inconnu.", retry);

    internal static async Task Run()
    {
        // Fast mode: one model move, one tool, one synthesis without a retry, failures thrown as before.
        var fast = new Script(M("search", "Imprimante"));
        fast.Answers.Enqueue(new(null, true));
        var harness = fast.Harness("fast");
        Same(await harness.RunAsync(default), RelaisStop.Done, "fast stop");
        Same(await harness.AnswerAsync(default), null, "fast answer");
        Calls(fast, "plan", "exec search:Imprimante", "answer");
        Require(harness.AnswerRetries == 0 && harness.PlanRetries == 0 && harness.Observations.Count == 1 && harness.MaxTools == 1, "Fast mode retried or ran more than one tool.");
        // A shortcut that completes the request stays a single move in every mode.
        var direct = new Script(M("read", ticket: "42", final: true, origin: "direct"));
        Same(await direct.Harness("balanced").RunAsync(default), RelaisStop.Done, "direct stop");
        Calls(direct, "plan", "exec read#42");

        // Balanced: search, read the best ticket, finish. The planner sees each structured observation.
        var journey = new Script(M("search", "Imprimante"), M("read", ticket: "7"), M("finish"))
        { Run = (move, _) => move.Tool == "search" ? new("search", 25, 180000) : new("read", 1, 1, "7", 4) };
        journey.Answers.Enqueue(new("Le diagnostic est vérifié.", false));
        harness = journey.Harness("balanced");
        Same(await harness.RunAsync(default), RelaisStop.Finish, "journey stop");
        Same(await harness.AnswerAsync(default), "Le diagnostic est vérifié.", "journey answer");
        Calls(journey, "plan", "exec search:Imprimante ~", "plan", "exec read#7 ~", "plan", "answer");
        Same(Prompt(journey.Contexts[1]), """[{"tool":"search","results":25,"total":180000}]""", "observation after search");
        Same(Prompt(journey.Contexts[2]), """[{"tool":"search","results":25,"total":180000},{"tool":"read","results":1,"total":1,"tickets":"7","sections":4}]""", "observation after read");
        Require(journey.Contexts.Select(c => c.ToolsLeft).SequenceEqual([3, 2, 1]), "The planner was not told the remaining tools.");

        // Once the time is spent, a rejected plan is not asked again: its move could not run anyway.
        var spent = new Script(M("search", "Imprimante"), Invalid(), M("finish")) { PlanSeconds = 100 };
        harness = spent.Harness("balanced");
        Same(await harness.RunAsync(default), RelaisStop.Time, "spent stop");
        Calls(spent, "plan", "exec search:Imprimante ~", "plan");
        Require(harness.PlanRetries == 0 && spent.Plans.Count == 1 && harness.Observed, "A plan was asked again after the time budget.");
        // A planner that returns nothing ends the turn at once instead of being asked forever.
        var mute = new Script(new object[] { null! });
        harness = mute.Harness("deep");
        Same(await harness.RunAsync(default), RelaisStop.InvalidPlan, "mute stop");
        Calls(mute, "plan");
        Require(harness.PlanRetries == 0 && harness.PlanError is RelaisPlanRejection { Retry: false }, "An empty decision was retried.");

        // Zero results come back as an observation and the planner rephrases.
        var zero = new Script(M("search", "Imprimantte"), M("search", "Imprimante"), M("finish"))
        { Run = (move, _) => move.Text == "Imprimantte" ? new("search", 0, 0) : new("search", 3, 3) };
        Same(await zero.Harness("balanced").RunAsync(default), RelaisStop.Finish, "zero stop");
        Calls(zero, "plan", "exec search:Imprimantte ~", "plan", "exec search:Imprimante ~", "plan");
        Same(Prompt(zero.Contexts[1]), """[{"tool":"search","results":0,"total":0}]""", "zero observation");

        // An invalid plan is asked again once, with the reason of the rejection.
        var retried = new Script(Invalid(), M("search", "Imprimante"), M("finish"));
        harness = retried.Harness("balanced");
        Same(await harness.RunAsync(default), RelaisStop.Finish, "retried stop");
        Calls(retried, "plan", "plan!", "exec search:Imprimante ~", "plan");
        Require(harness.PlanRetries == 1 && retried.Contexts[1].Rejection == "La décision contient un outil ou un filtre inconnu." && retried.Contexts[2].Rejection == "",
            "The retry did not carry the rejection, or the next turn kept it.");
        // Two invalid plans: no third request, no tool, and the caller gets the rejection.
        var twice = new Script(Invalid(), Invalid());
        harness = twice.Harness("fast");
        Same(await harness.RunAsync(default), RelaisStop.InvalidPlan, "twice stop");
        Calls(twice, "plan", "plan!");
        Require(harness.PlanError is RelaisPlanRejection && harness.PlanRetries == 1 && !harness.Observed, "Two invalid plans were not reported.");
        // After an observation, two invalid plans end the search on what was observed; an engine failure is not retried.
        var late = new Script(M("search", "Imprimante"), Invalid(), Invalid());
        harness = late.Harness("deep");
        Same(await harness.RunAsync(default), RelaisStop.InvalidPlan, "late stop");
        Calls(late, "plan", "exec search:Imprimante ~", "plan", "plan!");
        Require(harness.Observed, "The observation before the invalid plans was lost.");
        var engine = new Script(M("search", "Imprimante"), Invalid(retry: false));
        Same(await engine.Harness("balanced").RunAsync(default), RelaisStop.InvalidPlan, "engine stop");
        Calls(engine, "plan", "exec search:Imprimante ~", "plan");

        // The same move twice stops the loop before running it again; "next" may repeat.
        var loop = new Script(M("search", "Imprimante"), M("search", "Imprimante"));
        Same(await loop.Harness("deep").RunAsync(default), RelaisStop.Loop, "loop stop");
        Calls(loop, "plan", "exec search:Imprimante ~", "plan");
        var pages = new Script(M("next"), M("next"), M("finish"));
        Same(await pages.Harness("balanced").RunAsync(default), RelaisStop.Finish, "next stop");
        Calls(pages, "plan", "exec next ~", "plan", "exec next ~", "plan");

        // Step budgets: 3 tools in balanced mode, 6 in deep mode, without asking for a further move.
        var steps = new Script(M("search", "a"), M("search", "b"), M("search", "c"));
        harness = steps.Harness("balanced");
        Same(await harness.RunAsync(default), RelaisStop.Steps, "balanced budget");
        Calls(steps, "plan", "exec search:a ~", "plan", "exec search:b ~", "plan", "exec search:c ~");
        var deep = new Script([.. "abcdef".Select(c => (object)M("search", c.ToString()))]);
        Same(await deep.Harness("deep").RunAsync(default), RelaisStop.Steps, "deep budget");
        Require(deep.Calls.Count(c => c.StartsWith("exec ", StringComparison.Ordinal)) == 6 && deep.Calls.Count(c => c == "plan") == 6 && deep.Plans.Count == 0, "Deep mode did not run six tools.");

        // Time budget on the injected clock: the slow second tool ends the search, but a rejected quote still gets its one correction.
        var slow = new Script(M("search", "a"), M("search", "b"), M("search", "c")) { RunSeconds = 40 };
        slow.Answers.Enqueue(new(null, true));
        slow.Answers.Enqueue(new("Passage vérifié [S1]", false));
        harness = slow.Harness("balanced", 60);
        Same(await harness.RunAsync(default), RelaisStop.Time, "time stop");
        Same(await harness.AnswerAsync(default), "Passage vérifié [S1]", "late answer");
        Calls(slow, "plan", "exec search:a ~", "plan", "exec search:b ~", "answer", "answer!");
        Require(harness.AnswerRetries == 1, "The search budget must not suppress the one correction of a rejected citation.");
        // A slow planner uses up the time: its move is not started.
        var thinker = new Script(M("search", "a"), M("search", "b")) { PlanSeconds = 35 };
        Same(await thinker.Harness("deep", 60).RunAsync(default), RelaisStop.Time, "planner time stop");
        Calls(thinker, "plan", "exec search:a ~", "plan");

        // A recoverable failure is observed, then the planner changes its move.
        var refused = new InvalidOperationException("Ticket absent du périmètre GLPI actif.");
        RelaisAgentObservation Refuse(RelaisAgentMove move, bool recoverable) =>
            move.TicketId == "404" ? recoverable ? new("read", Error: refused.Message) { Failure = refused } : throw refused : new(move.Tool, 2, 2);
        var recovered = new Script(M("read", ticket: "404"), M("search", "Imprimante"), M("finish")) { Run = Refuse };
        harness = recovered.Harness("balanced");
        Same(await harness.RunAsync(default), RelaisStop.Finish, "recovered stop");
        Calls(recovered, "plan", "exec read#404 ~", "plan", "exec search:Imprimante ~", "plan");
        Same(Prompt(recovered.Contexts[1]), """[{"tool":"read","error":"Ticket absent du périmètre GLPI actif."}]""", "failure observation");
        Require(harness.Observed, "The search after the failure was not observed.");
        // Only failures: the turn ends on the original GLPI error.
        var onlyFailed = new Script(M("read", ticket: "404"), M("finish")) { Run = Refuse };
        Require(await Throws(() => onlyFailed.Harness("balanced").RunAsync(default)) == refused, "The original failure was not rethrown.");
        Calls(onlyFailed, "plan", "exec read#404 ~", "plan");
        // Fast mode cannot react to a failure: it is thrown at once, as before.
        var fastFailed = new Script(M("read", ticket: "404")) { Run = Refuse };
        Require(await Throws(() => fastFailed.Harness("fast").RunAsync(default)) == refused, "Fast mode turned a failure into an observation.");
        Calls(fastFailed, "plan", "exec read#404");

        // A session or scope change is not recoverable: it leaves the loop immediately.
        var changed = new InvalidOperationException("Les droits ou les entités de la session GLPI ont changé. Recommencez la conversation.");
        var scope = new Script(M("search", "Imprimante"), M("finish")) { Run = (_, _) => throw changed };
        Require(await Throws(() => scope.Harness("deep").RunAsync(default)) == changed, "A scope change did not leave the loop.");
        Calls(scope, "plan", "exec search:Imprimante ~");
        Require(scope.Plans.Count == 1, "The planner was asked again after a scope change.");

        // Cancellation during a tool or during planning is never turned into an observation or a rejection.
        using (var stop = new CancellationTokenSource())
        {
            var cancelled = new Script(M("search", "Imprimante"), M("finish")) { Run = (move, _) => { stop.Cancel(); return new(move.Tool, 1, 1); } };
            Require(await Throws(() => cancelled.Harness("balanced").RunAsync(stop.Token)) is OperationCanceledException, "A cancelled turn went on.");
            Calls(cancelled, "plan", "exec search:Imprimante ~");
        }
        var planning = new Script(new OperationCanceledException(), M("finish"));
        Require(await Throws(() => planning.Harness("balanced").RunAsync(default)) is OperationCanceledException, "A cancelled plan was retried.");
        Calls(planning, "plan");

        // A refused quote is asked again once with the rule, in balanced and deep modes.
        var quoted = new Script(M("search", "Imprimante"), M("finish"));
        quoted.Answers.Enqueue(new(null, true)); quoted.Answers.Enqueue(new("Réponse « exacte » [S2]", false));
        harness = quoted.Harness("balanced");
        await harness.RunAsync(default);
        Same(await harness.AnswerAsync(default), "Réponse « exacte » [S2]", "retried answer");
        Calls(quoted, "plan", "exec search:Imprimante ~", "plan", "answer", "answer!");
        Require(harness.AnswerRetries == 1 && quoted.Reminders.SequenceEqual(["", RelaisAgentHarness.AnswerReminder]), "The retry did not recall the quoting rule.");
        // Refused again: no third request, the caller falls back.
        var refusedTwice = new Script(M("search", "Imprimante"), M("finish"));
        refusedTwice.Answers.Enqueue(new(null, true)); refusedTwice.Answers.Enqueue(new(null, true));
        harness = refusedTwice.Harness("deep");
        await harness.RunAsync(default);
        Same(await harness.AnswerAsync(default), null, "refused answer");
        Calls(refusedTwice, "plan", "exec search:Imprimante ~", "plan", "answer", "answer!");
        Require(harness.AnswerRetries == 1 && harness.SynthesisTried, "A refused retry was asked again.");
        // An engine failure is not a refused quote: no retry.
        var silent = new Script(M("search", "Imprimante"), M("finish"));
        silent.Answers.Enqueue(new(null, false));
        harness = silent.Harness("deep");
        await harness.RunAsync(default);
        Same(await harness.AnswerAsync(default), null, "silent answer");
        Calls(silent, "plan", "exec search:Imprimante ~", "plan", "answer");

        // Clarify and workspace end the loop without a tool.
        var clarify = new Script(M("clarify", "Quel ticket ?"));
        Same(await clarify.Harness("balanced").RunAsync(default), RelaisStop.Clarify, "clarify stop");
        Calls(clarify, "plan");

        // Ticket text must not become an unchecked answer through a later clarification.
        foreach (var observation in new[] { new RelaisAgentObservation("read", 1, 1, "42", 2),
            new RelaisAgentObservation("search", 2, 2, "42", 2), new RelaisAgentObservation("read", 1, 1) })
        {
            var readThenClarify = new Script(M(observation.Tool, ticket: "42"), M("clarify", "La panne est résolue."))
            { Run = (_, _) => observation };
            harness = readThenClarify.Harness("balanced");
            Same(await harness.RunAsync(default), RelaisStop.Clarify, "clarify after ticket read");
            Same(harness.Last!.Move.Text, "", "application clarification after ticket read");
            Require(harness.Observations.Count == 1 && !harness.SynthesisTried && harness.Last!.Origin == "modele",
                "A protected clarification changed the observed evidence or invoked synthesis.");
        }
        // A later refusal cannot make an earlier ticket read disappear.
        var readThenRefused = new Script(M("read", ticket: "42"), M("read", ticket: "404"), M("clarify", "La panne est résolue."))
        { Run = (move, _) => move.TicketId == "404" ? new("read", Error: refused.Message) { Failure = refused } : new("read", 1, 1, "42", 2) };
        harness = readThenRefused.Harness("deep");
        Same(await harness.RunAsync(default), RelaisStop.Clarify, "clarify after read then refusal");
        Same(harness.Last!.Move.Text, "", "earlier read still protects clarification");
        // A prior reading path remains protected even when it retained no citation.
        foreach (var alreadyRead in new[] { true, false })
        {
            harness = new RelaisAgentHarness
            {
                Reasoning = "balanced",
                Plan = (_, _) => Task.FromResult(M("clarify", "Quelle priorité souhaitez-vous rechercher ?")),
                Execute = (_, _, _) => throw new InvalidOperationException("A clarification must not execute a tool.")
            };
            // The same checks also compile against the unchanged harness.
            typeof(RelaisAgentHarness).GetProperty("HasReadTicket", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(harness, (Func<bool>)(() => alreadyRead));
            Same(await harness.RunAsync(default), RelaisStop.Clarify, "clarify after a prior reading path");
            Same(harness.Last!.Move.Text, alreadyRead ? "" : "Quelle priorité souhaitez-vous rechercher ?", "prior reading path controls clarification");
        }
        // Before any ticket read, a question about missing criteria keeps its existing text.
        foreach (var observation in new[] { new RelaisAgentObservation("search", 0, 0),
            new RelaisAgentObservation("read", Error: refused.Message) { Failure = refused } })
        {
            var noTicket = new Script(M(observation.Tool), M("clarify", "Quel statut souhaitez-vous rechercher ?"))
            { Run = (_, _) => observation };
            harness = noTicket.Harness("balanced");
            Same(await harness.RunAsync(default), RelaisStop.Clarify, "clarify without ticket read");
            Same(harness.Last!.Move.Text, "Quel statut souhaitez-vous rechercher ?", "unchanged clarification without a read");
        }
    }

    private static string Prompt(RelaisPlanContext context) => JsonSerializer.Serialize(context.Observations.Select(o => o.Prompt()), Relaxed);
    // Same escaping as the planner prompt.
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static async Task<Exception?> Throws(Func<Task> call)
    {
        try { await call(); return null; }
        catch (Exception error) { return error; }
    }
    private static void Calls(Script script, params string[] expected) =>
        Require(script.Calls.SequenceEqual(expected), "Unexpected calls: " + string.Join(" | ", script.Calls) + " ; expected " + string.Join(" | ", expected));
    private static void Same(string? actual, string? expected, string what) =>
        Require(actual == expected, what + ": " + (actual ?? "null") + " ; expected " + (expected ?? "null"));
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
