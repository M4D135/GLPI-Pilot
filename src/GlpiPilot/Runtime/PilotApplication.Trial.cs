using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GlpiPilot.Assistant.Trial;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// The trial of the assistant, as a person of the service starts it. It works beside them, one question after the other, and gives way as soon as
// they ask something. It asks at the door of the page, writes nothing in GLPI nor in what the service keeps, and never stops a question for its length.
public sealed partial class PilotApplication
{
    private sealed record TrialJob(TrialRun Run, CancellationTokenSource Stop)
    {
        public Task Completion { get; set; } = Task.CompletedTask;
        /// <summary>Why nothing is asked at this moment: the session is locked, or the person works. Empty while a question is answered.</summary>
        public string Waiting { get; set; } = "";
        public string Asking { get; set; } = "";
    }
    /// <summary>The trial cannot go on by itself. The message says what the person can do.</summary>
    private sealed class TrialHeldException(string message) : Exception(message);

    private const string NotSame = "L’application, le modèle ou le GLPI ouvert a changé depuis le début : terminez cette épreuve pour lire son rapport, puis lancez-en une nouvelle.";
    private static readonly TimeSpan TrialPoll = TimeSpan.FromMilliseconds(400), TrialTick = TimeSpan.FromSeconds(5);
    private const int TrialReplays = 3;
    private static readonly JsonSerializerOptions TrialJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object _trialGate = new();
    private TrialJob? _trial;
    private string _trialNote = "", _trialShown = "";
    // The question in progress, read and changed under the lock of admission: the first question of the person takes its place.
    private CancellationTokenSource? _trialQuestion;
    private static TrialStore TrialFiles => new(Path.Combine(AppPaths.DataRoot, "Relais", "epreuve"));

    private void RegisterTrialOperations()
    {
        Register("trial.state", (_, _) => Trial(TrialView));
        Register("trial.start", async (args, ct) =>
        {
            RequireRelaisPreferences();
            if (_trial is not null) throw new InvalidOperationException("Une épreuve est déjà en cours.");
            var length = Text(args, "length", 16, TrialCodes.Short);
            if (length is not (TrialCodes.Short or TrialCodes.Full)) throw new InvalidDataException("Longueur d’épreuve inconnue.");
            var installation = await AssistantInstallationAsync(ct).ConfigureAwait(false);
            if (installation.Length == 0) throw new InvalidOperationException("Ouvrez GLPI, ou collectez des tickets, avant de lancer l’épreuve : l’assistant n’a rien à lire ici.");
            ResumeRelais();
            return StartTrial(new TrialRun(TrialName(), length, installation, RelaisReasoningOf(args))
            {
                Version = AppPaths.ApplicationVersion, Commit = RelaisBenchCommit(), Model = RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory), Started = DateTimeOffset.Now
            });
        });
        Register("trial.resume", async (_, ct) =>
        {
            RequireRelaisPreferences();
            if (_trial is not null) throw new InvalidOperationException("Une épreuve est déjà en cours.");
            if (LastTrial() is not { Over: false } run) throw new InvalidOperationException("Aucune épreuve à reprendre.");
            var installation = await AssistantInstallationAsync(ct).ConfigureAwait(false);
            if (installation.Length == 0) throw new InvalidOperationException("Ouvrez le GLPI de cette épreuve pour la reprendre.");
            if (run.Version != AppPaths.ApplicationVersion || run.Commit != RelaisBenchCommit() || run.Installation != installation || TrialChanged(run)) throw new InvalidOperationException(NotSame);
            ResumeRelais();
            run.Pauses++;
            return StartTrial(run);
        });
        Register("trial.pause", async (_, _) => { await StopTrialAsync().ConfigureAwait(false); return TrialView(); });
        Register("trial.finish", async (_, _) =>
        {
            await StopTrialAsync().ConfigureAwait(false);
            return await Trial(() =>
            {
                if (LastTrial() is not { } run) throw new InvalidOperationException("Aucune épreuve à terminer.");
                run.Over = true; _trialNote = "";
                TrialFiles.Save(run);
                return TrialView();
            }).ConfigureAwait(false);
        });
        Register("trial.item", (args, _) => Trial(() => TrialItemView(TrialItemOf(args).Item)));
        Register("trial.grade", (args, _) => Trial(() =>
        {
            var verdict = Text(args, "verdict", 16);
            if (verdict is not ("" or TrialCodes.Good or TrialCodes.Half or TrialCodes.Bad)) throw new InvalidDataException("Note inconnue.");
            var (run, item) = TrialItemOf(args);
            if (item.Grade is null) throw new InvalidOperationException("Cette question n’a pas encore été posée.");
            item.Corrected = verdict == item.Grade.Verdict ? "" : verdict;
            _trialShown = "";
            TrialFiles.Save(run);
            return TrialItemView(item);
        }));
        Register("trial.report", (_, _) => Trial(() =>
        {
            var runs = TrialRuns();
            if (runs.Count == 0) throw new InvalidOperationException("Aucune épreuve : lancez-en une pour avoir un rapport.");
            var run = runs[0];
            var report = TrialReport.Of(run, DateOnly.FromDateTime(run.Started.LocalDateTime));
            _trialShown = report.ToJsonString(TrialJson);
            return new { text = _trialShown, lines = TrialSummary.Lines(report), against = runs.Count > 1 ? TrialSummary.Against(runs[1], run) : [], over = run.Over };
        }));
        Register("trial.copy", async (_, _) => { await Host.SetClipboardAsync(ShownTrial()).ConfigureAwait(false); return new { copied = true }; });
        Register("trial.save", async (_, ct) =>
        {
            var text = ShownTrial();
            var path = await Host.SaveFileAsync("Enregistrer le rapport de l’épreuve", "Rapport JSON (*.json)|*.json", "epreuve-assistant.json").ConfigureAwait(false);
            if (path is null) return new { cancelled = true };
            await File.WriteAllTextAsync(path, text + Environment.NewLine, new UTF8Encoding(false), ct).ConfigureAwait(false);
            return new { cancelled = false };
        });
        Register("trial.erase", async (_, _) =>
        {
            await StopTrialAsync().ConfigureAwait(false);
            return await Trial(() => { TrialFiles.Erase(); _trialNote = _trialShown = ""; return TrialView(); }).ConfigureAwait(false);
        });
    }

    // ── What the page reads ──────────────────────────────────────────────────

    /// <summary>One reading or one change at a time: the trial in progress writes its answers at any moment.</summary>
    private Task<object?> Trial(Func<object> read)
    {
        if (SessionLocked || IsTestMode) throw new InvalidOperationException("Déverrouillez le poste et fermez la simulation pour ouvrir l’épreuve.");
        lock (_trialGate) return Task.FromResult<object?>(read());
    }

    /// <summary>What leaves is what was on the screen, to the letter. A corrected mark asks for a new look.</summary>
    private string ShownTrial() => _trialShown.Length > 0 ? _trialShown : throw new InvalidOperationException("Affichez d’abord le rapport : il ne part qu’après avoir été lu.");

    private IReadOnlyList<TrialRun> TrialRuns() => _trial is { } job ? [job.Run, .. TrialFiles.Read().Where(run => run.Id != job.Run.Id)] : TrialFiles.Read();
    private TrialRun? LastTrial() => TrialRuns() is [var run, ..] ? run : null;

    private (TrialRun Run, TrialItem Item) TrialItemOf(JsonElement args)
    {
        var id = Text(args, "id", 8);
        return LastTrial() is { } run && run.Items.FirstOrDefault(item => item.Id == id) is { } item ? (run, item) : throw new InvalidDataException("Question inconnue dans cette épreuve.");
    }

    private object TrialView()
    {
        lock (_trialGate)
        {
            var runs = TrialRuns();
            var run = runs.Count > 0 ? runs[0] : null;
            var usual = runs.Select(kept => kept.Usual).FirstOrDefault(seconds => seconds is not null);
            object Length(string name) => new { questions = TrialPaper.Turns(name), seconds = usual * TrialPaper.Turns(name) };
            return new
            {
                state = run is null ? "none" : _trial is not null ? "running" : run.Over ? "over" : "paused",
                waiting = _trial?.Waiting ?? "", asking = _trial?.Asking ?? "", note = _trialNote, length = run?.Length ?? "", started = run?.Started,
                done = run?.Items.Count(item => item.Grade is not null) ?? 0, total = run?.Items.Count ?? 0,
                remaining = run is null || run.Over ? null : usual * run.Items.Where(item => item.Grade is null).Sum(item => item.Messages.Count),
                items = run?.Items.Select(item => new { item.Id, item.Kind, asked = item.Grade is not null, item.Verdict, item.Cause, place = item.Grade?.Place ?? "", corrected = item.Corrected.Length > 0 }) ?? [],
                lengths = new { @short = Length(TrialCodes.Short), full = Length(TrialCodes.Full) }
            };
        }
    }

    private static object TrialItemView(TrialItem item) => new
    {
        item.Id, item.Kind, item.Messages, item.Ticket, item.Title, item.Expected, item.Precedents, hidden = item.Copies.Count, asked = item.Grade is not null,
        item.Verdict, item.Cause, place = item.Grade?.Place ?? "", computed = item.Grade?.Verdict ?? "", corrected = item.Corrected.Length > 0, item.Seen
    };
}
