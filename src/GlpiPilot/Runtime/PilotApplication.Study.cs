using System.IO;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// The study of the solved tickets: when it works, what it is given to work with, and what the page « Savoir » asks of it. It shares the one switch of the
// other background work: a question, a change of model or an unloading of the engines stops it, and it goes on from where it was.
public sealed partial class PilotApplication
{
    private const int StudyLook = 250;
    // What failed at rest, a busy database most often, is tried again later, not at every tick of the clock.
    private static readonly TimeSpan StudyRetry = TimeSpan.FromMinutes(30);
    private readonly object _studyGate = new();
    private int _studyPauses;
    private StudyRun? _studyRun;
    private StudyStep? _studyStep;
    private DateTimeOffset? _studyFailed;
    private (StudyStore Store, StudyEngine Engine)? _study;
    // Whether a person allowed the work at rest, as it was last read. Null until it has been.
    private bool? _studyAllowed;

    private sealed class StudyRun(bool asked, CancellationToken closing)
    {
        internal bool Asked => asked;
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(closing);
        internal CancellationTokenSource? Step { get; set; }
        internal Task Completion { get; set; } = Task.CompletedTask;
        /// <summary>Something was asked while it was working: it looks once more before it ends.</summary>
        internal bool Again { get; set; }
    }

    /// <summary>What the checks say of the computer, in place of Windows.</summary>
    internal Func<(TimeSpan? Idle, bool? OnMains)> StudyWorkstation { get; set; } = () => (Workstation.Idle(), Workstation.OnMains());

    private (StudyStore Store, StudyEngine Engine) Study
    {
        get
        {
            lock (_studyGate)
            {
                // Another database: another set of tickets, and what was learnt from them.
                if (_study is not { } study || !ReferenceEquals(study.Store.Library, TicketLibrary))
                {
                    var store = new StudyStore(TicketLibrary);
                    _study = study = (store, new(store, StudyTools));
                    _studyAllowed = null;
                }
                return study;
            }
        }
    }

    private bool StudyPossible => !ConversationOnly && !IsTestMode && !IsSimulationInstance && !IsFileSource && File.Exists(LibrarySettings.DatabasePath);

    private void RegisterStudy()
    {
        Register("study.view", async (_, ct) => await StudyViewAsync(ct).ConfigureAwait(false));
        Register("study.start", async (args, ct) =>
        {
            RequireStudy();
            // Asked by hand, it wakes the engines as a question does.
            ResumeRelais();
            var topic = await Study.Engine.AskAsync(await StudyInstallationAsync(ct).ConfigureAwait(false), Text(args, "subject", 120).Trim(), ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Aucun sujet à étudier pour le moment. Donnez un sujet, ou relisez d’abord les fiches en attente.");
            StartStudy(asked: true);
            return new { started = true, topic.Subject };
        });
        Register("study.stop", async (_, ct) =>
        {
            StudyRun? run;
            lock (_studyGate) run = _studyRun;
            CancelStudy(run?.Stop);
            if (run is { Asked: true }) await Study.Store.SetAsideAsync(ct).ConfigureAwait(false);
            return new { stopped = run is not null };
        });
        Register("study.idle", async (args, ct) =>
        {
            RequireStudy();
            await Study.Store.AllowAtRestAsync(Flag(args, "enabled"), ct).ConfigureAwait(false);
            _studyAllowed = Flag(args, "enabled");
            // What it had begun by itself stops with the permission. What a person asked for goes on.
            StudyRun? run;
            lock (_studyGate) run = _studyRun;
            if (!Flag(args, "enabled") && run is { Asked: false }) CancelStudy(run.Stop);
            return await StudyViewAsync(ct).ConfigureAwait(false);
        });
        Register("study.review", async (args, ct) =>
        {
            RequireStudy();
            var store = Study.Store;
            var id = Text(args, "id", 64);
            // A card whose ticket has just changed must not be approved for what it said before.
            await store.CardsAsync(await StudyInstallationAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            var row = await store.CardAsync(id, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Cette fiche n’existe plus. Actualisez la page.");
            string[] Lines(string part) => args.TryGetProperty(part, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Take(20).Select(line => line.ValueKind == JsonValueKind.String ? line.GetString()! : throw new InvalidDataException("Ligne de fiche invalide.")).ToArray() : [];
            var verdict = Text(args, "verdict", 16);
            var (status, corrected) = verdict switch
            {
                "exact" => (StudyCardRow.Kept, null),
                "corrected" => (StudyCardRow.Kept, row.Card.Corrected(Lines("signs"), Lines("causes"), Lines("gestures"), Lines("controls"))),
                "wrong" => (StudyCardRow.Wrong, null),
                "never" => (StudyCardRow.Withdrawn, (StudyCard?)null),
                _ => throw new InvalidDataException("Relecture inconnue.")
            };
            await store.ReviewAsync(id, status, corrected, verdict == "never", ct).ConfigureAwait(false);
            return await StudyViewAsync(ct).ConfigureAwait(false);
        });
        // The buttons of an answer: a card has no ticket for the memory to attach this return to.
        Register("study.feedback", async (args, ct) =>
        {
            RequireStudy();
            var key = Text(args, "key", 100);
            if (!key.StartsWith(StudyCard.Prefix, StringComparison.Ordinal)) throw new InvalidDataException("Cette source n’est pas une fiche du service.");
            var id = key[StudyCard.Prefix.Length..];
            var conversation = Text(args, "conversationId", 100);
            if (Text(args, "undo", 64) is { Length: > 0 } undo)
                return new { saved = await Study.Store.UndoRefutationAsync(id, conversation, undo, ct).ConfigureAwait(false) };
            var receipt = Flag(args, "works", true) ? "" : await Study.Store.RefutedAsync(id, conversation, ct).ConfigureAwait(false);
            return new { saved = true, receipt };
        });
    }

    private void RequireStudy()
    {
        if (SessionLocked) throw new InvalidOperationException("Déverrouillez le poste pour étudier les tickets.");
        if (!StudyPossible) throw new InvalidOperationException("L’étude demande une bibliothèque de tickets sur ce poste, hors démonstration.");
    }

    private async Task<string> StudyInstallationAsync(CancellationToken ct) => await AssistantInstallationAsync(ct).ConfigureAwait(false) is { Length: > 0 } installation ? installation
        : throw new InvalidOperationException("Ouvrez d’abord le GLPI dont les tickets sont à étudier.");

    // ── The work ─────────────────────────────────────────────────────────────

    /// <summary>What this computer lends to the study: the same engines as a question, behind it, and none of the journal of the questions.</summary>
    private AssistantTools StudyTools()
    {
        var root = RelaisModelCatalog.PackDirectory;
        var talk = new RelaisTalk
        {
            Vectors = RelaisTestVectors ?? (RelaisTestModel is not null ? null : async (texts, ct) =>
                await RelaisLocalModel.VectorsAsync(root, texts, ct, background: true).ConfigureAwait(false) is { } made && made.All(vector => vector is { Length: 1024 }) ? made : null)
        };
        var model = RelaisModel();
        return new()
        {
            Vector = talk.Vectors is null ? null : (text, ct) => RelaisAnswer.VectorAsync(talk, text, ct), Meaning = talk.Meaning,
            Rank = RelaisRankingIssue() is not null ? null : (question, passages, ct) => RelaisTestRanking is { } test ? test(question, passages, ct, true)
                : RelaisModelCatalog.WeightsPath(root, RelaisModelCatalog.Ranking) is { } weights ? RelaisLocalModel.RankAsync(root, weights, question, passages, ct, background: true) : Task.FromResult<float[]?>(null),
            Write = RelaisTestModel is { } scripted ? (_, text, ct, _) => scripted("study", text, ct) : model.Installed ? model.WriteAsync : null
        };
    }

    /// <summary>What prevents the study now. What a person asked for only waits for a question to end and for the session to open.</summary>
    private string StudyWaits(bool asked, bool allowed)
    {
        bool busy, collecting;
        lock (_studyGate) busy = _studyPauses > 0;
        lock (_relaisBackground) busy |= !asked && _relaisIndex?.Working == true;
        collecting = !asked && IsBusy && IsCollectionRequest(CurrentOperation);
        if (asked) return ConversationOnly ? StudyRest.Account : SessionLocked ? StudyRest.Lock : RelaisSleeping ? StudyRest.Asleep : busy ? StudyRest.Occupied : "";
        var (idle, mains) = StudyWorkstation();
        return new StudyRest(allowed, !ConversationOnly, SessionLocked, RelaisSleeping, busy || collecting, mains, idle).Waits;
    }

    /// <summary>Called by the clock of the application. Nothing is opened nor read until the computer has been free for a while.</summary>
    private void StudyAtRest()
    {
        if (!_disposed && _studyAllowed != false && !(DateTimeOffset.UtcNow - _studyFailed < StudyRetry) && StudyPossible && StudyWaits(asked: false, allowed: true).Length == 0) StartStudy(asked: false);
    }

    private void StartStudy(bool asked)
    {
        lock (_studyGate)
        {
            if (_disposed) return;
            if (_studyRun is { } current && !current.Completion.IsCompleted)
            {
                // The one in progress takes up what the person has just asked for, without waiting for the computer to be free. One that was just
                // stopped takes up nothing: another follows it.
                var ending = current.Stop.IsCancellationRequested;
                if (asked && current.Asked && !ending) current.Again = true;
                if (!asked || current.Asked && !ending) return;
                CancelStudy(current.Stop);
            }
            var before = _studyRun?.Completion ?? Task.CompletedTask;
            var run = _studyRun = new(asked, _lifetime.Token);
            (_studyStep, _studyFailed) = (null, null);
            // Nothing of the operation that starts it, neither its profile nor its journal, follows it.
            using (ExecutionContext.SuppressFlow()) run.Completion = Task.Run(() => StudyAsync(run, before));
        }
    }

    private async Task StudyAsync(StudyRun run, Task before)
    {
        var ct = run.Stop.Token;
        try
        {
            await before.ConfigureAwait(false);
            var installation = await AssistantInstallationAsync(ct).ConfigureAwait(false);
            var (store, engine) = Study;
            if (!run.Asked) _studyAllowed = await store.AtRestAsync(ct).ConfigureAwait(false);
            if (installation.Length == 0 || !run.Asked && _studyAllowed != true) return;
            var waited = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (StudyWaits(run.Asked, true) is { Length: > 0 })
                {
                    if (!run.Asked) return;
                    // The question comes first, however long it is.
                    if (!waited) Publish("study.progress", StudyProgress());
                    waited = true;
                    await Task.Delay(StudyLook, ct).ConfigureAwait(false);
                    continue;
                }
                waited = false;
                if (await StudyStepAsync(run, engine, installation, ct).ConfigureAwait(false)) continue;
                lock (_studyGate)
                {
                    if (!run.Again) { if (ReferenceEquals(_studyRun, run)) _studyRun = null; return; }
                    run.Again = false;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            lock (_studyGate) if (ReferenceEquals(_studyRun, run)) _studyFailed = DateTimeOffset.UtcNow;
            // The kind of failure only: its message may hold the text of a ticket.
            if (!_disposed) Log("Étude des tickets arrêtée : " + error.GetType().Name + ".");
        }
        finally
        {
            lock (_studyGate)
            {
                if (ReferenceEquals(_studyRun, run)) _studyRun = null;
                if (_studyRun is null) _studyStep = null;
            }
            run.Stop.Dispose();
            Publish("study.progress", StudyProgress());
        }
    }

    /// <summary>One step, given up as soon as somebody needs the computer. It is done again later. False when nothing is left to do.</summary>
    private async Task<bool> StudyStepAsync(StudyRun run, StudyEngine engine, string installation, CancellationToken ct)
    {
        using var step = CancellationTokenSource.CreateLinkedTokenSource(ct, RelaisBackgroundToken);
        lock (_studyGate) { if (_studyPauses > 0) return true; run.Step = step; }
        var watch = WatchAsync();
        try
        {
            return await engine.StepAsync(installation, run.Asked, told =>
            {
                lock (_studyGate) _studyStep = told;
                Publish("study.progress", StudyProgress());
            }, step.Token).ConfigureAwait(false) is not null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && step.IsCancellationRequested) { return true; }
        finally
        {
            lock (_studyGate) run.Step = null;
            await step.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }

        async Task WatchAsync()
        {
            try { while (StudyWaits(run.Asked, true).Length == 0) await Task.Delay(StudyLook, step.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            CancelStudy(step);
        }
    }

    private IDisposable QuietStudy(IDisposable others)
    {
        CancellationTokenSource? step;
        lock (_studyGate) { _studyPauses++; step = _studyRun?.Step; }
        CancelStudy(step);
        return new RelaisDocumentPause(() => { lock (_studyGate) _studyPauses--; others.Dispose(); });
    }

    private static void CancelStudy(CancellationTokenSource? source)
    {
        // What waits for it goes on elsewhere: the question that takes the computer back does not carry the end of the step.
        try { _ = source?.CancelAsync(); } catch (ObjectDisposedException) { }
    }

    private Task StopStudyAsync()
    {
        StudyRun? run;
        lock (_studyGate) run = _studyRun;
        CancelStudy(run?.Stop);
        return run?.Completion ?? Task.CompletedTask;
    }

    // ── What the assistant gets from it, and tells it ────────────────────────

    // A question asked without the memory, to other tickets than those of the service, or by an examination, neither reads the cards nor leaves a trace.
    private bool StudyServes(TicketLibraryStore store, LibraryQuestion question, JsonElement args) => !question.PublishedOnly && ReferenceEquals(store, TicketLibrary) && StudyPossible && question.Installation.Length > 0 && Flag(args, "memory", true) && !RelaisExamVeil.Active;

    /// <summary>The notes of the service with the card that speaks of this message. One note that a person wrote stays before it.</summary>
    private async Task<IReadOnlyList<Guide>> WithStudiedAsync(TicketLibraryStore store, LibraryQuestion question, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank, JsonElement args, CancellationToken ct)
    {
        if (!StudyServes(store, question, args)) return question.Notes;
        try { return await StudyShelf.AboutAsync(Study.Store, question, rank, ct).ConfigureAwait(false) is { } card ? [.. question.Notes.Take(1), card, .. question.Notes.Skip(1)] : question.Notes; }
        // A card that cannot be read takes nothing from the answer.
        catch (Exception) when (!ct.IsCancellationRequested) { return question.Notes; }
    }

    /// <summary>Remembers what was left without a sure answer, for the study to begin there, and the card that did not help. <paramref name="offered"/>:
    /// the gestures of the last answer, when this message says that it failed.</summary>
    private async Task StudyOutcomeAsync(TicketLibraryStore store, LibraryQuestion question, AssistantReply reply, IReadOnlyList<string>? offered, JsonElement args, CancellationToken ct)
    {
        // The questions of a measure are not those of the service: none is worth a study.
        if (!StudyServes(store, question, args) || RelaisTurnFacts.Current?.Measuring == true) return;
        // The answer is ready: it does not wait for a collection that is writing in the library.
        try { await KeepAsync().WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); }
        catch (Exception) when (!ct.IsCancellationRequested) { }

        async Task KeepAsync()
        {
            // « Ça ne marche pas » speaks of the first gesture, unless it names a ticket of the answer, or says that everything was tried.
            var card = offered is null ? null : question.Offered.Count == 0 ? offered.FirstOrDefault(Studied)
                : offered[0] is var first && Studied(first) && !reply.Found.Dropped.Any(remedy => remedy.ToldBy(offered)) ? first : null;
            if (card is not null) await Study.Store.RefutedAsync(card[StudyCard.Prefix.Length..], Text(args, "conversationId", 100), ct).ConfigureAwait(false);
            if (offered is null && reply.View.State is not (AnswerView.Nothing or AnswerView.Tried or AnswerView.Close)) return;
            var asked = RelaisExam.Ask("", question.Searched);
            if (asked.Length > 0 && RelaisMemorySecrets.Found(asked) is null) await Study.Store.AskedAsync(question.Installation, asked, ct).ConfigureAwait(false);
        }
        static bool Studied(string key) => key.StartsWith(StudyCard.Prefix, StringComparison.Ordinal);
    }

    // ── What the page shows ──────────────────────────────────────────────────

    private (StudyRun? Run, StudyStep? Step, bool Failed) StudyNow() { lock (_studyGate) return (_studyRun, _studyStep, _studyFailed is not null); }

    private object StudyProgress() => StudyProgress(StudyNow());

    private object StudyProgress((StudyRun? Run, StudyStep? Step, bool Failed) now)
    {
        var (run, step, failed) = now;
        return new { working = run is not null, failed, asked = run?.Asked ?? false, waits = run is null ? "" : StudyWaits(run.Asked, true), subject = step?.Topic.Subject ?? "", stage = step?.Stage ?? "", done = step?.Done ?? 0, total = step?.Total ?? 0 };
    }

    private async Task<object> StudyViewAsync(CancellationToken ct)
    {
        if (IsTestMode || IsSimulationInstance) return new { available = false, message = "Quittez la démonstration pour voir ce que les tickets du service ont appris." };
        if (SessionLocked || !StudyPossible) return new { available = false, message = "Le savoir du service se construit à partir des tickets gardés sur ce poste. Il n’y en a pas encore ici." };
        if (await AssistantInstallationAsync(ct).ConfigureAwait(false) is not { Length: > 0 } installation) return new { available = false, message = "Ouvrez le GLPI du service pour voir ce que ses tickets ont appris." };
        var (store, engine) = Study;
        // Read first: once the work is over, all that it wrote is there to be read below. One that ends meanwhile is still shown at work, and says its end.
        var now = StudyNow();
        var cards = await store.CardsAsync(installation, ct).ConfigureAwait(false);
        var topics = await store.TopicsAsync(installation, ct).ConfigureAwait(false);
        var marks = (await store.MarksAsync(installation, ct).ConfigureAwait(false)).Where(mark => mark.Alone != RelaisExam.Void && mark.Carded != RelaisExam.Void).ToLookup(mark => mark.TopicId);
        object? Exam(string topic) => marks[topic].ToList() is { Count: > 0 } asked
            ? new { alone = asked.Count(mark => mark.Alone == RelaisExam.Found), carded = asked.Count(mark => mark.Carded == RelaisExam.Found), total = asked.Count, at = asked.Max(mark => mark.At) } : null;
        object View(StudyCardRow row) => new { row.Id, row.Status, row.Reason, row.At, row.Reviewed, row.Card };
        var allowed = await store.AtRestAsync(ct).ConfigureAwait(false);
        _studyAllowed = allowed;
        var next = await engine.NextAsync(installation, ct).ConfigureAwait(false);
        // The one in progress is said above: this is what comes after it.
        var current = await store.CurrentAsync(installation, false, ct, now.Run is null ? "" : now.Step?.Topic.Id ?? "").ConfigureAwait(false);
        return new
        {
            available = true, tickets = ObjectIdentity.InstallationKey(installation) + ":ticket:", now = StudyProgress(now), atRest = new { allowed, waits = StudyWaits(asked: false, allowed) },
            cards = cards.Where(card => card.Status == StudyCardRow.Proposed).Select(card => new { card = View(card), reason = topics.FirstOrDefault(topic => topic.Id == card.TopicId)?.Reason ?? "", exam = Exam(card.TopicId) }),
            next = current is not null ? new { current.Subject, current.Reason, begun = current.Stage != StudyTopic.Waiting } : next is null ? null : new { next.Subject, next.Reason, begun = false },
            full = cards.Count(card => card.Status == StudyCardRow.Proposed) >= StudyTopics.Waiting,
            topics = topics.Select(topic => new
            {
                topic.Id, topic.Subject, topic.Reason, topic.At, topic.Stage, topic.Outcome, topic.Refused, exam = Exam(topic.Id),
                card = (cards.FirstOrDefault(card => card.TopicId == topic.Id && card.Status == StudyCardRow.Kept) ?? cards.FirstOrDefault(card => card.TopicId == topic.Id)) is { } card ? View(card) : null
            }),
            last = topics.Where(topic => marks[topic.Id].Any()).OrderByDescending(topic => marks[topic.Id].Max(mark => mark.At)).Select(topic => new { topic.Subject, exam = Exam(topic.Id) }).FirstOrDefault()
        };
    }
}
