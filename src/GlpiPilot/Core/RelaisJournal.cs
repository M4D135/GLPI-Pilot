using System.Diagnostics;
using System.IO;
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
    private bool _cached;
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

    // Keep what was understood, never the right to apply a change.
    internal static JsonObject? ActionSummary(JsonObject reply) => (string?)reply["state"] is { } state && state != "search"
        ? new() { ["mode"] = "action", ["state"] = state, ["message"] = reply["message"]?.ToString() ?? "", ["ticketId"] = reply["ticketId"]?.ToString() ?? "" }
        : null;

    internal static void Cached() { if (Flow.Value is { } journal) journal._cached = true; }

    /// <summary>What the model says of one ticket found, and by how much: the engine has just measured it.</summary>
    internal static void Judged(string key, string title, bool again, bool said)
    {
        if (Flow.Value is not { } journal) return;
        if (journal._cached) { journal._cached = false; return; }
        var (gap, thought) = journal._last;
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

// Reserve the number and space together. Only marks and the final review wait for pending writes.
internal sealed class RelaisJournalRun(string folder, string name, DateTimeOffset started, Action<RelaisJournalRun, string> stopped,
    Func<string, Task<object?>> review, int maximumCharacters = 96 * 1024 * 1024)
{
    internal const string FileName = "journal-PRIVE.jsonl", Page = "journal-PRIVE.html", Report = "rapport-a-transmettre.json",
        Markdown = "rapport-a-transmettre.md", Replay = "questions-PRIVE.json", Notice = "LISEZ-MOI.txt";
    internal const string Failed = "L’enregistrement s’est arrêté : le journal n’a pas pu être écrit sur ce poste.",
        Ended = "Cette réponse appartient à un essai terminé.";
    private const string Expired = "douze heures d’enregistrement", Full = "le journal a atteint sa taille maximale", Enough = "300 questions enregistrées";
    private const int MaximumQuestions = 300;
    private static readonly TimeSpan Duration = TimeSpan.FromHours(12);
    private static readonly int Reserved = End(Full, DateTimeOffset.MaxValue).Length;
    private readonly object _gate = new();
    private readonly List<string> _installations = [];
    private readonly HashSet<int> _judged = [];
    private System.Threading.Timer? _timer;
    private CancellationTokenRegistration _shutdown;
    private Task _pending = Task.CompletedTask;
    private Task<object?>? _ending;
    private volatile bool _failed;
    private long _characters;
    internal string Folder => folder;
    internal string Id => Path.GetFileName(folder);
    internal string Name => name;
    internal DateTimeOffset Started => started;
    internal int Questions { get { lock (_gate) return _installations.Count; } }
    internal int Judged { get { lock (_gate) return _judged.Count; } }

    // Only a complete header identifies a trial. The order stored with it breaks ties across restarts.
    internal static (string Folder, long Order) Last(string root)
    {
        var last = "";
        var latest = DateTimeOffset.MinValue;
        long order = 0, highest = 0;
        if (!Directory.Exists(root)) return ("", 0);
        foreach (var path in Directory.EnumerateDirectories(root))
        {
            var file = Path.Combine(path, FileName);
            if (!File.Exists(file)) continue;
            try
            {
                UpdateService.EnsureNoLinks(file);
                using var reader = File.OpenText(file);
                using var header = JsonDocument.Parse(reader.ReadLine() ?? "");
                var line = header.RootElement;
                if (line.ValueKind != JsonValueKind.Object || !line.TryGetProperty("type", out var type) || !type.ValueEquals("debut")
                    || !line.TryGetProperty("format", out var format) || !format.ValueEquals(RelaisJournalReview.JournalFormat)
                    || !line.TryGetProperty("debut", out var time) || !time.TryGetDateTimeOffset(out var date)) continue;
                var rank = line.TryGetProperty("ordre", out var value) && value.TryGetInt64(out var number) ? number : 0;
                highest = Math.Max(highest, rank);
                if (date > latest || date == latest && rank > order) (last, latest, order) = (path, date, rank);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { }
        }
        return (last, highest);
    }

    internal static void Delete(string folder)
    {
        UpdateService.EnsureNoLinks(folder);
        foreach (var file in new[] { Report, Markdown, Page, Replay, Notice, FileName }) File.Delete(Path.Combine(folder, file));
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    internal async Task StartAsync(object details, CancellationToken ct)
    {
        var header = JsonSerializer.SerializeToNode(details, RelaisBench.Compact)!.AsObject();
        header["type"] = "debut";
        header["format"] = RelaisJournalReview.JournalFormat;
        header["debut"] = started;
        header["ordre"] = checked(Last(Path.GetDirectoryName(folder)!).Order + 1);
        var text = header.ToJsonString(RelaisBench.Compact) + "\n";
        var file = Path.Combine(folder, FileName);
        var temporary = file + ".tmp";
        await File.WriteAllTextAsync(temporary, text, ct).ConfigureAwait(false);
        File.Move(temporary, file);
        _characters = text.Length;
    }

    internal void Arm(CancellationToken lifetime = default)
    {
        lock (_gate)
        {
            if (_ending is not null || _failed) return;
            var left = started + Duration - DateTimeOffset.Now;
            _timer = new System.Threading.Timer(_ => StopAsync(Expired), null, left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            _shutdown = lifetime.Register(_timer.Dispose);
        }
    }

    internal static void CheckTrial(JsonElement args, string? id)
    {
        if (args.TryGetProperty("essai", out var trial) && (id is null || trial.ValueKind != JsonValueKind.String || !trial.ValueEquals(id)))
            throw new InvalidOperationException(Ended);
    }

    internal string Installation(int number)
    {
        lock (_gate)
        {
            if (_ending is not null || _failed) throw new InvalidOperationException(Ended);
            if (number < 1 || number > _installations.Count) throw new InvalidDataException("Cette réponse n’appartient pas à l’essai en cours.");
            return _installations[number - 1];
        }
    }

    internal void Question(string installation, JsonObject line, JsonObject? answer)
    {
        lock (_gate)
        {
            var number = _installations.Count + 1;
            line["n"] = number;
            if (!Append(line.ToJsonString(RelaisBench.Compact) + "\n")) return;
            _installations.Add(installation);
            if (answer is not null) { answer["journal"] = number; answer["essai"] = Id; }
            if (number >= MaximumQuestions) _ = StopAsync(Enough);
        }
    }

    internal async Task MarkAsync(int number, object line)
    {
        Task written;
        lock (_gate)
        {
            if (!Append(JsonSerializer.Serialize(line, RelaisBench.Compact) + "\n")) throw new InvalidOperationException(_failed ? Failed : Ended);
            written = _pending;
        }
        await written.ConfigureAwait(false);
        lock (_gate)
        {
            if (_failed) throw new InvalidOperationException(Failed);
            _judged.Add(number);
        }
    }

    // Called with the gate held. Include newlines and reserve the closing line with a full precision timestamp.
    private bool Append(string text)
    {
        if (_ending is not null || _failed) return false;
        if (DateTimeOffset.Now - started >= Duration) { _ = StopAsync(Expired); return false; }
        if (_characters + text.Length + Reserved > maximumCharacters) { _ = StopAsync(Full); return false; }
        if (!File.Exists(Path.Combine(folder, FileName))) { Fail(); return false; }
        _characters += text.Length;
        _pending = WriteAsync(_pending, text);
        return true;
    }

    private async Task WriteAsync(Task previous, string text)
    {
        try
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if (_failed) return;
            // Never recreate a missing journal without its header.
            await using var stream = new FileStream(Path.Combine(folder, FileName), FileMode.Open, FileAccess.Write, FileShare.Read, 4096, useAsync: true);
            stream.Seek(0, SeekOrigin.End);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text).ConfigureAwait(false);
        }
        catch (Exception) { Fail(); }
    }

    internal void Fail()
    {
        lock (_gate)
        {
            if (_failed) return;
            _failed = true;
            _timer?.Dispose();
            _shutdown.Unregister();
        }
        try { stopped(this, Failed); }
        catch (Exception) { } // A failed notification cannot replace the answer either.
    }

    private static string End(string reason, DateTimeOffset time) => JsonSerializer.Serialize(new { type = "fin", fin = time, raison = reason }, RelaisBench.Compact) + "\n";

    internal Task<object?> StopAsync(string reason = "arrêt demandé")
    {
        lock (_gate) return _ending ??= FinishAsync(_pending, reason);
    }

    private async Task<object?> FinishAsync(Task pending, string reason)
    {
        _timer?.Dispose();
        _shutdown.Unregister();
        await WriteAsync(pending, End(reason, DateTimeOffset.Now)).ConfigureAwait(false);
        if (_failed) return null;
        try
        {
            var result = await review(folder).ConfigureAwait(false);
            stopped(this, reason == "arrêt demandé" ? "" : "L’enregistrement s’est arrêté : " + reason + ".");
            return result;
        }
        catch (Exception) { Fail(); return null; }
    }
}
