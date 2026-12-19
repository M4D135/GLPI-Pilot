using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // A turn owns its evidence, including when OpenCode leaves the question to the usual path. A second question, a benchmark or
    // a background index must never inherit the previous answer's “used” badge.
    private readonly AsyncLocal<RelaisExecution?> _relaisExecution = new();
    private RelaisMeaningRun? RelaisMeaningForTurn => _relaisExecution.Value?.Meaning;
    private RelaisRankRun? RelaisRankForTurn => _relaisExecution.Value?.Rank;

    private sealed class RelaisExecution(Action<IReadOnlyDictionary<string, RelaisComponent>> changed)
    {
        private readonly object gate = new();
        private readonly Dictionary<string, RelaisComponent> components = new(StringComparer.Ordinal)
        {
            ["opencode"] = new("skipped", "OpenCode n’a pas été sollicité pour cette question."),
            ["meaning"] = new("skipped", "BGE-M3 n’a pas été sollicité pour cette question."),
            ["kbza"] = new("skipped", "KBZA n’a pas été sollicité pour cette question.")
        };
        private bool closed;
        // These are per-turn receipts, never inferred from installation badges or persisted history.
        internal HashSet<string> ModelWording { get; } = new(StringComparer.Ordinal);
        internal RelaisObservation Observed { get; } = new();
        // Bound to the current execution only. Never infer a topic from another saved conversation.
        internal string FollowUpIncident { get; set; } = "";
        internal bool AlternativeRequested { get; set; }
        // What a conversation over the kept tickets proposed before « ça n’a pas suffi ». A live one keeps it itself.
        internal string Proposed { get; set; } = "";
        internal bool PreparedIncident { get; set; }
        internal bool NeedsSymptom { get; set; }
        internal bool QuestionEmbedded { get; set; }
        internal bool KbzaConfirmed { get; set; }
        internal RelaisMeaningRun Meaning { get; } = new();
        internal RelaisRankRun Rank { get; } = new();
        internal IReadOnlyDictionary<string, RelaisComponent> Snapshot { get { lock (gate) return new Dictionary<string, RelaisComponent>(components); } }
        internal void Report(string name, RelaisComponent component)
        {
            lock (gate)
            {
                if (closed) return;
                components[name] = component;
                changed(new Dictionary<string, RelaisComponent>(components));
            }
        }
        internal IReadOnlyDictionary<string, RelaisComponent> Finish(string state = "fallback", string detail = "Le composant n’a pas terminé cette question.")
        {
            lock (gate)
            {
                foreach (var name in components.Where(pair => pair.Value.State == "working").Select(pair => pair.Key).ToArray())
                    components[name] = components[name] with { State = state, Detail = detail };
                closed = true;
                var snapshot = new Dictionary<string, RelaisComponent>(components);
                changed(snapshot);
                return snapshot;
            }
        }
    }

    private void ReportRelaisComponent(string component, string state, string detail, int? calls = null, int? ready = null, int? total = null) =>
        _relaisExecution.Value?.Report(component, new(state, detail, calls, ready, total));

    private async Task<(T Value, IReadOnlyDictionary<string, RelaisComponent> Components)> RunRelaisComponentsAsync<T>(string requestId, Func<Task<T>> ask,
        Action<IReadOnlyDictionary<string, RelaisComponent>>? finished = null, bool rerank = false)
    {
        var previous = _relaisExecution.Value;
        var execution = new RelaisExecution(components =>
        {
            if (requestId.Length > 0) Publish("relais.components", new { requestId, components });
        });
        execution.Meaning.Changed = component => execution.Report("meaning", component);
        execution.Rank.Changed = component => execution.Report("rerank", component);
        _relaisExecution.Value = execution;
        try
        {
            if (rerank) execution.Report("rerank", execution.Rank.View);
            else if (requestId.Length > 0) Publish("relais.components", new { requestId, components = execution.Snapshot });
            var value = await ask().ConfigureAwait(false);
            return (value, execution.Finish());
        }
        catch (OperationCanceledException)
        {
            execution.Finish("stopped", "Question arrêtée.");
            throw;
        }
        catch
        {
            execution.Finish("fallback", "La question a été interrompue avant la fin du composant.");
            throw;
        }
        finally { _relaisExecution.Value = previous; finished?.Invoke(execution.Snapshot); }
    }

    private async Task<object?> AskWithComponentsAsync(JsonElement args, Func<Task<object?>> ask, CancellationToken ct)
    {
        var (value, components) = await RunRelaisComponentsAsync(Text(args, "requestId", 80), async () =>
        {
            // Keep the same engines through embedding, recall, tool calls and the final reply.
            await _relaisModelPublication.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_relaisExecution.Value is { } current)
                {
                    current.Observed.CanRead = RecallRequested(args) && !Flag(args, "plain") && !args.TryGetProperty("omitMemory", out _);
                    current.Observed.CanWrite = current.Observed.CanRead && Flag(args, "history", true) && Flag(args, "learn", true);
                }
                await PrepareRelaisQuestionAsync(Text(args, "question", 128 * 1024).Trim(), ct).ConfigureAwait(false);
                return await ask().ConfigureAwait(false);
            }
            finally { _relaisModelPublication.Release(); }
        }, rerank: true).ConfigureAwait(false);
        var answer = JsonSerializer.SerializeToNode(value, RelaisJson) as JsonObject;
        if (answer is null) return value;
        answer["components"] = JsonSerializer.SerializeToNode(components, RelaisJson);
        return answer;
    }
}
