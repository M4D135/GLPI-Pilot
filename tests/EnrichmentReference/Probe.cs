// Isolated run of the published 6.3.1 planner and outcome classifier.
using GlpiPilot.Core;
using System.Text.Json;

TicketReference Row(int id)=>new(id.ToString(),"https://glpi.invalid/support/front/ticket.form.php?id="+id);
var source = new[]{Row(42),Row(7),Row(42),Row(11),Row(23),Row(17)};
var plans=new List<object>();
foreach (var (n,priority) in new[]{(1,0),(2,23),(5,0),(100,7),(0,0),(101,0)}) {
    string error="";string[] ids=[];
    try { ids=TicketEnrichmentService.Plan(source,n,priority>0?WorkplaceStore.TicketKey(Row(priority)):"").Select(t=>t.Id).ToArray(); }
    catch(InvalidDataException e){error=e.Message;}
    plans.Add(new{limit=n,priority,ids,error});
}
var reads=await TicketEnrichmentService.ExecuteAsync(TicketEnrichmentService.Plan(source,100),(t,ct)=>{
    if(t.Id=="17")throw new InvalidOperationException("Indisponible");
    var d = new TicketDetailResult {Ticket=t,ReadAt=DateTimeOffset.UnixEpoch};
    var s = new TicketDetailSection{Kind="fields"};
    if(t.Id=="42")s.Data.Rows.AddRange([new[]{"État","Nouveau"},new[]{"Status","Nouveau"}]);
    if(t.Id=="7")s.Data.Rows.AddRange([new[]{"Statut","En cours"},new[]{"Status","Clos"}]);
    if(t.Id=="11")s.Data.Rows.Add(["Service","Réseau"]);
    if(t.Id=="23")d.Ticket=Row(99);
    d.Sections.Add(s); return Task.FromResult(d);
});
var cancelled=await TicketEnrichmentService.ExecuteAsync(source.Take(2),(_,_)=>throw new Exception("inattendu"),ct:new CancellationToken(true));
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{plans,reads,cancelled})+"\n");
