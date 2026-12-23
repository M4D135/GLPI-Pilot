using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Assistant;
using GlpiPilot.Assistant.Trial;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// The trial at work, beside the person: it prepares its questions, asks them one by one, steps aside, waits, and goes on.
public sealed partial class PilotApplication
{
    private object StartTrial(TrialRun run)
    {
        lock (_trialGate)
        {
            if (_trial is not null) throw new InvalidOperationException("Une épreuve est déjà en cours.");
            _trialNote = _trialShown = "";
            TrialFiles.Save(run);
            var job = new TrialJob(run, CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token));
            _trial = job;
            job.Completion = Task.Run(() => RunTrialAsync(job));
        }
        return TrialView();
    }

    /// <summary>Stops the trial and waits for the question in progress to be put down. What was answered is kept, and it can go on later.</summary>
    private async Task StopTrialAsync()
    {
        TrialJob? job;
        lock (_trialGate) job = _trial;
        if (job is null) return;
        // The trial may end by itself at this moment: there is nothing left to stop then.
        try { await job.Stop.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        await job.Completion.ConfigureAwait(false);
    }

    /// <summary>The person asks something, or GLPI is about to be collected: the question of the trial steps aside and will be asked again.
    /// Called under the lock of admission.</summary>
    private void YieldTrial() => _ = _trialQuestion?.CancelAsync();

    // Looking at the records reads what is loaded here. Were the question put down each time, someone who works would never see the trial end.
    private static bool TakesTrialPlace(string operation) => UsesAssistantEngine(operation) || (operation.StartsWith("records.", StringComparison.Ordinal)
        ? operation is "records.import" or "records.file.close" or "records.test.import" or "records.test.exit" : HistoryNeedsExclusiveAccess(operation));

    private async Task RunTrialAsync(TrialJob job)
    {
        var note = "";
        try
        {
            if (!job.Run.Prepared) await PrepareTrialAsync(job).ConfigureAwait(false);
            while (job.Run.Items.FirstOrDefault(item => item.Grade is null) is { } item)
            {
                job.Asking = item.Id;
                TellTrial();
                var seen = new List<TrialSeen>();
                JsonElement thread = default;
                for (var turn = 0; turn < item.Messages.Count; turn++)
                {
                    var (answer, heard) = await AskTrialAsync(job, item, turn, thread, seen).ConfigureAwait(false);
                    seen.Add(answer); thread = heard;
                }
                var grade = item.Kind == TrialCodes.Scenario ? TrialScenarios.Of(item.Id, seen) : TrialMark.Of(item, seen[0]);
                lock (_trialGate) { item.Seen = seen; item.Grade = grade; _trialShown = ""; TrialFiles.Save(job.Run); }
            }
            lock (_trialGate) { job.Run.Over = true; TrialFiles.Save(job.Run); }
        }
        // Whatever the work in progress makes of being stopped, the person asked for it.
        catch (Exception) when (job.Stop.IsCancellationRequested) { }
        catch (TrialHeldException held) { note = held.Message; }
        catch (Exception error)
        {
            note = "L’épreuve s’est arrêtée sur une erreur du poste. Ce qui a été répondu est gardé : reprenez-la.";
            AppPaths.AppendLog("Épreuve de l’assistant interrompue : " + error.GetType().Name);
        }
        finally
        {
            lock (_trialGate) { _trial = null; _trialNote = note; }
            job.Stop.Dispose();
            TellTrial();
        }
    }

    private void TellTrial()
    {
        try { Publish("trial.progress", TrialView()); }
        // The page asks for the state again when it opens: a message that is lost must not end the trial.
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or IOException) { }
    }

    /// <summary>Looks at what this computer has, then draws the questions. Read only: the library is not changed.</summary>
    private async Task PrepareTrialAsync(TrialJob job)
    {
        var ct = job.Stop.Token;
        var run = job.Run;
        await TrialMayAskAsync(job).ConfigureAwait(false);
        TellTrial();
        var memory = KbzaReadyForUse() ? "pret" : Kbza.Installed ? "arret" : "absent";
        var library = await TicketLibrary.RelaisExamLibraryAsync(run.Installation, ct).ConfigureAwait(false);
        var (solved, newest) = await TicketLibrary.SolvedAsync(run.Installation, ct).ConfigureAwait(false);
        var items = await TrialPaper.DrawAsync(library, run.Length, TicketLibrary.RelaisExamTextsAsync, TrialAnswerable, ct).ConfigureAwait(false);
        var meaning = RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory);
        var (ready, total) = (_relaisIndex?.Ready ?? 0, _relaisIndex?.Total ?? 0);
        var hardware = RelaisDecisionHardware.Memory();
        lock (_trialGate)
        {
            run.Post = new()
            {
                Model = run.Model, ModelReady = RelaisTestModel is not null || RelaisModel().Installed, Reranker = RelaisRankingIssue() is null, Memory = memory, Glpi = RelaisOnline && Browser.HasMatchingBrowserContext(Settings),
                Vectors = ready > 0 ? ready < total ? "partiel" : "pret" : !meaning.Installed ? "absent" : meaning.EngineInstalled ? "preparation" : "panne", VectorsShare = total > 0 ? 100 * ready / total : 0,
                Solved = solved, Readable = library.Rows.Count, Age = newest is { } date ? Math.Max(0, (int)(DateTimeOffset.UtcNow - date).TotalDays) : -1,
                MemoryBytes = hardware.Total, FreeBytes = hardware.Available, Cores = Environment.ProcessorCount, Power = TrialMachine.Power()
            };
            run.Items = items; run.Prepared = true;
            TrialFiles.Save(run);
        }
    }

    // A message that the page would send to GLPI, or find too short, says nothing of the search.
    private bool TrialAnswerable(string question) => RelaisExamAnswerable(question) && AssistantAnswers(question) && TicketLibraryResolutionService.RelaisContentWords(question).Length >= 2;

    /// <summary>Waits until the person needs neither the assistant nor GLPI. Ends the trial when it cannot go on without them.</summary>
    private async Task TrialMayAskAsync(TrialJob job)
    {
        while (true)
        {
            job.Stop.Token.ThrowIfCancellationRequested();
            if (IsTestMode || ConversationOnly) throw new TrialHeldException("L’épreuve est en pause : elle demande un compte technicien, hors simulation.");
            bool busy;
            lock (_executionAdmission) busy = _pendingExecutions.Count > 0;
            // The engines were unloaded on purpose. The trial does not wake them up by itself.
            if (!busy && RelaisSleeping) throw new TrialHeldException("L’épreuve est en pause : les moteurs de l’assistant ont été arrêtés. Reprenez-la quand vous voulez.");
            // Half of the answers of one model and half of another would make a report of neither.
            if (!busy && TrialChanged(job.Run)) throw new TrialHeldException(NotSame);
            var waiting = SessionLocked ? "locked" : busy ? "person" : "";
            if (waiting != job.Waiting) { job.Waiting = waiting; TellTrial(); }
            if (waiting.Length == 0) return;
            await Task.Delay(TrialPoll, job.Stop.Token).ConfigureAwait(false);
        }
    }

    private bool TrialChanged(TrialRun run) => run.Model != RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory)
        || RelaisOnline && run.Installation != ObjectIdentity.Installation(Settings.PortalUrl);

    /// <summary>Asks one message at the door of the page, as many times as the person takes the place or the computer sleeps. Nothing else stops it.</summary>
    private async Task<(TrialSeen Seen, JsonElement Thread)> AskTrialAsync(TrialJob job, TrialItem item, int turn, JsonElement thread, IReadOnlyList<TrialSeen> before)
    {
        var run = job.Run;
        var args = new JsonObject
        {
            ["question"] = item.Messages[turn], ["requestId"] = "epreuve-" + run.Id, ["installation"] = run.Installation, ["reasoning"] = run.Reasoning,
            // Nothing is recalled, so that the trial measures the same thing next month, and nothing is kept.
            ["memory"] = false, ["history"] = false, ["learn"] = false
        };
        if (TrialScenarios.AsRequester(item.Id, turn)) args["mode"] = Access.RequesterMode;
        if (turn > 0 && TrialScenarios.Talks(item.Id) && thread.ValueKind == JsonValueKind.Object) args["thread"] = JsonObject.Create(thread);
        var asked = JsonSerializer.SerializeToElement(args);
        for (var moved = 0; ;)
        {
            await TrialMayAskAsync(job).ConfigureAwait(false);
            using var question = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token);
            lock (_executionAdmission)
            {
                if (_disposed || SessionLocked || _pendingExecutions.Count > 0) continue;
                _trialQuestion = question; _assistantQuestions.Add(question);
            }
            using var over = new CancellationTokenSource();
            var watching = WatchTrialAsync(question, over.Token);
            var revision = Revision;
            using var profile = AdministrationCapabilities.Enter(OperatorView().Active);
            using var watch = new RelaisTurnWatch();
            using var veil = item.Ticket.Length > 0 ? new RelaisExamVeil(item.Ticket, item.Copies.ToHashSet(StringComparer.Ordinal)) : null;
            try
            {
                var answer = JsonSerializer.SerializeToElement(await AskAssistantAsync(asked, recorded: false, question.Token).ConfigureAwait(false), Json);
                // What is asked of GLPI is worth what GLPI answers: with a session open, the list is asked for real.
                bool? listed = item.Id == TrialScenarios.Glpi && run.Post!.Glpi && TrialSeen.Said(answer, "route") == "glpi" ? await TrialListAsync(asked, question.Token).ConfigureAwait(false) : null;
                var read = TrialSeen.Of(answer, watch.Turn?.Met().Candidates ?? [], run.Post!);
                var seen = read with
                {
                    Listed = listed, Down = listed == false ? [TrialPieces.Glpi] : read.Down,
                    SearchSeconds = watch.Searched, UsefulSeconds = watch.Useful, WrittenSeconds = watch.Written, TotalSeconds = watch.Elapsed,
                    Leaked = TrialScenarios.AsRequester(item.Id, turn) && TrialScenarios.Shows(answer, before[0], item.Messages[turn])
                };
                return (seen, TrialSeen.Part(answer, "thread"));
            }
            catch (Exception) when (job.Stop.IsCancellationRequested) { throw new OperationCanceledException(job.Stop.Token); }
            // Put down for the person, by the lock or by sleep: asked again from the start, however often it happens.
            catch (Exception) when (question.IsCancellationRequested || SessionLocked) { }
            // The view of GLPI changed under the question. Once or twice is the person at work; always is a breakdown.
            catch (Exception error) when ((error is RelaisScopeChangedException || revision != Revision) && moved++ < TrialReplays) { }
            catch (Exception error) { return (new() { Error = error.GetType().Name, TotalSeconds = watch.Elapsed }, default); }
            finally
            {
                lock (_executionAdmission) { _trialQuestion = null; _assistantQuestions.Remove(question); }
                await over.CancelAsync().ConfigureAwait(false);
                await watching.ConfigureAwait(false);
            }
        }
    }

    /// <summary>The list that the page would open. It starts no engine, and its conversation is forgotten at once.</summary>
    private async Task<bool> TrialListAsync(JsonElement asked, CancellationToken ct)
    {
        var answer = JsonSerializer.SerializeToElement(await AnswerWithChatPolicyAsync(asked, live: true, AskRelaisAgentAsync, ct).ConfigureAwait(false), Json);
        _relaisChats.Remove(TrialSeen.Said(answer, "conversationId"));
        return TrialSeen.Part(answer, "listed").ValueKind == JsonValueKind.True;
    }

    /// <summary>Keeps a plugged computer awake for the question, and puts the question down when it slept all the same: its time would mean nothing.</summary>
    private static async Task WatchTrialAsync(CancellationTokenSource question, CancellationToken over)
    {
        // The clock that times the answers: it goes on while the computer sleeps.
        for (var last = Stopwatch.GetTimestamp(); ;)
        {
            TrialMachine.StayAwake();
            try { await Task.Delay(TrialTick, over).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (Stopwatch.GetElapsedTime(last) > 12 * TrialTick) { await question.CancelAsync().ConfigureAwait(false); return; }
            last = Stopwatch.GetTimestamp();
        }
    }

    // Letters drawn at random: the report is recognized by them, and nobody is.
    private static string TrialName() => string.Concat(RandomNumberGenerator.GetItems<char>("abcdefghijklmnopqrstuvwxyz", 8));
}
