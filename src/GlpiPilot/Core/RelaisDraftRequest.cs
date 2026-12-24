using System.Text.Encodings.Web;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>The time given to one final pass: a bound to start the engine, then the time to write, counted from the moment the model works.
/// A cold start never uses up the time to write. An infinite budget leaves the end to the person, who can stop it.</summary>
internal sealed class RelaisWritingTime : IDisposable
{
    private readonly CancellationTokenSource _source;
    private readonly TimeSpan _budget;
    internal RelaisWritingTime(TimeSpan budget, CancellationToken ct)
    {
        _budget = budget;
        _source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _source.CancelAfter(budget == Timeout.InfiniteTimeSpan ? budget : budget + RelaisDraftRequest.FinalPassStart);
    }
    internal CancellationToken Token => _source.Token;
    internal bool Over => _source.IsCancellationRequested;
    internal void At(string stage) { if (stage == RelaisHarness.Thinking) _source.CancelAfter(_budget); }
    public void Dispose() => _source.Dispose();
}

// The exact message and evidence contract sent to the final, tool-free ACP session.
// Cards retain their display positions even if the reranker changes their order.
internal sealed record RelaisDraftRequest(string Prompt, string Known, int[] Positions)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Bound the optional final pass that nobody waits for, not the discovery or the first reading.
    internal static TimeSpan? FinalPassBudgetOverride { get; set; }
    /// <summary>The engine and the component may start again before the final pass, which counts its time from their readiness.</summary>
    internal static readonly TimeSpan FinalPassStart = TimeSpan.FromMinutes(2);
    /// <summary>On a workstation without a graphics card, a slow answer is not an error: 55 seconds cut every one of them. The person who waits
    /// sees the model at work and can stop it; the length of the text stays bounded.</summary>
    internal static TimeSpan FinalPassBudget(string reasoning) => RelaisTurnFacts.WaitForModel ? Timeout.InfiniteTimeSpan
        : TimeSpan.FromSeconds(reasoning switch { "deep" => 90, "fast" => 35, _ => 55 });

    /// <summary>Leads alone confirm nothing. The host says so in the text itself, which stays with the thread and with KBZA.</summary>
    internal static string Reserved(string text, bool incident, int passages, int leads) =>
        incident && passages == 0 && leads > 0 && !RelaisHarnessText.Clarification(text) ? RelaisPrompts.LeadsOnly + "\n" + text : text;

    internal static RelaisDraftRequest Create(string question, string audience,
        IReadOnlyList<(int Position, string Text, string Problem)> passages, string[] leads, string original,
        bool live, bool incident, bool clarify, bool alternative, bool partial)
    {
        if (clarify)
        {
            // Neither personal data from nearby tickets nor a request to diagnose
            // belongs in a clarification about an unidentified symptom.
            var input = JsonSerializer.Serialize(new { question, autreSolutionDemandee = alternative }, Json);
            return new(RelaisHarnessText.FinalInstructions([], true) + "\n" + RelaisLocalModel.Sealed(input), question, []);
        }
        var positions = passages.Select(p => p.Position).ToArray();
        // An earlier answer may contain display ordinals [1], [2] unrelated to these cards.
        var narrative = incident || positions.Length > 0 ? null : RelaisVectors.Cut(original, 1800);
        var facts = JsonSerializer.Serialize(new
        {
            question, autreSolutionDemandee = alternative, resultat = narrative,
            modeDeRecherche = live ? "Session en direct, seuls les extraits ci-joints font preuve" : "Cache local uniquement",
            examenExhaustif = false, partiel = partial,
            sources = passages.Select(p => new { repere = $"({(char)('A' + p.Position - 1)})", extrait = p.Text,
                symptomeNonProbant = p.Problem.Length > 0 ? p.Problem : null }),
            pistesNonConfirmees = leads
        }, Json);
        var prompt = audience + "\n" + RelaisHarnessText.FinalInstructions(positions, false) + "\n" + RelaisLocalModel.Sealed(facts);
        // A value seen only in a lead or a symptom is not a verified parameter when verified passages exist.
        // When no verified solution exists and only ticket-exchange leads were read, allow quoting facts from those leads
        // strictly as unconfirmed observations to verify.
        var known = passages.Count > 0
            ? question + "\n" + narrative + "\n" + string.Join('\n', passages.Select(p => p.Text))
            : question + "\n" + narrative + "\n" + string.Join('\n', leads);
        return new(prompt, known, positions);
    }
}
