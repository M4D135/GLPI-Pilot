using System.Text.Json;
using GlpiPilot.Core;

var folder=Directory.CreateTempSubdirectory("glpi-incidents-");
try
{
    var path=Path.Combine(folder.FullName,"journal.json");
    var service=new AlertService(path);
    var history=new List<object>();
    var rule=new AlertRule {Id="00000000000000000000000000000001",Name="File",MetricKey="active",
        Operator="gte",Threshold=2,ConsecutiveSamples=2,RecoveryThreshold=1,MinimumSample=1};
    void Reopen(string step,string error="")
    {
        service=new AlertService(path);
        history.Add(new {step,error, count=service.Document.Rules.Count,
            incidents=service.Document.Incidents.Select(i=>new {
                i.State,i.Active,i.Acknowledged,i.Evaluation,i.Occurrences,i.Value,
                rows=i.Rows.Count(),ids=i.ContributorIds,events=i.History.Select(h=>h.Action).ToArray(),
                resolution=i.History.LastOrDefault(h=>h.Action=="Résolution manuelle")?.Reason
            }).ToArray()});
    }
    void Read(int n)
    {
        var data=new ExtractionResult {
            Headers=["ID","Statut"],Rows=[["31","Nouveau"],["55","En attente"]],
            ExtractedAt=DateTimeOffset.UnixEpoch.AddMinutes(n),Complete=true,ExpectedTotal=2,
            Provenance=new(){SearchVerified=true,ScopeVerified=true,RunId=$"r{n}",
                RequestedUrl="https://example.invalid/front/ticket.php",ScopeFingerprint="scope"}};
        service.Evaluate(data,DashboardService.Calculate(data,new(),data.ExtractedAt));
        Reopen("r"+n);
    }
    service.SaveRules([rule]); Reopen("save");
    Read(1);Read(1);Read(2);
    var id=service.Document.Incidents.Single().Id;
    service.Acknowledge(id);Reopen("ack");
    service.Acknowledge(id);Reopen("ack");
    service.Snooze(id,TimeSpan.FromMinutes(60)); Reopen("snooze");
    try{service.Resolve(id," xx ");throw new Exception("Expected rejection");}
    catch(InvalidDataException e){Reopen("invalid",e.Message);}
    service.Resolve(id,"  Réparé sur place  "); Reopen("resolve");
    Read(3);Read(4);
    service.SaveRules([]); Reopen("remove");
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(history));
}
finally{folder.Delete(true);}
