using System.IO;
using System.Text.Json;
using GlpiPilot.Assistant;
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
    private object RelaisMeaningState()
    {
        var option = RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory);
        var index = _relaisIndex;
        int ready = index?.Ready ?? 0, total = index?.Total ?? 0;
        bool working = index?.Working ?? false, paused = RelaisSleeping || SessionLocked || (index?.Paused ?? false);
        var state = !option.Installed ? "absent" : !option.EngineInstalled ? "unavailable" : paused ? "paused"
            : working ? "indexing" : index?.Problem is "failed" or "unavailable" ? index.Problem
            : index?.Observed != true ? "preparing" : ready < total ? "partial" : "ready";
        var detail = state switch
        {
            "absent" => "Installez BGE pour retrouver les mêmes problèmes formulés avec d’autres mots.",
            "unavailable" when !option.EngineInstalled => "Le moteur local est absent. Extrayez tout le ZIP en gardant le dossier wad à côté de GLPI-Pilot.exe.",
            "unavailable" when ready == total && total > 0 => "Les tickets résolus sont prêts. BGE n’a pas pu terminer l’indexation des autres contenus. Les vecteurs déjà calculés sont conservés.",
            "unavailable" => "Le moteur BGE n’a pas pu préparer l’index. La recherche continue par les mots ; les vecteurs déjà préparés restent conservés.",
            "paused" when RelaisSleeping => "Moteurs déchargés. Les vecteurs restent sur le disque jusqu’à la reprise.",
            "paused" when index?.PausedForPack == true => "BGE est en pause pendant la mise à jour des modèles. L’indexation reprendra automatiquement.",
            "paused" => "La préparation BGE est en pause pendant la question ou le verrouillage de la session ; elle reprend ensuite.",
            "indexing" when ready == total && total > 0 => "BGE prépare les autres contenus en arrière-plan. Les tickets résolus sont déjà utilisables.",
            "indexing" => "BGE prépare les tickets résolus de ce poste en arrière-plan. Les tickets déjà prêts sont utilisables immédiatement.",
            "preparing" => "BGE est installé. La préparation des tickets résolus démarrera en arrière-plan.",
            "partial" => "Une partie des tickets résolus est prête pour BGE. La recherche utilise ce qui est prêt et complète avec les mots.",
            "failed" => "La préparation BGE s’est interrompue. Elle sera réessayée à la prochaine ouverture de l’assistant ; les tickets déjà prêts restent conservés.",
            _ => total == 0 ? "Aucun ticket résolu à préparer sur ce poste. BGE peut comparer les fiches intégrées qui sont prêtes."
                : "Les tickets résolus de ce poste sont prêts pour la recherche par le sens."
        };
        return new { ready, total, working, paused, state, detail, installed = option.Installed, engineInstalled = option.EngineInstalled };
    }

    private void RegisterRelaisMeaningOperations()
    {
        // The Assistant page opens: its first answer should not wait for what never changes.
        Register("relais.warm", (args, _) =>
        {
            if (RelaisSleeping) return Task.FromResult<object?>(null);
            using var policy = RelaisChatPolicy.Use(CurrentRelaisChat());
            using var generation = RelaisGenerationSettings.Use(RelaisGenerationOf(args), RelaisReasoningOf(args));
            if (Flag(args, "useModel", true) && !RelaisDocumentsPreparing)
            {
                // The engine that will answer is the one that starts. The assistant of version 6 never writes through OpenCode: its model is
                // loaded and its instructions read before the first question, which otherwise pays for both.
                var id = RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory);
                if (Flag(args, "assistant")) WarmRelais([AssistantPrompts.Of(Access.Of(OperatorView().Active, Text(args, "mode", 16)), AssistantPrompts.Service(RelaisChatPolicy.Current), 1)]);
                else if (RelaisHarnessReady(id)) WarmRelaisHarness(id);
                else if (!OpenCodeControlsChat) WarmRelais(null);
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
        if (RelaisSleeping || IsSimulationInstance || SessionLocked || !File.Exists(LibrarySettings.DatabasePath)) return;
        FillRelaisWords();
        if (RelaisMeaningInstalled) RelaisIndexForWork().Wake();
    }

    // The search by words needs no engine: its rows are prepared on every computer. A question goes first.
    private Task _relaisWords = Task.CompletedTask;
    private void FillRelaisWords()
    {
        lock (_relaisBackground)
        {
            if (!_relaisWords.IsCompleted) return;
            var stop = RelaisBackgroundToken;
            _relaisWords = Task.Run(async () =>
            {
                try
                {
                    do await Task.Delay(RelaisIndexForWork().Paused ? 500 : 20, stop).ConfigureAwait(false);
                    while (!SessionLocked && (RelaisIndexForWork().Paused || await TicketLibrary.FillWordsAsync(stop).ConfigureAwait(false)));
                    // The first question of the day does not wait for the closing habits of a large library either.
                    if (!SessionLocked && await AssistantInstallationAsync(stop).ConfigureAwait(false) is { Length: > 0 } installation) await TicketLibrary.RelaisClosuresAsync(installation, stop).ConfigureAwait(false);
                }
                // The next wake goes on from the tickets still waiting.
                catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException) { }
            });
        }
    }

    // Creating the holder does no I/O. A first question must be able to pause it before the delayed first wake creates any work.
    private RelaisVectorIndex RelaisIndexForWork()
    {
        lock (_relaisBackground)
        {
            if (_relaisIndex is null)
            {
                _relaisIndex = new(() => TicketLibrary, (texts, ct) => SessionLocked ? Task.FromResult<byte[][]?>(null)
                    : RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, ct, background: true))
                    { Sheets = () => RelaisSheets.All.Where(sheet => RelaisShippedVectors.Of(sheet.VectorText) is null).ToArray() };
                _relaisIndex.Changed += () => Publish("relais.vectors.progress", RelaisMeaningState());
            }
            return _relaisIndex;
        }
    }

    // The instructions that read a message come first and are always worth finishing: a question needs them. It stops the others.
    private void WarmRelais(IReadOnlyList<RelaisWriting>? heads)
    {
        var model = RelaisModel();
        if (RelaisSleeping || IsSimulationInstance || SessionLocked || RelaisDocumentsPreparing || !model.Installed) return;
        var background = RelaisBackgroundToken;
        CancellationTokenSource warming;
        lock (_relaisBackground)
        {
            if (_relaisWarming is not null) return;
            _relaisWarming = warming = CancellationTokenSource.CreateLinkedTokenSource(background);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var head in heads ?? RelaisPrompts.Heads(model.Reads, model.Quotes))
                {
                    if (SessionLocked) break;
                    await model.WarmAsync(head, heads is not null || head == RelaisPrompts.Understand ? background : warming.Token).ConfigureAwait(false);
                }
            }
            // Only a head start: the question itself says what fails.
            catch (Exception) { }
            finally { lock (_relaisBackground) { _relaisWarming = null; warming.Dispose(); } }
        });
    }

    // Independent of the application queue: a long GLPI collection must not block
    // activation. A question holds this gate through its last OpenCode invocation.
    private readonly SemaphoreSlim _relaisModelPublication = new(1, 1);

    private Task InstallRelaisWeightsAsync(string root, string id, CancellationToken ct, IProgress<long> progress) =>
        RelaisModelCatalog.InstallAsync(root, id, ct, progress, async replace =>
        {
            var select = id is not (RelaisModelCatalog.MeaningId or RelaisModelCatalog.RankingId);
            if (replace is null && !select) return;
            await _relaisModelPublication.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (replace is null && RelaisModelCatalog.SelectedId(root) == id)
                {
                    RelaisModelCatalog.Select(root, id);
                    return;
                }
                // Lock order is always publication, then inference. This also drains
                // background vectors and releases any model mapped by the old server.
                using var paused = QuietRelais(forPack: true);
                await RelaisLocalModel.ChangeRuntimeAsync(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    replace?.Invoke();
                    if (select) RelaisModelCatalog.Select(root, id);
                }, ct).ConfigureAwait(false);
            }
            finally { _relaisModelPublication.Release(); }
        });

    /// <summary>Nothing runs in the background until the returned object is disposed.</summary>
    private IDisposable QuietRelais(bool forPack = false)
    {
        lock (_relaisBackground)
        {
            _relaisWarming?.Cancel();
            return QuietStudy(QuietRelaisDocuments(RelaisIndexForWork().Pause(forPack)));
        }
    }

    // The runtime checks replace the search by meaning; a scripted model never uses the weights of the pack.
    private Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? RelaisTestVectors { get; set; }
    private Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? RelaisMeaningVectors =>
        RelaisTestVectors ?? (IsSimulationInstance || RelaisTestModel is not null ? null
            : async (texts, ct) =>
            {
                if (SessionLocked || RelaisTurnFacts.Exhausted) return null;
                var made = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, texts, ct).ConfigureAwait(false);
                return made is not null && made.All(vector => vector is { Length: 1024 }) ? made : null;
            });

    // Prepare the original question even when a deterministic answer or a tool bypasses
    // normal retrieval. Exact repeats (including a KBZA call) reuse this turn's vector.
    private async Task PrepareRelaisQuestionAsync(string question, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SessionLocked) throw new InvalidOperationException("La session est verrouillée.");
        if (_relaisExecution.Value is not { } run) return;
        run.QuestionEmbedded = false;
        if (string.IsNullOrWhiteSpace(question)) return;
        var meaning = run.Meaning;
        var revision = Revision;
        var input = RelaisVectors.Cut(question);
        using var quiet = QuietRelais();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!RelaisTurnFacts.WaitForModel)
        {
            var remaining = RelaisTurnFacts.Current?.Exploration ?? RelaisAnswerRankLimit;
            if (remaining <= TimeSpan.Zero)
            {
                meaning.Unavailable("Le délai de préparation de la question est épuisé.");
                return;
            }
            limit.CancelAfter(remaining < RelaisAnswerRankLimit ? remaining : RelaisAnswerRankLimit);
        }
        byte[]? vector;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var talk = new RelaisTalk() { Vectors = RelaisMeaningVectors, Meaning = meaning };
            vector = await RelaisAnswer.VectorAsync(talk, input, limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            vector = null;
            meaning.Unavailable("BGE a atteint le délai de préparation de la question.", pending: true);
        }
        RelaisJournal.Note("bge", () => new { duree = watch.ElapsedMilliseconds, pret = vector is { Length: 1024 } });
        ct.ThrowIfCancellationRequested();
        if (SessionLocked || revision != Revision || !ReferenceEquals(_relaisExecution.Value, run))
            throw new InvalidOperationException("La session a changé pendant la préparation de la question.");
        if (vector is null) return;
        if (vector.Length != 1024 || vector.All(value => value == 0))
        {
            meaning.Unavailable("Le vecteur BGE de la question est incomplet ou vide.");
            return;
        }
        // Only this question's validated vector satisfies the generation prerequisite.
        // Later embeddings of sources or memory cannot set this flag.
        meaning.RememberQuestion(input, vector);
        run.QuestionEmbedded = true;
    }

    private static Task<T[]> RankRelaisCandidatesAsync<T>(RelaisTalk talk, string question, T[] candidates,
        Func<T, string> text, CancellationToken ct, Func<T, bool>? pinned = null) =>
        RelaisRankRun.OrderAsync(talk.Rank, question, candidates, text, ct, pinned);

    // What every question brings from the page: the last exchange of its conversation, and where to show the text.
    private RelaisTalk RelaisTalkOf(JsonElement args, string where, RelaisLocalModel model, RelaisWriter? write)
    {
        var requestId = Text(args, "requestId", 80);
        var talk = new RelaisTalk(RelaisThreadOf(args))
        {
            // A scripted model is not one of the catalog.
            Quotes = RelaisTestModel is null ? model.Quotes : RelaisTestQuotes, Reads = RelaisTestModel is not null || model.Reads, Where = where, Write = write, Written = requestId.Length == 0 ? null : text => Publish("relais.answer.text", new { requestId, text }),
            Early = requestId.Length == 0 ? null : text => Publish("relais.answer.early", new { requestId, text, quoted = true }), Search = Flag(args, "search"),
            Vectors = RelaisMeaningVectors, Meaning = RelaisMeaningForTurn ?? new(), Recall = _relaisRecall.Value,
            Sheets = Flag(args, "sheets", true) ? RelaisSheets.All : [], Documents = RelaisDocumentsForTalk(args, where), Conversations = RelaisTurnFacts.Current?.Measuring == true ? null : KbzaArchive(args, where),
            // Interactive questions always use the ranker. Only controlled measurements can opt out.
            Rank = RelaisRankerOf(RelaisTurnFacts.Current?.Measuring != true || Flag(args, "rerank"))
        };
        if (_relaisProbe is { } probe) probe.Figures = talk.Figures;
        return talk;
    }

    private RelaisThread? RelaisThreadOf(JsonElement args)
    {
        var history = _relaisHistoryThread.Value;
        if (!args.TryGetProperty("thread", out var thread) || thread.ValueKind != JsonValueKind.Object) return history;
        List<string> Keys(string name, JsonElement? holder = null) => (holder ?? thread).TryGetProperty(name, out var keys) && keys.ValueKind == JsonValueKind.Array
            ? keys.EnumerateArray().Take(RelaisThread.Keys).Where(key => key.ValueKind == JsonValueKind.String).Select(key => key.GetString()!).Where(key => key.Length is > 0 and <= 200).ToList() : [];
        static List<RelaisStep> Steps(JsonElement holder) => holder.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array
            ? steps.EnumerateArray().Take(RelaisProblem.StepsKept).Where(step => step.ValueKind == JsonValueKind.Object).Select(step => new RelaisStep(Text(step, "key", RelaisStep.KeyCharacters), Text(step, "text", RelaisStep.TextCharacters))).ToList() : [];
        var read = new RelaisThread(Text(thread, "subject", RelaisThread.SubjectCharacters), Text(thread, "question", RelaisThread.QuestionCharacters), Text(thread, "answer", RelaisThread.AnswerCharacters), Keys("cited"), Keys("said"))
        {
            Root = Text(thread, "root", RelaisThread.QuestionCharacters), Shown = RelaisThread.ShownKeys(Keys("shown")),
            Problem = thread.TryGetProperty("problem", out var problem) && problem.ValueKind == JsonValueKind.Object
                ? new(Text(problem, "told", RelaisProblem.ToldCharacters), Text(problem, "asked", RelaisProblem.AskedCharacters), Keys("offered", problem), Keys("tried", problem))
                    { Ticket = HeldTicket(problem), Steps = Steps(problem), Published = problem.TryGetProperty("published", out var published) && published.ValueKind != JsonValueKind.Null ? Flag(problem, "published") : null } : null
        };
        // The history gives the words back. Only the page knows what this conversation proposed. When the history no longer holds that exchange,
        // its last one says nothing of the problem: « merci », or a mail to copy, came after it.
        return history is null || read.Problem is not null && !SameExchange(history.Question, read.Question) ? read
            : SameExchange(history.Question, read.Question) ? history with { Problem = read.Problem } : history;
    }
    private static bool SameExchange(string kept, string shown)
    {
        var length = Math.Min(60, Math.Min(kept.Length, shown.Length));
        return length > 0 && string.CompareOrdinal(kept, 0, shown, 0, length) == 0;
    }
}
