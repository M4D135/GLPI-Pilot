using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// What the assistant prepares between two questions: the vectors of the solved tickets, and its constant instructions read in advance.
// A question stops both at once. Neither runs for a simulation, nor while the session is locked.
public sealed partial class PilotApplication
{
    private static readonly TimeSpan RelaisIndexDelay = TimeSpan.FromSeconds(20);
    private readonly object _relaisBackground = new();
    private RelaisVectorIndex? _relaisIndex;
    private CancellationTokenSource? _relaisWarming;

    private static bool RelaisMeaningInstalled => RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Meaning) is not null;
    private object RelaisMeaningState() => new { ready = _relaisIndex?.Ready ?? 0, total = _relaisIndex?.Total ?? 0, working = _relaisIndex?.Working ?? false };

    private void RegisterRelaisMeaningOperations()
    {
        // The Assistant page opens: its first answer should not wait for what never changes.
        Register("relais.warm", (args, _) =>
        {
            if (Flag(args, "useModel", true))
            {
                // The engine that will answer is the one that starts.
                var id = RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory);
                if (Text(args, "reasoning", 16) == "deep" && OperatorView().Active != "user" && RelaisHarnessReady(id)) WarmRelaisHarness(id);
                else WarmRelais();
            }
            WakeRelaisIndex();
            return Task.FromResult<object?>(null);
        });
        if (!IsSimulationInstance) _ = Task.Run(async () =>
        {
            try { await Task.Delay(RelaisIndexDelay, _lifetime.Token).ConfigureAwait(false); WakeRelaisIndex(); }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
        });
    }

    private void WakeRelaisIndex()
    {
        if (_disposed || IsSimulationInstance || SessionLocked || !RelaisMeaningInstalled || !File.Exists(LibrarySettings.DatabasePath)) return;
        RelaisVectorIndex index;
        lock (_relaisBackground)
        {
            if (_relaisIndex is null)
            {
                _relaisIndex = new(() => TicketLibrary, (texts, ct) => SessionLocked ? Task.FromResult<byte[][]?>(null)
                    : RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, ct, background: true));
                _relaisIndex.Changed += () => Publish("relais.vectors.progress", RelaisMeaningState());
            }
            index = _relaisIndex;
        }
        index.Wake();
    }

    // The instructions that read a message come first and are always worth finishing: a question needs them. It stops the others.
    private void WarmRelais()
    {
        var model = RelaisModel();
        if (_disposed || IsSimulationInstance || SessionLocked || !model.Installed) return;
        CancellationTokenSource warming;
        lock (_relaisBackground)
        {
            if (_relaisWarming is not null) return;
            _relaisWarming = warming = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var head in model.Quotes ? RelaisPrompts.Heads.Take(2) : RelaisPrompts.Heads)
                {
                    if (SessionLocked) break;
                    await model.WarmAsync(head, head == RelaisPrompts.Heads[0] ? _lifetime.Token : warming.Token).ConfigureAwait(false);
                }
            }
            // Only a head start: the question itself says what fails.
            catch (Exception) { }
            finally { lock (_relaisBackground) { _relaisWarming = null; warming.Dispose(); } }
        });
    }

    /// <summary>Nothing runs in the background until the returned object is disposed.</summary>
    private IDisposable? QuietRelais()
    {
        RelaisVectorIndex? index;
        lock (_relaisBackground) { _relaisWarming?.Cancel(); index = _relaisIndex; }
        return index?.Pause();
    }

    // The runtime checks replace the search by meaning; a scripted model never uses the weights of the pack.
    private Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? RelaisTestVectors { get; set; }
    private Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? RelaisMeaningVectors =>
        RelaisTestVectors ?? (IsSimulationInstance || RelaisTestModel is not null ? null
            : (texts, ct) => RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, ct));

    // What every question brings from the page: the last exchange of its conversation, and where to show the text.
    private RelaisTalk RelaisTalkOf(JsonElement args, string where, RelaisLocalModel model, RelaisWriter? write)
    {
        var requestId = Text(args, "requestId", 80);
        var talk = new RelaisTalk(RelaisThreadOf(args))
        {
            // A scripted model is not one of the catalog.
            Quotes = RelaisTestModel is null ? model.Quotes : RelaisTestQuotes, Where = where, Write = write, Written = requestId.Length == 0 ? null : text => Publish("relais.answer.text", new { requestId, text }),
            Vectors = RelaisMeaningVectors, Recall = _relaisRecall.Value,
            Sheets = Flag(args, "sheets", true) ? RelaisSheets.All : []
        };
        if (_relaisProbe is { } probe) probe.Figures = talk.Figures;
        return talk;
    }

    private static RelaisThread? RelaisThreadOf(JsonElement args)
    {
        if (!args.TryGetProperty("thread", out var thread) || thread.ValueKind != JsonValueKind.Object) return null;
        List<string> Keys(string name) => thread.TryGetProperty(name, out var keys) && keys.ValueKind == JsonValueKind.Array
            ? keys.EnumerateArray().Take(RelaisThread.Keys).Where(key => key.ValueKind == JsonValueKind.String).Select(key => key.GetString()!).Where(key => key.Length is > 0 and <= 200).ToList() : [];
        return new(Text(thread, "subject", RelaisThread.SubjectCharacters), Text(thread, "question", RelaisThread.QuestionCharacters), Text(thread, "answer", RelaisThread.AnswerCharacters), Keys("cited"), Keys("said"))
            { Root = Text(thread, "root", RelaisThread.QuestionCharacters) };
    }
}
