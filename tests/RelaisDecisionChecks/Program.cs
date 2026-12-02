using GlpiPilot.Core;

if (args.Length is not (1 or 3)) throw new ArgumentException("Pass the generated wad/relais folder and optionally --native /absolute/path/to/OpenVINO-C.");
var root = Path.GetFullPath(args[0]); var directory = Path.Combine(root,"decision");
using var engine = new RelaisDecisionEngine(root);
using var native = args is [_, "--native", var library] ? new RelaisDecisionOpenVino(library) : null;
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
double maxError = 0;
foreach (var (text, label) in cases)
{
    var result = await engine.ClassifyAsync(text, "cpu", default);
    if (result.Intent != label || result.Confidence is < 0.5 or > 1 || !result.Backend.StartsWith("CPU")) throw new Exception(text);
    if (native is null) continue;
    var vector = RelaisDecisionEngine.Features(text);
    var expected = RelaisDecisionEngine.CpuScores(weights,vector);
    var scores = native.Infer(directory,"CPU",vector);
    maxError = Math.Max(maxError, expected.Zip(scores,(a,b) => Math.Abs(a-b)).Max());
    if (RelaisDecisionEngine.Labels[Array.IndexOf(scores,scores.Max())] != label || maxError > 0.04) throw new Exception("OpenVINO divergence: " + text);
}
var auto = await engine.ClassifyAsync("La page suivante", "npu", default);
if (auto.Intent != "next" || auto.Backend != engine.Status().Backend) throw new Exception("Incorrect NPU backend/fallback status.");
if (auto.Backend.StartsWith("NPU") && !engine.Status().Devices.Any(d=>d.StartsWith("NPU"))) throw new Exception("False NPU claim.");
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
Console.WriteLine($"{cases.Length}/{cases.Length} held-out French requests classified. OpenVINO C parity: {(native is null ? "not requested" : "verified, max logit error "+maxError)}. NPU request: {auto.Backend}. Absence, corruption and cancellation verified.");
