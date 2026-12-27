using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

var folder = Path.GetDirectoryName(args[0])!;
var path = Path.Combine(folder, "alerts.json");
var service = new AlertService(path);
const string id = "00000000000000000000000000000001";
var rule = new AlertRule { Id = id, Name = "File", MetricKey = "active", Operator = "gte", Threshold = 2,
    RecoveryThreshold = 1, ConsecutiveSamples = 2 };
string Error(Action action)
{
    try { action(); return ""; }
    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return ex.Message; }
}
var ops = new[] { "alerts.get", "alerts.measures", "alerts.rules", "alerts.evaluate", "alerts.acknowledge",
    "alerts.snooze", "alerts.resolve", "alerts.rows", "update.policy", "update.state", "assistant.ask", "relais.harness.status", "relais.memory.list", "relais.memory.save", "relais.memory.forget.preview", "relais.memory.forget" };
var rights = (from role in new[] {"user", "tech", "admin"} from name in ops
              select new { role, name, error = Error(() => new Rights(role == "user").Check(name)) }).ToArray();
var errors = new[] { Error(() => service.SaveRules([rule, rule])),
    Error(() => service.SaveRules([new() { Name = " " }])),
    Error(() => service.SaveRules([new() { RecoveryThreshold = 0 }])),
    Error(() => service.SaveRules(Enumerable.Repeat(rule, 51))),
    Error(() => service.Resolve("missing", " a ")),
    Error(() => new UpdatePolicy { RequireSignature = true }.Validate()),
    Error(() => new UpdatePolicy { TrustedPublisherSha256 = new string('g', 64) }.Validate()),
    Error(() => new UpdatePolicy { RequireSignature = true, TrustedPublisherSha256 = new string('A', 64) }.Validate()) };
var trust = (from required in new[] { false, true }
             from publisher in new[] { "", new string('A', 64) }
             from status in new[] { "Valid", "NotSigned", "Unavailable", "Invalid" }
             from cert in new[] { "", new string('a',64), new string('B',64), "bad" }
             select new {required,publisher,status,cert,error=Error(() => UpdateService.ValidateTrust(
                new(status,"test",cert),new(){RequireSignature=required,TrustedPublisherSha256=publisher}))}).ToArray();
var vocabulary = new[] { ("  « Réseau  ». ", "liaison locale"), ("Réseau", "reseau"), ("", "sens"),
    ("T", new string('a', 81)), ("VPN", "réseau privé virtuel"), ("PC", "ordinateur") }.Select(pair => {
    RelaisMemoryItem? saved = null;
    string error = Error(() => saved = RelaisMemoryRules.Checked(new() { Kind=RelaisMemoryItem.Vocabulary,
        Installation="site",Term=pair.Item1,Meaning=pair.Item2 }));
    return new { term=pair.Item1,meaning=pair.Item2,error,display=saved?.Text,identity=saved==null?null:RelaisMemoryRules.Identity(saved) };
}).ToArray();
var harness = new List<object>();
using (AppPaths.EnterSimulation(Path.Combine(folder, "GLPI-Pilot-Simulation-Alerts")))
{
    var home=RelaisHarnessComponent.Root;
    var dir=Path.Combine(home,"opencode-"+RelaisHarnessComponent.Version);
    Directory.CreateDirectory(dir);
    // Inert bytes only, no executable code. IsInstalled checks the receipt and size, not executable trust.
    File.WriteAllBytes(Path.Combine(dir,"opencode.exe"),new byte[9]);
    var receipt=new RelaisHarnessComponent.Receipt(RelaisHarnessComponent.Version,
        RelaisHarnessComponent.Published.Sha256,9,RelaisHarnessComponent.ExecutableSha256);
    foreach(var item in new[]{receipt,receipt with {Version="x"},receipt with {Bytes=8},receipt with {Archive="other"},receipt with {Sha256="other"}})
    foreach(var settings in new[]{("",false),("2.4.2",false),("2.4.2",true),("old",false)})
    {
        File.WriteAllText(Path.Combine(dir,"recu.json"),JsonSerializer.Serialize(item));
        File.WriteAllText(Path.Combine(home,"actif"),settings.Item1);
        string off=Path.Combine(home,"desactive");
        if(settings.Item2) File.WriteAllText(off,""); else if(File.Exists(off)) File.Delete(off);
        harness.Add(new {receipt=item,accepted=settings.Item1,disabled=settings.Item2,
            installed=RelaisHarnessComponent.IsInstalled,enabled=RelaisHarnessComponent.Enabled});
    }
}
var history = new List<object>();
void Record(string action, int created = 0)
{
    history.Add(new { action, created, incidents = service.Document.Incidents.Select(i =>
        new { i.State, i.Evaluation, i.Occurrences, i.Value, i.Rows, i.ContributorIds, i.NewContributorIds,
              i.NewContributorCount, actions = i.History.Select(h => h.Action).ToArray() }).ToArray(),
        suspended = service.Document.SourceNotices.Count });
}
ExtractionResult Source(int n, bool complete, params string[] labels) => new() {
    Headers = ["ID", "Statut"], Rows = labels.Select((s, i) => new[] { (i+10).ToString(), s }).ToList(),
    ExtractedAt = DateTimeOffset.UnixEpoch.AddMinutes(n), Complete = complete, ExpectedTotal = labels.Length,
    Provenance = new() { SearchVerified = true, ScopeVerified = true, RunId = $"r{n}",
        RequestedUrl = "https://example.invalid/front/ticket.php", ScopeFingerprint = "scope" } };
void Run(int n, int active, bool complete = true)
{
    var data = Source(n, complete, Enumerable.Repeat("Nouveau", active).Append("Clos").ToArray());
    Record("r"+n, service.Evaluate(data, DashboardService.Calculate(data, new(), data.ExtractedAt)));
}
var labels = new[] { "Nouveau", "En cours (attribué)", "planned", "En attente", "5", "Clôturé", "autre", "" };
var keys = new[] { "total", "active", "new", "processing", "pending", "resolved", "closed", "unknown-status", "completed-share" };
var measures = new[] {labels, ["?"], Array.Empty<string>()}.Select(set => {
    var data = Source(0, true, set);
    var snapshot = DashboardService.Calculate(data, new(), data.ExtractedAt);
    return new { labels = set, metrics = keys.Select(k => snapshot.Metric(k)!).Select(m =>
        new {m.Key, m.Value, sample = m.Sample ?? snapshot.RowCount, m.Rows}).ToArray() };
}).ToArray();
service.SaveRules([rule]);
Run(1,2); Run(1,2); Run(2,3); Run(3,4);
var incident = service.Document.Incidents.Single().Id;
service.Acknowledge(incident); Record("ack");
service.Snooze(incident, TimeSpan.FromMinutes(60)); Record("snooze");
Run(4,1); Run(5,0,false); Run(6,0);
Run(7,2); Run(8,3);
service.Resolve(service.Document.Incidents.Last().Id, "Résolu"); Record("resolve");
foreach (var mode in new[] { "delta", "percent" }) {
    rule.EvaluationMode = mode; rule.ConsecutiveSamples = 1; rule.RecoveryThreshold = null;
    rule.Threshold = mode == "delta" ? 1 : 50;
    service.SaveRules([rule]);
    int start = mode == "delta" ? 10 : 20;
    Run(start,0); Run(start+1,2); Run(start+2,3);
    service.SaveRules([]); Record("remove");
}
var (store, installation) = await RelaisQualityChecks.OpenAsync(Path.Combine(folder, "cold"), new([], []));
var given = Peril.Sentences[0];
const string question = "J'ai envoyé les identifiants du serveur de fichiers à la personne qui se présentait comme l'hébergeur.";
var warnings = new List<string>();
foreach (var who in new[] { Access.Technician, Access.Requester })
{
    var first = await AssistantAnswer.AskAsync(store, new(installation, question, who), new()
    {
        Sheets = RelaisSheets.All, Vector = (_, _) => Task.FromResult(RelaisShippedVectors.Of(given)),
        Leaning = (sense, _) => Task.FromResult(Peril.Leaning(sense, RelaisShippedVectors.OfAll(Peril.Sentences, sense.Length))),
        Write = (_, _, _, _) => Task.FromResult("UTILES : aucun\nCONSEIL : Comparez avec un autre poste."),
        Rank = (_, passages, _) => Task.FromResult<float[]?>([.. passages.Select(passage => passage == given ? .98f : -9f)])
    }, "balanced", CancellationToken.None);
    if (string.IsNullOrWhiteSpace(first.View.Warning)) throw new Exception("Avertissement absent");
    warnings.Add(first.View.Warning);
}
int indexed = RelaisSheets.All.Count(s => RelaisShippedVectors.Of(s.VectorText)?.Any(b => b != 0) == true);
if (indexed != 213) throw new Exception($"Catalogue inattendu {indexed}");
File.WriteAllBytes(args[0], JsonSerializer.SerializeToUtf8Bytes(new { pin=args[1], rights, errors, trust, vocabulary, harness, measures, history,
    cold = new { indexed, question, warnings, sentences=Peril.Sentences,
        leaning=Peril.Leaning(RelaisShippedVectors.Of(given)!, RelaisShippedVectors.OfAll(Peril.Sentences,1024)) } }, new JsonSerializerOptions { WriteIndented = true }));
