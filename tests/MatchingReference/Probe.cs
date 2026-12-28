// Differential comparison of the two published, offline matching services.
using System.Text.Json;
using GlpiPilot.Core;
const string site="https://fixture.example/glpi/front/";
var at=DateTimeOffset.UnixEpoch;
var headers=new List<string>{"ID","Titre","Statut","Catégorie","Ville","Équipement"};
var first=new List<string[]>{
    new[]{"10","Accès VPN 42 !","Nouveau","Réseau","Évry","PC-11"},
    new[]{"11","Acces vpn 42","Clos","Réseau","Evry","PC-12"},
    new[]{"12","VPN 42 accès","Clos","Autre","Paris","PC-11"},
    new[]{"13","VPN 42","En cours","","Evry",""},
    new[]{"14","Accès VPN 43","Clos","Réseau","","PC-13"},
    new[]{"15","Accès VPN 42","En attente","Autre","Paris","PC-14"},
    new[]{"16","Carte réseau","Résolu","","Lyon","PC-11"},
    new[]{"17","Le ticket de la demande","Nouveau","","",""},
    new[]{"18","Connexion accès VPN 42 impossible","Clos","Réseau","Paris","PC-15"}
};
var second=new List<string[]>{
    new[]{"10","Accès VPN 42","Clos","Réseau","Évry","PC-11"},
    new[]{"11","Accès VPN 42","Clos","Réseau","Évry","PC-12"},
    new[]{"16","Carte réseau","Résolu","Autre","Lyon","PC-11"},
    new[]{"19","Câble neuf","En cours","Réseau","Lyon","PC-11"}
};
ExtractionResult Data(List<string[]> rows,int day)=>new(){Headers=headers,Rows=rows,Complete=true,ExpectedTotal=rows.Count,Title="Relevé",SourceUrl=site+"ticket.php",ExtractedAt=at.AddDays(day)};
var a=Data(first,0);var b=Data(second,1);
var cases=new List<object>();
foreach(var n in new[]{"10","11","12","13","14","15","16","17","18","99"}){
    var target=new TicketReference(n,site+"ticket.form.php?id="+n);
    var result=TicketIntelligenceService.Analyze(new(){Ticket=target},a,new());
    var history=TicketRecurrenceService.Analyze(target,new TicketRecurrenceSource[]{new(a,new(),"A"),new(b,new(),"B")});
    cases.Add(new{n,result.Available,result.ComparedRows,related=result.Related.Select(r=>new{r.Id,r.Score,r.Relationship,r.SourceIndex}).ToArray(),
        history.Sources,history.DistinctTickets,history.RepeatedObservations,observations=history.Incidents.Select(i=>new{i.Id,i.Title,i.Equipment,i.Category,i.Observations}).ToArray()});
}
File.WriteAllText(args[0],JsonSerializer.Serialize(new{first,second,cases},new JsonSerializerOptions(JsonSerializerDefaults.Web)));
Console.WriteLine($"{cases.Count} targets, {first.Count} live rows, {second.Count} follow-up rows.");
