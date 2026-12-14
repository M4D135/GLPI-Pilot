using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlpiPilot.Core;

/// <summary>What one question goes through while the operator records a trial: what was understood, where it was searched, what was found,
/// accepted or refused, and what the model read and wrote. Outside a recording nothing is noted, and a journal never stops an answer.</summary>
internal sealed class RelaisJournal
{
    internal const int TextCharacters = 6000, Listed = 60, MaximumSteps = 400;
    // It flows with the asynchronous calls of one question only, as the observer of the test bench does.
    private static readonly AsyncLocal<RelaisJournal?> Flow = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<JsonObject> _steps = [];
    private (double? Gap, bool Thought) _last;
    internal int Omitted { get; private set; }
    internal long ElapsedMs => _clock.ElapsedMilliseconds;
    internal static bool On => Flow.Value is not null;

    /// <summary>What runs from here on is noted in this journal; null leaves it silent.</summary>
    internal static IDisposable Use(RelaisJournal? journal)
    {
        var previous = Flow.Value;
        Flow.Value = journal;
        return new Scope(() => Flow.Value = previous);
    }
    private sealed class Scope(Action restore) : IDisposable { public void Dispose() => restore(); }

    /// <summary>Notes a step of the question in progress. The data is only built while a journal is kept.</summary>
    internal static void Note(string step, Func<object> data)
    {
        if (Flow.Value is not { } journal) return;
        JsonObject? line = null;
        try
        {
            line = new() { ["ms"] = journal.ElapsedMs, ["etape"] = step };
            if (JsonSerializer.SerializeToNode(data(), RelaisBench.Compact) is JsonObject told)
                foreach (var (name, value) in told.ToList()) { told.Remove(name); line[name] = value; }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { line = null; }
        lock (journal._steps)
            if (line is null || journal._steps.Count >= MaximumSteps) journal.Omitted++; else journal._steps.Add(line);
    }

    internal JsonArray Steps() { lock (_steps) return new([.. _steps.Select(step => step.DeepClone())]); }
    internal static string Cut(string? text) => RelaisVectors.Cut(text ?? "", TextCharacters);

    /// <summary>What the model says of one ticket found, and by how much: the engine has just measured it.</summary>
    internal static void Judged(string key, string title, bool again, bool said)
    {
        var (gap, thought) = Flow.Value?._last ?? default;
        Note("avis", () => new { cle = key, titre = title, relu = again, dit = said ? "oui" : "non", ecart = gap, reflechi = thought });
    }

    /// <summary>The same model, with what it reads and what it writes noted.</summary>
    internal static RelaisWriter Heard(RelaisWriter write) => async (writing, text, ct, written) =>
    {
        if (!On) return await write(writing, text, ct, written).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        try
        {
            var said = await write(writing, text, ct, written).ConfigureAwait(false);
            Note("modele", () => new { consigne = Named(writing), texte = Cut(text), reponse = Cut(said), duree = clock.ElapsedMilliseconds });
            return said;
        }
        catch (Exception error)
        {
            Note("modele", () => new { consigne = Named(writing), texte = Cut(text), erreur = error.GetType().Name, duree = clock.ElapsedMilliseconds });
            throw;
        }
    };
    private static string Named(RelaisWriting writing) => RelaisPrompts.IsUnderstanding(writing) ? "lecture" : writing == RelaisPrompts.SameTicket ? "relance"
        : writing == RelaisPrompts.SameProblem ? "avis" : writing == RelaisPrompts.SameProblemAgain ? "avis-relu"
        : writing == RelaisPrompts.Talk ? "conversation" : writing == RelaisPrompts.General ? "conseil" : "redaction";

    /// <summary>One run of the engine, in figures.</summary>
    internal static void Measured(RelaisGenerationMeasure measure)
    {
        if (Flow.Value is { } journal) journal._last = (measure.Preference, measure.ThoughtTokens > 0);
        Note("moteur", () => new
        {
            ou = measure.BackendUnconfirmed ? "non confirmé" : measure.Cuda ? "cuda" : measure.Graphics ? "puce" : "processeur", lus = measure.PromptTokens, ecrits = measure.GeneratedTokens,
            reutilises = measure.ReusedTokens, penses = measure.ThoughtTokens, penseeCoupee = measure.ThoughtCut, ecart = measure.Preference, duree = Math.Round(measure.TotalMs), charge = measure.Loaded
        });
    }

    /// <summary>What was read of the message.</summary>
    internal static void Understood(RelaisReading reading, string message) => Note("lecture", () => new
        { genre = reading.Kind, recherche = reading.Search, sujet = reading.Subject, dossier = reading.Ticket, echec = reading.Failed, redite = reading.Retold, mots = reading.Words(message) });

    /// <summary>What the words of the message settled, where no model read it.</summary>
    internal static void Settled(string kind, string searched = "") => Note("lecture", () => new
    {
        genre = kind switch
        {
            RelaisMessage.Search => RelaisReading.Question, RelaisMessage.Social => RelaisReading.Talk, RelaisMessage.FollowUp => RelaisReading.FollowUp, RelaisMessage.Describe => RelaisReading.Vague, _ => kind
        },
        recherche = searched
    });
}
