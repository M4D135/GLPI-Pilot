using System.Runtime.ExceptionServices;

namespace GlpiPilot.Core;

// One decided move. Origin says who chose it ("modele", "direct", "assistance"); a final move ends the loop once executed.
internal sealed record RelaisAgentDecision(RelaisAgentMove Move, string Origin = "modele", bool Final = false);

// What the planner learns from one tool: counts only, never the GLPI texts, so the prompt stays bounded.
internal sealed record RelaisAgentObservation(string Tool, int Results = 0, int Total = 0, string Tickets = "", int Sections = 0, string Error = "")
{
    // The original failure, rethrown when the turn ends without anything observed.
    public Exception? Failure { get; init; }
    public bool Failed => Error.Length > 0;
    internal object Prompt() => Failed ? new { tool = Tool, error = Error.Length <= 200 ? Error : Error[..200] }
        : Tickets.Length > 0 ? new { tool = Tool, results = Results, total = Total, tickets = Tickets, sections = Sections }
        : new { tool = Tool, results = Results, total = Total };
}

// The planner's view of the turn so far. Rejection is the reason the previous answer was refused, for its single retry.
internal sealed record RelaisPlanContext(int Turn, IReadOnlyList<RelaisAgentObservation> Observations, int ToolsLeft, string Rejection);

// Synthesis outcome. Rejected marks an answer that failed verification and may be asked once more.
internal sealed record RelaisAnswerAttempt(string? Answer, bool Rejected);

// Thrown by a planner whose output cannot be used. Retry is false when asking again cannot help (engine failure, timeout).
internal sealed class RelaisPlanRejection(string message, bool retry, Exception? inner = null) : Exception(message, inner)
{
    public bool Retry { get; } = retry;
}

// The GLPI scope or module of the conversation is no longer the one observed: never a recoverable refusal.
internal sealed class RelaisScopeChangedException(string message) : InvalidOperationException(message);

internal static class RelaisStop
{
    internal const string Finish = "finish", Clarify = "clarify", Workspace = "workspace", Done = "done",
        Steps = "steps", Time = "time", Loop = "loop", InvalidPlan = "invalid-plan";
}

// Observe → decide loop of the Relais agent. It knows nothing of GLPI or the browser: it only enforces the
// budgets, the stop reasons and the single retries. Every effect goes through the delegates.
internal sealed class RelaisAgentHarness
{
    internal const string AnswerReminder = "Ta réponse précédente a été refusée : quote doit être un passage recopié mot pour mot, caractère pour caractère, dans le text de la source indiquée par source. Recopie un passage exact ou rends les champs vides.";
    internal string AlternativeCode { get; init; } = "";
    private bool _varied;
    internal required string Reasoning { get; init; }
    internal required Func<RelaisPlanContext, CancellationToken, Task<RelaisAgentDecision>> Plan { get; init; }
    // The flag tells whether a recoverable failure may come back as an observation; otherwise it must throw.
    internal required Func<RelaisAgentMove, bool, CancellationToken, Task<RelaisAgentObservation>> Execute { get; init; }
    // Ticket sources read before the loop or inside another tool.
    internal Func<bool>? HasReadTicket { get; init; }
    // The argument is empty on the first request, the rule reminder on the retry.
    internal Func<string, CancellationToken, Task<RelaisAnswerAttempt>>? Synthesize { get; init; }
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    internal TimeSpan TimeBudget { get; init; } = TimeSpan.FromSeconds(180);
    internal int MaxTools => Reasoning switch { "fast" => 1, "deep" => 6, _ => 3 };

    internal List<RelaisAgentDecision> Decisions { get; } = [];
    internal List<RelaisAgentObservation> Observations { get; } = [];
    internal string StopReason { get; private set; } = "";
    internal int PlanRetries { get; private set; }
    internal int AnswerRetries { get; private set; }
    internal Exception? PlanError { get; private set; }
    internal bool SynthesisTried { get; private set; }
    internal string? Answer { get; private set; }
    internal bool Observed => Observations.Any(o => !o.Failed);
    internal RelaisAgentDecision? Last => Decisions.Count > 0 ? Decisions[^1] : null;

    private DateTimeOffset _started;
    private bool TimeUp => !RelaisTurnFacts.WaitForModel && Clock.GetUtcNow() - _started >= TimeBudget;

    internal async Task<string> RunAsync(CancellationToken ct)
    {
        _started = Clock.GetUtcNow();
        if (TimeBudget <= TimeSpan.Zero) return StopReason = RelaisStop.Time;
        var seen = new HashSet<RelaisAgentMove>();
        using var search = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (RelaisTurnFacts.Current is { Interactive: false } timing) search.CancelAfter(timing.Exploration);
        try { StopReason = await LoopAsync(seen, search.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && search.IsCancellationRequested)
        {
            if (RelaisTurnFacts.Current is { } current) current.Incomplete = true;
            return StopReason = RelaisStop.Time;
        }
        // Nothing but recoverable failures: the operator gets the GLPI cause, as with a single move.
        if (StopReason is not (RelaisStop.Clarify or RelaisStop.Workspace) && Observations.Count > 0 && !Observed && Observations[^1].Failure is { } failure)
            ExceptionDispatchInfo.Throw(failure);
        return StopReason;
    }

    private async Task<string> LoopAsync(HashSet<RelaisAgentMove> seen, CancellationToken ct)
    {
        for (var turn = 0; ; turn++)
        {
            ct.ThrowIfCancellationRequested();
            RelaisAgentDecision? decision = null; var rejection = "";
            for (var attempt = 0; decision is null; attempt++)
            {
                // A planner that returns nothing would otherwise be asked forever: it counts as a plan that cannot be retried.
                try { decision = await Plan(new(turn, Observations.ToArray(), MaxTools - Observations.Count, rejection), ct) ?? throw new RelaisPlanRejection("Décision vide.", retry: false); }
                catch (RelaisPlanRejection error)
                {
                    if (!error.Retry || attempt > 0) { PlanError = error; return RelaisStop.InvalidPlan; }
                    // The time is spent: asking again would start a generation whose move could not run.
                    if (Observations.Count > 0 && TimeUp) return RelaisStop.Time;
                    PlanRetries++; rejection = error.Message;
                }
            }
            var move = decision.Move;
            // A ticket cannot supply an unverified answer through the planner's clarification.
            if (move.Tool == RelaisStop.Clarify && (HasReadTicket?.Invoke() == true || Observations.Any(o =>
                o.Tickets.Length > 0 || !o.Failed && o.Tool == "read" && o.Results > 0)))
            {
                move = move with { Text = "" };
                decision = decision with { Move = move };
            }
            Decisions.Add(decision);
            if (move.Tool is RelaisStop.Workspace or RelaisStop.Clarify or RelaisStop.Finish) return move.Tool;
            if (!seen.Add(move) && move.Tool != "next")
            {
                if (_varied || move.Tool != "search" || move.TicketId.Length > 0 || move.Text.Length == 0 ||
                    AlternativeCode.Length == 0 || move.Text.Equals(AlternativeCode, StringComparison.OrdinalIgnoreCase)) return RelaisStop.Loop;
                var alternate = move with { Text = AlternativeCode };
                if (!seen.Add(alternate)) return RelaisStop.Loop;
                _varied = true;
                move = alternate;
                Decisions[^1] = decision with { Move = move, Final = true };
                decision = Decisions[^1];
            }
            // A slow planner may use up the time on its own: what was observed is kept, nothing new starts.
            if (Observations.Count > 0 && TimeUp) return RelaisStop.Time;
            var single = decision.Final || Reasoning == "fast";
            // A failure is worth observing if the planner can still react, or if earlier evidence remains to answer from.
            var recoverable = !single && (Observed || Observations.Count + 1 < MaxTools && !TimeUp);
            Observations.Add(await Execute(move, recoverable, ct));
            if (single) return RelaisStop.Done;
            if (Observations.Count >= MaxTools) return RelaisStop.Steps;
            if (TimeUp) return RelaisStop.Time;
        }
    }

    // One verified answer, asked again once with the rule when its quote is refused (balanced and deep only).
    internal async Task<string?> AnswerAsync(CancellationToken ct)
    {
        var synthesize = Synthesize ?? throw new InvalidOperationException("Aucune synthèse n’est configurée.");
        SynthesisTried = true;
        var attempt = await synthesize("", ct);
        // The tool budget limits exploration. Final verification keeps its one correction, with the original
        // per-generation deadline and caller cancellation. This never launches another search.
        if (attempt.Answer is null && attempt.Rejected && Reasoning != "fast")
        {
            ct.ThrowIfCancellationRequested();
            AnswerRetries++;
            attempt = await synthesize(AnswerReminder, ct);
        }
        return Answer = attempt.Answer;
    }
}
