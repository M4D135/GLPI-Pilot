using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;

if (RelaisLlamaWorker.TryRunBundled(args, out var worker))
{
    Environment.ExitCode = worker;
    return;
}
if (args is ["questions", var questionsPath])
{
    var questions = GenerationSweep.Fixtures.ToDictionary(fixture => fixture.Id, fixture => fixture.Question);
    File.WriteAllText(questionsPath, JsonSerializer.Serialize(questions));
    return;
}
if (args.Length < 3)
    throw new ArgumentException("Indiquez le parcours, le dossier du moteur et ses paramètres. Voir le protocole du banc.");

var root = Path.GetFullPath(args[1]);
var bin = Path.Combine(root, "bin");
RelaisLocalModel.UseResident(async (_, ct) =>
    await RelaisLlamaWorker.StartAsync([RelaisLlamaWorker.Switch, bin], bin, ct, Console.OpenStandardError()));
using var simulation = AppPaths.EnterSimulation(Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-mesures-" + Guid.NewGuid().ToString("N")));
switch (args[0])
{
    case "recherche" when args.Length == 3:
        await Recherche.Run(root, args[2]);
        return;
    case "recherche-inverse" when args.Length == 3:
        await Recherche.Run(root, args[2], recheckDense: true);
        return;
    case "sweep" when args.Length >= 4:
        Environment.ExitCode = await GenerationSweep.RunAsync(root, args[2], args[3], args[4..]);
        return;
    case "parcours" when args.Length == 4:
        await Parcours.Run(root, args[2], args[3]);
        return;
    case "catalogue" when args.Length == 6:
        break;
    default:
        throw new ArgumentException("Parcours ou paramètres inconnus.");
}
var model = RelaisModelCatalog.Language(args[2]);
var local = new RelaisLocalModel(root, model.Id);
if (!local.Installed) throw new Exception("Les fichiers requis sont absents.");
var path = args[3];
var modes = args[4].Split(',');
var caseIds = args[5].Split(',');
// Read the exact versioned fixture prompt without editing the product or duplicating the instructions.
var instructions = (string)typeof(GenerationSweep).GetField("Instructions", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
var writing = new RelaisWriting(instructions, RelaisGrammars.For(RelaisLocalModel.Schema), 256);
var results = new List<object>();
var stops = new List<object>();
var outputOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
void Save(bool complete)
{
    File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new
    {
        protocol = "catalogue-mesures-20261212/1",
        scope = "synthetic component through production generation path",
        model.Id,
        model.Revision,
        platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        modes,
        caseIds,
        complete,
        results,
        stops
    }, outputOptions));
    File.Move(path + ".tmp", path, true);
}
foreach (var mode in modes)
{
    await RelaisLocalModel.UnloadAsync();
    var profile = RelaisGenerationSettings.Resolve(model, RelaisGenerationSettings.Create(), mode) with { Seed = 42 };
    using var configured = RelaisGenerationSettings.Measure(profile, mode);
    async Task<bool> Ask(string caseId, string pass)
    {
        var fixture = GenerationSweep.Fixtures.Single(f => f.Id == caseId);
        using var limit = new CancellationTokenSource(model.GenerationLimit);
        var measures = new List<RelaisGenerationMeasure>();
        using var observe = RelaisLocalModel.Observe(measures.Add);
        var clock = Stopwatch.StartNew();
        var started = DateTimeOffset.UtcNow;
        string answer = "", error = "";
        try { answer = await local.WriteAsync(writing, JsonSerializer.Serialize(new { question = fixture.Question, sources = fixture.Sources }), limit.Token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or InvalidOperationException) { error = ex.GetType().Name; }
        var quality = GenerationSweep.Assess(fixture, answer);
        results.Add(new
        {
            id = caseId,
            fixture.Question,
            mode,
            profile,
            pass,
            started,
            ended = DateTimeOffset.UtcNow,
            totalMs = clock.Elapsed.TotalMilliseconds,
            quality,
            error,
            answer,
            residentFailure = RelaisLocalModel.ResidentFailure,
            peakResidentBytes = RelaisLocalModel.ResidentPeakMemory,
            generations = measures
        });
        Console.WriteLine($"{mode} {pass} {caseId} {clock.Elapsed.TotalSeconds:F2}s ok={quality.Passed} error={error}");
        Save(false);
        return quality.Passed && error.Length == 0;
    }
    foreach (var id in caseIds) await Ask(id, "mesure");
    using var cancel = new CancellationTokenSource(750);
    var watch = Stopwatch.StartNew();
    bool cancelled = false;
    string exception = "";
    try { await local.WriteAsync(new(instructions, null, 2048), "Rédigez une longue explication des catégories de tickets fictifs.", cancel.Token); }
    catch (OperationCanceledException) { cancelled = true; }
    catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { exception = ex.GetType().Name; }
    var returnAfterMs = Math.Max(0, watch.Elapsed.TotalMilliseconds - 750);
    var recovered = await Ask(caseIds[0], "reprise");
    stops.Add(new { mode, cancelled, returnAfterMs, recovered, exception });
    Save(false);
}
await RelaisLocalModel.UnloadAsync();
Save(true);
