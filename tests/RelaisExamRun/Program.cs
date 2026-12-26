using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// The assistant examined with real engines over the invented library: the same questions for every version and every model, asked at the
// door of the Assistant page and marked the same way. The folders « wad » and « models » of a pack stand beside this program, as they
// stand beside the application.
//   RelaisExamRun --partie 1/6 --questions 60 --numero 1 --sortie examen-1.json [--modele id] [--reglage fidele] [--raisonnement balanced] [--direct] [--coeur] [--sans-moteur]
//     --modele : one of the catalogue, or a candidate of candidats.json ; its weights are fetched and checked when the pack has none.
//     --reglage fidele : the most likely word every time, and none avoided because it was already written.
//     --direct : the resident engine answers alone, without OpenCode.
//     --coeur : the assistant of version 6 answers, with the same engines and without OpenCode.
//     --double [--reserve] : instead of the paper, 48 messages asked with their good tickets, then the same with them hidden. --reserve asks the
//       other 48 messages on the same subjects, kept to confirm a result.
//     --fiches messages.json : instead of the paper, which general sheet comes first for each message, with the reranker and without.
//     --fiches-livrees messages.json : the same comparison on the shipped vectors alone, without warming a writing model.
//     --textes demandes.txt : instead of the paper, what the model writes for each request, to be read by a person.
//   RelaisExamRun --alertes tests/RelaisExamRun/alertes.json --sortie resultats/alertes.json
//     the frozen questions of requesters, with BGE and the reranker, without tickets or a writing model.
//   RelaisExamRun --vecteurs src/GlpiPilot/Resources/vecteurs-livres.bin
//     the vectors that ship with the application, to make again when a general sheet or a sentence of Peril.cs changes.
//   RelaisExamRun --bilan dossier [--temoin autre-dossier]
if (RelaisDecisionWorker.TryRunBundled(args, out var workerCode)) { Environment.ExitCode = workerCode; return; }
if (RelaisLlamaWorker.TryRunBundled(args, out var engineCode)) { Environment.ExitCode = engineCode; return; }
if (RelaisMcpRelay.TryRunBundled(args, out var relayCode)) { Environment.ExitCode = relayCode; return; }

string Option(string name, string usual) => Array.IndexOf(args, "--" + name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : usual;
// Local vectors take precedence over the shipped ones. Give each comparison a fresh, empty profile.
using var isolated = args.Contains("--alertes") || args.Contains("--fiches-livrees")
    ? AppPaths.EnterSimulation(Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-" + Guid.NewGuid().ToString("N"))) : null;
if (args.Contains("--alertes")) { Environment.ExitCode = await ExamAlerts.RunAsync(Option("alertes", ""), Option("sortie", "resultats/alertes.json")); return; }
if (args.Contains("--bilan")) { ExamSummary.Print(Option("bilan", "."), Option("temoin", "")); return; }

var part = Option("partie", "1/1").Split('/').Select(int.Parse).ToArray();
var asked = int.Parse(Option("questions", "60"), CultureInfo.InvariantCulture);
var paper = int.Parse(Option("numero", "1"), CultureInfo.InvariantCulture);
var output = Path.GetFullPath(Option("sortie", "examen.json"));
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
var reasoning = Option("raisonnement", "balanced");
var engines = !args.Contains("--sans-moteur");
var core = args.Contains("--coeur");
var twice = args.Contains("--double");
var direct = core || args.Contains("--direct");
var model = Option("modele", "") is { Length: > 0 } wished ? wished : RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory);
var writing = Option("reglage", "publie");
RelaisModelCatalog.ExamAdd(model);
if (writing == "fidele") RelaisGenerationSettings.WritingTrial = profile => profile with { Temperature = 0, PresencePenalty = 0, RepeatPenalty = 1 };
var clock = Stopwatch.StartNew();
void Say(string text) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{clock.Elapsed.TotalSeconds,7:0.0}] {text}"));

var labels = new Queue<string>();
await using var app = new PilotApplication(new ExamHost(), (name, data) =>
{
    if (name != "relais.agent.progress") return;
    var seen = JsonSerializer.SerializeToElement(data, PilotApplication.Json);
    if (seen.TryGetProperty("label", out var label) && label.ValueKind == JsonValueKind.String)
        lock (labels) labels.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalSeconds:0.0} {label.GetString()}"));
}, new AppSettings { PortalUrl = "https://assistance.example/glpi/front/ticket.php" });
app.Way = core ? AnswerWay.Assistant : direct ? AnswerWay.Engine : AnswerWay.OpenCode;
if (Option("vecteurs", "") is { Length: > 0 } shipped) { await ExamSheets.ShipAsync(shipped, Say); return; }
if (args.Contains("--fiches-livrees"))
{
    var file = Option("fiches-livrees", "");
    if (file.Length == 0) throw new InvalidOperationException("Indiquez le fichier de messages après --fiches-livrees.");
    if (RelaisSheets.All.Count == 0 || RelaisSheets.All.Any(sheet => RelaisShippedVectors.Of(sheet.VectorText)?.Any(value => value != 0) != true))
        throw new InvalidOperationException("Les fiches générales n’ont pas toutes leur vecteur livré.");
    await ExamSheets.RunAsync(app.ExamLibrary, file, part[0], part[1], output, Say);
    return;
}
async Task<JsonElement> Call(string operation, object? arguments = null) =>
    JsonSerializer.SerializeToElement(await app.ExecuteAsync(operation, JsonSerializer.SerializeToElement(arguments ?? new { }, PilotApplication.Json)), PilotApplication.Json);

// The later tickets take the same remedies again: hiding the good tickets of a message would leave them.
await RelaisQualityChecks.FillAsync(app.ExamLibrary, new([.. RelaisQualityChecks.Shipped().Tickets, .. twice ? [] : RelaisQualityChecks.Later().Tickets], []));
Say("bibliothèque inventée prête");
if (engines)
{
    if (!new RelaisLocalModel(RelaisModelCatalog.PackDirectory, model).Installed)
    {
        Say($"poids de {model} à prendre : {RelaisModelCatalog.Language(model).DownloadBytes / (double)(1L << 30):0.0} Gio");
        await RelaisModelCatalog.InstallAsync(RelaisModelCatalog.PackDirectory, model, CancellationToken.None);
        Say("poids vérifiés");
    }
    if (Option("textes", "") is { Length: > 0 } requests) { await ExamTexts.FillAsync(app.ExamLibrary); await ExamTexts.RunAsync(Call, requests, part[0], part[1], output, Say); return; }
    await Call("relais.warm", new { useModel = false });
    var said = "";
    for (var waiting = Stopwatch.StartNew(); ; await Task.Delay(2000))
    {
        var vectors = (await Call("relais.agent.status")).GetProperty("vectors");
        string state = vectors.GetProperty("state").GetString()!, detail = vectors.GetProperty("detail").GetString()!;
        int ready = vectors.GetProperty("ready").GetInt32(), total = vectors.GetProperty("total").GetInt32();
        if ((int)waiting.Elapsed.TotalSeconds % 20 < 2 || state != said) Say($"vecteurs {ready}/{total} · {state} · {detail}");
        said = state;
        if (state == "ready" && total > 0) break;
        if (state is "absent" or "unavailable" or "failed" || waiting.Elapsed > TimeSpan.FromMinutes(40)) throw new InvalidOperationException("Vecteurs absents : " + detail);
    }
}
if (Option("fiches", "") is { Length: > 0 } messages) { await ExamSheets.RunAsync(app.ExamLibrary, messages, part[0], part[1], output, Say); return; }
if (args.Contains("--cas")) { await ExamCases.RunAsync(app.ExamLibrary, app.ExamInstallation, part[0], part[1], output, Say); return; }
// The door of the assistant takes every question of the invented library: none of them asks GLPI for a list or a change.
var apart = core ? RelaisQualityChecks.Shipped().Questions.Where(question => !PilotApplication.AssistantAnswers(question.Texte)).Select(question => question.Texte).ToList() : [];
if (apart.Count > 0) throw new InvalidOperationException(apart.Count + " questions laissées à GLPI : " + string.Join(" ‖ ", apart));
int count = twice ? await app.ExamTwiceAsync(args.Contains("--reserve") ? "parle" : "paraphrase")
    : (await Call("relais.bench.exam", new { questions = asked, numero = paper })).GetProperty("count").GetInt32();
Say($"{(twice ? "jeu double" : "épreuve " + paper)} · {count} questions · partie {part[0]} sur {part[1]} · {model} · {writing} · {reasoning} · {(core ? "nouveau cœur" : direct ? "moteur seul" : "OpenCode")}");
var results = new List<JsonElement>();
for (var index = part[0] - 1; index < count; index += part[1])
{
    lock (labels) labels.Clear();
    var run = (await Call("relais.bench.start", new { source = "cache", caseIndex = index, modelId = model, reasoning, rerank = true, includeTexts = true, searchOnly = !engines })).GetProperty("runId").GetString()!;
    var row = (await Call("relais.bench.next", new { runId = run })).GetProperty("row");
    var folder = (await Call("relais.bench.finish", new { runId = run })).GetProperty("folder").GetString()!;
    var journal = JsonDocument.Parse(File.ReadLines(Path.Combine(folder, "journal-complet-PRIVE.jsonl"), Encoding.UTF8).Last()).RootElement;
    string[] steps; lock (labels) steps = [.. labels];
    // The library is invented: its texts can be read in the log.
    results.Add(JsonSerializer.SerializeToElement(new { ligne = row, journal, etapes = steps }, ExamSummary.Plain));
    var exam = row.GetProperty("examen");
    var told = journal.GetProperty("examen");
    Say($"{row.GetProperty("id").GetString()} · {exam.GetProperty("verdict").GetString()} · {exam.GetProperty("cause").GetString()} · rang {exam.GetProperty("rang")} · {row.GetProperty("dureeS").GetDouble().ToString("0.0", CultureInfo.InvariantCulture)} s");
    Console.WriteLine("    question : " + ExamSummary.Line(journal.GetProperty("question").GetString()));
    Console.WriteLine("    attendu  : " + ExamSummary.Line(told.GetProperty("solutionAttendue").GetString()));
    Console.WriteLine("    réponse  : " + ExamSummary.Line(journal.GetProperty("reponseComplete").GetString()));
    if (journal.GetProperty("erreurComplete").GetString() is { Length: > 0 } failed) Console.WriteLine("    erreur   : " + ExamSummary.Line(failed));
    // Written after each question: a job stopped by its limit still hands over what it measured.
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { version = AppPaths.ApplicationVersion, modele = model, reglage = writing, raisonnement = reasoning, direct, coeur = core, jeuDouble = twice, epreuve = paper, questions = count, resultats = results }, ExamSummary.Plain), new UTF8Encoding(false));
}
Say(results.Count + " questions posées");

internal static class ExamSummary
{
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    internal static string Line(string? text)
    {
        var line = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > 700 ? line[..700] + "…" : line;
    }

    private sealed record Asked(string Id, string Verdict, string Cause, int? Rank, bool Known, double Seconds, Dictionary<string, object?> Row, ExamDecision Decision);

    private static List<Asked> Read(string folder)
    {
        var all = new List<Asked>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            if (!json.RootElement.TryGetProperty("resultats", out var results)) continue;
            foreach (var item in results.EnumerateArray())
            {
                var line = item.GetProperty("ligne"); var exam = line.GetProperty("examen");
                string verdict = exam.GetProperty("verdict").GetString()!, cause = exam.GetProperty("cause").GetString()!;
                int? rank = exam.GetProperty("rang").ValueKind == JsonValueKind.Number ? exam.GetProperty("rang").GetInt32() : null;
                var known = exam.GetProperty("avecPrecedent").GetBoolean();
                all.Add(new(line.GetProperty("id").GetString()!, verdict, cause, rank, known, line.GetProperty("dureeS").GetDouble(),
                    new(StringComparer.Ordinal) { ["verdict"] = verdict, ["cause"] = cause, ["rang"] = rank, ["avecPrecedent"] = known }, ExamDecision.Of(item, known)));
            }
        }
        return [.. all.DistinctBy(item => item.Id).OrderBy(item => item.Id, StringComparer.Ordinal)];
    }

    internal static void Print(string folder, string witness)
    {
        var rows = Read(folder);
        if (rows.Count == 0) throw new InvalidOperationException("Aucun résultat d’examen dans " + folder);
        var text = new StringBuilder(RelaisExam.Markdown(RelaisExam.Totals(rows.Select(row => row.Row).ToList())));
        var times = rows.Select(row => row.Seconds).Order().ToArray();
        text.Append(CultureInfo.InvariantCulture, $"\n- **Durée** : médiane {times[times.Length / 2]:0} s, neuf fois sur dix sous {times[Math.Min(times.Length - 1, (int)Math.Ceiling(times.Length * .9) - 1)]:0} s, plus longue {times[^1]:0} s\n");
        text.Append(ExamDecision.Told(rows.Select(row => (row.Id, row.Decision)).ToList()));
        if (witness.Length > 0)
        {
            var other = Read(witness);
            // The same questions on both sides: only those whose mark changed can tell one from the other.
            var before = other.ToDictionary(row => row.Id, row => RelaisExam.Points(row.Verdict), StringComparer.Ordinal);
            var both = rows.Where(row => before.ContainsKey(row.Id)).ToList();
            int won = both.Count(row => RelaisExam.Points(row.Verdict) > before[row.Id]), lost = both.Count(row => RelaisExam.Points(row.Verdict) < before[row.Id]);
            text.Append(CultureInfo.InvariantCulture, $"- **Face au témoin** : {won} gagnées, {lost} perdues sur {both.Count} questions communes, hasard {Chance(won, lost):0.000}\n");
            text.Append(ExamDecision.Against(rows.Select(row => (row.Id, row.Decision)).ToList(), other.Select(row => (row.Id, row.Decision)).ToList()));
        }
        text.Append("\n| Question | Résultat | Décision | Cause | Rang | Durée |\n| :--- | :--- | :--- | :--- | ---: | ---: |\n");
        foreach (var row in rows) text.Append(CultureInfo.InvariantCulture, $"| {row.Id} | {row.Verdict} | {(row.Decision.Right ? "bonne" : "mauvaise")} | {row.Cause} | {row.Rank?.ToString(CultureInfo.InvariantCulture) ?? "—"} | {row.Seconds:0} s |\n");
        Console.WriteLine(text.ToString());
    }

    /// <summary>How often a fair coin would part the changed questions at least this unevenly.</summary>
    internal static double Chance(int won, int lost)
    {
        int changed = won + lost, less = Math.Min(won, lost);
        if (changed == 0) return 1;
        double sum = 0, term = Math.Pow(.5, changed);
        for (var i = 0; i <= less; i++) { sum += term; term *= (changed - i) / (i + 1d); }
        return Math.Min(1, 2 * sum);
    }
}

internal sealed class ExamHost : IPilotHost
{
    public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
    public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task SetClipboardAsync(string text) => Task.CompletedTask;
    public Task OpenExternalAsync(string url) => throw new NotSupportedException();
    public Task CloseAsync() => Task.CompletedTask;
    public Task<byte[]> CapturePngAsync() => throw new NotSupportedException();
    public Task PrintPdfAsync(string path) => throw new NotSupportedException();
    public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
}

namespace GlpiPilot.Core
{
    internal static partial class RelaisModelCatalog
    {
        private sealed record ExamCandidate(string Id, string Name, string Source, string Repository, string Revision, string Remote, string File, long Bytes, string Sha256,
            string Generation, string Style, bool Reads, double MemoryGib, double Temperature, double TopP, int TopK);

        /// <summary>A model that the catalogue does not offer takes the place of an entry this examination does not use, with the way of writing its
        /// publisher advises.</summary>
        internal static void ExamAdd(string id)
        {
            if (Models.Any(model => model.Id == id)) return;
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "candidats.json"));
            var known = JsonSerializer.Deserialize<ExamCandidate[]>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var chosen = known.FirstOrDefault(candidate => candidate.Id == id)
                ?? throw new InvalidOperationException("Modèle inconnu du catalogue et des candidats : " + id);
            Models[Array.FindIndex(Models, model => model.Id == ExpertId)] = new(id, chosen.Name, chosen.Source, chosen.Repository, chosen.Revision, chosen.Remote,
                chosen.File, chosen.Bytes, chosen.Sha256, "", chosen.Generation, Enum.Parse<RelaisPromptStyle>(chosen.Style), Slow: true) { Reads = chosen.Reads };
            MemoryNeeds[id] = (long)(chosen.MemoryGib * Gibibyte);
            ChatIds[Array.IndexOf(ChatIds, Qwen4Iq2Id)] = id;
            RelaisGenerationSettings.WritingTrial = profile => profile with { Temperature = chosen.Temperature, TopP = chosen.TopP, TopK = chosen.TopK, PresencePenalty = 0, RepeatPenalty = 1 };
        }
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal TicketLibraryStore ExamLibrary => TicketLibrary;
        internal string ExamInstallation => ObjectIdentity.Installation(Settings.PortalUrl);
    }
}
