// Run from the isolated AssistantChecks project of the pinned 6.3.1 reference.
using GlpiPilot.Core;
using System.Text.Json;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
var start=new DateTime(2024,3,1);
var at=new DateTimeOffset(2024,3,1,16,0,0,TimeSpan.FromHours(1));
var names=new string[]{"Alex Exemple","Camille Exemple","Robin Exemple","Nora Exemple","Sacha Exemple","Lou Exemple"};
var source=new ExtractionResult{ Headers=new(){"ID","Titre","Statut","Dernière modification","Date d'ouverture","Priorité","Demandeur - Demandeur","Attribué à - Technicien","Catégorie","Suivis - Rédacteur","Tâches - Rédacteur","TTR + Progression","Statistiques - Délai de prise en compte","Type","Attribué à - Groupe de techniciens","Âge (jours)","Nombre de groupes","Nombre de rédacteurs","Description","Lieu","Date de résolution","Échéance","Solution"}, Complete=true, ExpectedTotal=60, ExtractedAt=at, Pages=1, Title="Exercice"};
// Same 60 synthetic records as the planning exercise. No external records.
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
var cities=new CitySettings{Enabled=true,TitleColumn="Titre",LocationColumn="Lieu"};
for(int i=0;i<4;i++){
    var label=((char)('A'+i)).ToString();
    var city=new CityDefinition{Id=(i+1).ToString("x32"),Name="Ville exemple "+label,Latitude=44+i*.08,Longitude=5+i*.06,TerritoryPath="Territoire fictif / Secteur "+label};
    cities.Cities.Add(city);
    cities.Sites.Add(new SiteDefinition{Id=(i+11).ToString("x32"),CityId=city.Id,Name="Site exemple "+label,Latitude=city.Latitude,Longitude=city.Longitude,Address="Adresse fictive de démonstration"});
}
var dashboard=new DashboardSettings();
source.SourceUrl="https://terrain.example.invalid/glpi/front/ticket.php";
var ctx=TourPlanningService.Prepare(CityDetectionService.Enrich(source,cities,dashboard),cities,dashboard,at);
var plan=TourPlanningService.Create(ctx);
var day=new DateOnly(2024,3,4);
var t=ScheduledTourService.Create(ctx,[0,1,2,4],"Essai",day,"Alex Exemple");
t.TimeZoneId="UTC";t.StartTime="09:00";t.EndTime="13:00";t.ReturnMinutes=10;
t.Stops[0].Earliest="09:40";t.Stops[1].Latest="11:00";t.Stops[1].DurationMinutes=35;
t.Stops[2].Date="2024-03-05";
var comparison=ScheduledTourService.CompareFacts(t,ctx);
var book=new ScheduledTourStore().With(t);
var moved=ScheduledTourService.Move(t,t.Stops[0].Id,1);
var result=new {
 selected=plan.SelectedRows,plan.ExcludedCompletedCount,
 cities=plan.Stops.Select(s=>new{s.CityId,s.CityName,s.Count,s.ActiveCount,s.HighPriorityCount,s.OverdueCount}),
 points=cities.Sites.Select(s=>ScheduledTourService.PointFor(ctx,"site:"+s.Id)),
 stops=t.Stops.Select(s=>new{s.TicketIds,s.SiteId,s.CityId,s.TechnicianKey}),
 moved=moved.Stops.Select(s=>s.TicketIds),
 comparison,
 schedule=new[]{0,5,25,26,60,180,1440}.Select(delay=>{
 var run=delay==0?ScheduledTourService.Calculate(t,ctx):ScheduledTourService.SimulateDeparture(t,ctx,t.Stops[0].Id,delay,default);
 return new{delay,visits=run.Visits.OrderBy(v=>v.Number).Select(v=>new{v.Number,v.Start,v.Arrival,v.Finish,v.WaitMinutes,v.Late,v.DueExceeded,v.TravelMinutesUsed}),
 loads=run.Technicians.OrderBy(v=>v.Date).Select(v=>new{v.Date,v.Stops,v.Tickets,v.InterventionMinutes,v.TravelMinutes,v.WaitMinutes,v.Finish,v.OutsideDay})};
 }),
 days=new[]{0,1,2}.Select(i=>book.ForDate(day.AddDays(i)).Select(g=>new{g.TechnicianKey,g.TicketIds,g.StartTime,g.EndTime,g.Name,g.State})),
 reconciliation=ScheduledTourService.Reconcile(t,ctx).Select(x=>new{x.TicketId,x.State,x.SourceIndex,x.Completed,x.Changed,x.CurrentPlaceKey})
};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
