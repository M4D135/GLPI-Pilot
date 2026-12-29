// Run from the isolated AssistantChecks project of the pinned 6.3.1 reference.
using GlpiPilot.Core;
using System.Text.Json;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
var start=new DateTime(2024,3,1);
var at=new DateTimeOffset(2024,3,1,16,0,0,TimeSpan.FromHours(1));
var names=new string[]{"Alex Exemple","Camille Exemple","Robin Exemple","Nora Exemple","Sacha Exemple","Lou Exemple"};
var source=new ExtractionResult{ Headers=new(){"ID","Titre","Statut","Dernière modification","Date d'ouverture","Priorité","Demandeur - Demandeur","Attribué à - Technicien","Catégorie","Suivis - Rédacteur","Tâches - Rédacteur","TTR + Progression","Statistiques - Délai de prise en compte","Type","Attribué à - Groupe de techniciens","Âge (jours)","Nombre de groupes","Nombre de rédacteurs","Description","Lieu","Date de résolution","Échéance","Solution"}, Complete=true, ExpectedTotal=60, ExtractedAt=at, Pages=1, Title="Exercice"};
// Only columns consumed by the workload calculator. No external records.
var cases=new[]{"Imprimante en attente","Connexion réseau intermittente","Préparer un poste d'accueil","Application de formation indisponible","Écran externe non détecté","Accès au dossier de formation"};
var categories=new[]{"Impression","Réseau > Connexion","Poste de travail > Installation","Poste de travail > Logiciel","Poste de travail > Matériel","Accès > Dossier partagé"};
for(int i=1;i<=60;i++){
    var row=Enumerable.Repeat("",source.Headers.Count).ToArray();
    row[0]=i.ToString();row[19]="Site exemple "+(char)('A'+i%4);
    row[1]=row[19]+" · "+cases[(i-1)%6]+" · cas fictif "+i;row[8]=categories[(i-1)%6];
    row[2]=new[]{"Nouveau","En cours (attribué)","En cours (planifié)","En attente","Résolu","Clos"}[i%6];
    row[3]=start.AddDays(-(i%2)).ToString("dd/MM/yyyy")+" 15:00";
    row[4]=start.AddDays(-(i%30+2)).ToString("dd/MM/yyyy")+" 09:00";
    row[5]=new[]{"Basse","Moyenne","Haute","Très haute"}[i%4];
    row[7]=row[10]=i%8==0?"":names[(i-1)%6];row[9]=names[(i-1)%6];
    row[21]=start.AddDays(i%9-4).ToString("dd/MM/yyyy")+" 17:00";
    source.Rows.Add(row);
}
var w=TechnicianWorkloadService.Calculate(source,new DashboardSettings(),referenceTime:at);
if(w.Technicians.Count!=6)throw new Exception("Six techniciens attendus.");

const string site="https://simulation.glpi-pilot.invalid";
TicketReference Ref(string id)=>new(id,$"{site}/front/ticket.form.php?id={id}");
var tickets=new List<DispatchTicket>();
foreach(var (r,i) in source.Rows.Select((r,i)=>(r,i))){
    if(DashboardService.Status(r[2])>=5) continue;
    tickets.Add(new(WorkplaceStore.TicketKey(Ref(r[0])),r[0],WorkplaceStore.DisplayTitle(r[1]),r[19],r[8],
        w.Technicians.Where(t=>t.Rows.Contains(i)).Select(t=>t.Key).ToArray(),i));
}
var first=tickets[0];
var second=tickets[1];
var pref=new TechnicianPreferences()
    .With("ALEX EXEMPLE",new TechnicianPreference{Skills=new(){"Réseau"},PrimaryTerritories=new(){first.Territory},DailyCapacityMinutes=300,
        EstimatedTicketMinutes=30,CategoryEstimates=new(){new(){Category=first.Category,MinimumMinutes=10,Minutes=20,MaximumMinutes=40}}})
    .With("CAMILLE EXEMPLE",new TechnicianPreference{Skills=new(){"Réseau"},BackupTerritories=new(){first.Territory},DailyCapacityMinutes=0,EstimatedTicketMinutes=20})
    .With("ROBIN EXEMPLE",new TechnicianPreference{Skills=new(){"Réseau"},EstimatedTicketMinutes=15,DailyCapacityMinutes=600});
var scenario=new DispatchScenario{Name="Formation du vendredi",Date=start,Assignments=new(){
    new(){TicketKey=first.Key,TicketId=first.Id,TechnicianKey="ROBIN EXEMPLE",EstimatedMinutes=45,Note="=exemple;\"réseau\""},
    new(){TicketKey=second.Key,TicketId=second.Id,TechnicianKey="ALEX EXEMPLE",EstimatedMinutes=25,Note="Transfert\nlocal"}}};
var doc=new SharedDispatchDocument{Installation=site,Scenario=scenario,References=new(){Ref(first.Id),Ref(second.Id)}};
var shared=TeamWorkspaceBusinessDocuments.Payload(doc);
var recommendations=TechnicianPlanningService.Recommend(first,w,pref,start,new[]{"Réseau"},scenario,tickets);
var loads=TechnicianPlanningService.EstimateLoads(w,pref,tickets,scenario);
var coverage=TechnicianPlanningService.Coverage(w,pref,tickets.Select(t=>t.Territory),start);
var catalog=tickets.ToDictionary(t=>t.Key);
var csvData=new ExtractionResult{ Headers=new(){"Ticket","Titre / couverture","Technicien proposé","Minutes prévues","Date du scénario","Nature","Note"},
    Rows=scenario.Assignments.Select(p=>new[]{p.TicketId,catalog[p.TicketKey].Title,p.TechnicianKey,p.EstimatedMinutes.ToString(),"2024-03-01","Proposition locale, non appliquée dans GLPI",p.Note}).ToList(),Complete=true};
var temp=Path.GetTempFileName();string csv;
try{ExportService.WriteCsv(csvData,temp,default);csv=Convert.ToBase64String(File.ReadAllBytes(temp));}finally{File.Delete(temp);}
string? Failure(Action action){try{action();}catch(InvalidDataException e){return e.Message;}throw new Exception("Le témoin invalide a été accepté.");}
doc.References[0]=Ref(second.Id);
var duplicate=Failure(()=>TeamWorkspaceBusinessDocuments.Payload(doc));
doc.References[0]=Ref(first.Id);scenario.Assignments[0].EstimatedMinutes=0;
var invalid=Failure(()=>TechnicianPlanningService.Validate(scenario));
scenario.Assignments[0].EstimatedMinutes=45;scenario.Date=new DateTime(2101,1,1);
var dateError=Failure(()=>TeamWorkspaceBusinessDocuments.Payload(doc));
source.SourceUrl=site+"/front/ticket.php";
var cities=new CitySettings{Enabled=true,TitleColumn="Titre",LocationColumn="Lieu"};
for(int i=0;i<4;i++){
    var label=((char)('A'+i)).ToString();
    var city=new CityDefinition{Id=(i+1).ToString("x32"),Name="Ville exemple "+label,Latitude=44+i*.08,Longitude=5+i*.06,TerritoryPath="Territoire fictif / Secteur "+label};
    cities.Cities.Add(city);
    cities.Sites.Add(new SiteDefinition{Id=(i+11).ToString("x32"),CityId=city.Id,Name="Site exemple "+label,Latitude=city.Latitude,Longitude=city.Longitude,Address="Adresse fictive de démonstration"});
}
var dashboard=new DashboardSettings();
var key=CityOverrideStore.SourceKey(source);var store=new CityOverrideStore();
var ids=new[]{"1","2"};
var correction=new CityTicketOverride{CityId=cities.Cities[0].Id,SiteId=cities.Sites[0].Id,Reason="Test local",Explicit=true};
var changed=store.WithBatch(correction,key,ids);
var gone=changed.WithBatch(null,key,ids);
object Project(CityOverrideStore rules){
  var report=CityDetectionService.Enrich(source,cities,dashboard,default,rules.Overrides);
  var plan=TourPlanningService.Create(TourPlanningService.Prepare(report,cities,dashboard),"",false);
  return new{items=report.Matches.OrderBy(m=>m.RowIndex).Take(4).Select(m=>new{m.RowIndex,m.CityName,m.SiteName,m.IsOverride}).ToArray(),
   indicators=new{visits=plan.Stops.Count,missing=plan.UnlocatedRows.Count,ambiguous=plan.AmbiguousRows.Count,km=plan.StraightLineDistanceKm}};
}
var terrain=new{before=Project(store),after=Project(changed),removed=Project(gone),duplicate=Failure(()=>store.WithBatch(correction,key,new[]{"1","1"}))};
var result=new{terrain,first,second,count=tickets.Count,prefs=pref.Technicians,shared,recommendations,loads,coverage,csv,duplicate,invalid,dateError};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
