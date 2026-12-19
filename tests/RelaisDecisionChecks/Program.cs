using GlpiPilot.Core;

if (args is ["--native-check-worker", var folder, var libraryFile, var device])
{
    Environment.ExitCode = RelaisDecisionWorker.ServeNative(folder,libraryFile,device);
    return;
}
if (args is ["--worker-exits"]) { Environment.ExitCode = 86; return; }
if (args is ["--inference-exits"]) { RelaisDecisionWorker.Serve(["NPU.0"],_ => { Environment.Exit(86); return []; }); return; }
if (args is ["--inference-blocks"]) { RelaisDecisionWorker.Serve(["NPU.0"],_ => { Thread.Sleep(Timeout.Infinite); return []; }); return; }
if (args is ["--inference-works"]) { RelaisDecisionWorker.Serve(["NPU.0"],_ => [0,0,10,0,0,0,0]); return; }

if (args.Length is not (1 or 3)) throw new ArgumentException("Pass the generated wad/relais folder and optionally --native /absolute/path/to/OpenVINO-C.");
var root = Path.GetFullPath(args[0]); var directory = Path.Combine(root,"decision");
using var engine = new RelaisDecisionEngine(root, (model,ct) => OperatingSystem.IsWindows()
    ? RelaisDecisionWorker.Start(["--native-check-worker", model, Path.Combine(model,"runtime","openvino_c.dll"), "NPU"],ct) : null);
Console.WriteLine("Vérification CPU du classifieur et du graphe OpenVINO dans des processus distincts.");
using var native = args is [_, "--native", var library] ? RelaisDecisionWorker.Start(["--native-check-worker", directory, library, "CPU"],default) : null;
var cases = new (string Text,string Label)[] {
    ("Quels tickets sont ouverts pour le réseau ?", "search"), ("Tickets urgents de la semaine", "search"),
    ("Lis la fiche du ticket 71820", "read"), ("Donne le détail du ticket numéro 50", "read"),
    ("Montre la page suivante", "next"), ("Encore des résultats pour la même recherche", "next"),
    ("Quel correctif a résolu les pannes de VPN ?", "solutions"), ("Connais-tu un cas résolu dans l’historique ?", "solutions"),
    ("Quels modules sont visibles dans mon profil ?", "modules"), ("Liste les rubriques du menu GLPI", "modules"),
    ("Donne la liste des imprimantes du parc", "objects"), ("Cherche les ordinateurs du bâtiment A", "objects"),
    ("Je ne comprends pas, peux-tu préciser ?", "clarify"), ("Bonjour merci", "clarify")
};
var weights = File.ReadAllBytes(Path.Combine(directory,"intent.bin")).Chunk(4).Select(b => BitConverter.ToSingle(b)).ToArray();
double maxError = 0; int compared = 0; bool unsupported = false;
foreach (var (text, label) in cases)
{
    var result = await engine.ClassifyAsync(text, "cpu", default);
    if (result.Intent != label || result.Confidence is < 0.5 or > 1 || !result.Backend.StartsWith("CPU")) throw new Exception(text);
    if (native is null || unsupported) continue;
    var vector = RelaisDecisionEngine.Features(text);
    var expected = RelaisDecisionEngine.CpuScores(weights,vector);
    float[] scores;
    // The CPU plugin is only a reference for this check: the application ships the NPU plugin alone. Some hosted runners refuse one of
    // its instructions (0xC000001D). That single fault leaves the comparison undone, and says so; any other one still fails the check.
    try { scores = native.Infer(vector,default); }
    catch (IOException error) when (error.Message.Contains("0xC000001D",StringComparison.Ordinal))
    {
        unsupported = true;
        Console.WriteLine($"::warning::Parité OpenVINO non vérifiée : le processeur de cette machine refuse une instruction du plugin CPU ({Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}), {compared}/{cases.Length} requêtes comparées.");
        continue;
    }
    compared++;
    maxError = Math.Max(maxError, expected.Zip(scores,(a,b) => Math.Abs(a-b)).Max());
    if (RelaisDecisionEngine.Labels[Array.IndexOf(scores,scores.Max())] != label || maxError > 0.04) throw new Exception("OpenVINO divergence: " + text);
}
Console.WriteLine($"Parité CPU terminée sur {compared}/{cases.Length} requêtes. Vérification du runtime NPU livré.");
var auto = await engine.ClassifyAsync("La page suivante", "npu", default);
if (auto.Intent != "next" || auto.Backend != engine.Status().Backend) throw new Exception("Incorrect NPU backend/fallback status.");
if (auto.Backend.StartsWith("NPU") && !engine.Status().Devices.Any(d=>d.StartsWith("NPU"))) throw new Exception("False NPU claim.");
foreach (string phase in new[] {"--worker-exits","--inference-exits"})
{
    int launches=0;
    using var failed = new RelaisDecisionEngine(root, (_,ct) => { launches++;return RelaisDecisionWorker.Start([phase],ct); });
    for (int attempt=0;attempt<2;attempt++)
    {
        var fallback=await failed.ClassifyAsync("La page suivante","npu",default);
        if (fallback.Intent!="next" || !fallback.Backend.StartsWith("CPU") || launches!=1) throw new Exception("Panne native sans repli CPU durable.");
    }
}
Console.WriteLine("Arrêt du processus natif pendant la détection et pendant l’inférence : repli CPU vérifié, aucune relance par question.");
int healthyStarts=0;
using (var simulated = new RelaisDecisionEngine(root, (_,ct) => { healthyStarts++;return RelaisDecisionWorker.Start(["--inference-works"],ct); }))
{
    for (int i=0;i<3;i++)
        if (!(await simulated.ClassifyAsync("Page suivante","npu",default)).Backend.StartsWith("NPU")) throw new Exception("Le processus de test a été perdu.");
    if (healthyStarts!=1) throw new Exception("Un processus a été relancé par question.");
}
using (var blocked = new RelaisDecisionEngine(root, (_,ct) => RelaisDecisionWorker.Start(["--inference-blocks"],ct)))
{
    blocked.Status(); // Finish startup before cancelling a blocked read.
    using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
    try { await blocked.ClassifyAsync("Page suivante","npu",timeout.Token).WaitAsync(TimeSpan.FromSeconds(4)); throw new Exception("Blocage non annulé."); }
    catch (OperationCanceledException) when(timeout.IsCancellationRequested) { }
    if((await blocked.ClassifyAsync("Page suivante","cpu",default)).Intent!="next") throw new Exception("Le parent ne répond plus.");
}
Console.WriteLine("Processus réutilisé pour trois questions et inférence bloquée annulée sans arrêter le parent.");
using var cancel = new CancellationTokenSource(); cancel.Cancel();
try { await engine.ClassifyAsync("Suite", cancel.Token); throw new Exception("Cancellation ignored."); } catch (OperationCanceledException) { }
var tmp = Path.Combine(Path.GetTempPath(),"Relais-decision-checks-"+Guid.NewGuid().ToString("N"));
try
{
    var invalid = Directory.CreateDirectory(Path.Combine(tmp,"decision")).FullName;
    using var missing = new RelaisDecisionEngine(tmp);
    var answer = await missing.ClassifyAsync("Montre les suivants",default);
    if (answer.Intent.Length != 0 || answer.Backend != "Indisponible") throw new Exception("Missing model falsely active.");
    foreach (var name in new[] {"intent.bin","intent.xml","intent.json"}) File.Copy(Path.Combine(directory,name),Path.Combine(invalid,name));
    var bin = Path.Combine(invalid,"intent.bin"); var bytes = File.ReadAllBytes(bin); bytes[42] ^= 0x7f; File.WriteAllBytes(bin,bytes);
    if ((await missing.ClassifyAsync("Montre les suivants",default)).Intent.Length != 0) throw new Exception("Tampered model accepted.");
}
finally { Directory.Delete(tmp,true); }
Console.WriteLine($"{cases.Length}/{cases.Length} held-out French requests classified. OpenVINO C parity: {(native is null ? "not requested" : unsupported ? "NOT VERIFIED on this processor" : "verified, max logit error "+maxError)}. NPU request: {auto.Backend}. Absence, corruption and cancellation verified.");
