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
for(int i=1;i<=60;i++){
    var row=Enumerable.Repeat("",source.Headers.Count).ToArray();
    row[0]=i.ToString();row[1]="Exercice "+i;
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
const string key="ALEX EXEMPLE";
var input=new TechnicianPreference{
    Favorite=true,ActiveTarget=8,Notes="  privé\r\nlocal  ",AvailabilityNote=" privé disponibilité ",
    Skills=new(){" Réseau ", "RÉSEAU", " Terrain"},PrimaryTerritories=new(){" Est "},BackupTerritories=new(){"Sud"},
    DailyCapacityMinutes=361,EstimatedTicketMinutes=60,UnavailableFrom=start.AddDays(1),UnavailableUntil=start.AddDays(2),
    WorkPeriods=new(){new(){Day=DayOfWeek.Friday,StartMinute=540,EndMinute=720,CapacityMinutes=150}},
    CapacityDays=new(){new(){Date=start,AfternoonMinutes=75}},
    CategoryEstimates=new(){new(){Category="Accès",MinimumMinutes=10,Minutes=20,MaximumMinutes=40}}
};
var p=new TechnicianPreferences().With(key,input).Get(key);
var shared=new SharedTechniciansDocument{Installation="https://simulation.glpi-pilot.invalid"};
shared.Technicians.Add(key,SharedTechnicianBusiness.From(p));
var payload=TeamWorkspaceBusinessDocuments.Payload(shared);
var local=new TechnicianPreference{ActiveTarget=20,Notes="Autre note",AvailabilityNote="Autre disponibilité",Skills=new(){"A"}};
var merged=TeamWorkspaceBusinessDocuments.Merge(new TechnicianPreferences().With(key,local),shared).Get(key);
string? error=null;
try{new TechnicianPreferences().With(key,new TechnicianPreference{DailyCapacityMinutes=1441});}
catch(InvalidDataException e){error=e.Message;}
var coverage=TechnicianPlanningService.CoverageMatrix(w,new TechnicianPreferences().With(key,p),new[]{"Est","Sud"},new[]{"Réseau","Sécurité"},start,2);
var result=new{coverage,input,normalized=p,payload,local,merged,error,capacity=Enumerable.Range(0,8).Select(i=>TechnicianPlanningService.CapacityForDate(p,start.AddDays(i))),
    unassigned=w.UnassignedRows,assigned=w.AssignedRows,multiple=w.MultipleAssignmentRows,
    workload=w.Technicians.OrderBy(t=>t.Key).Select(t=>new{t.Key,t.ActiveCount,t.PendingCount,t.HighCount,t.OverdueCount,t.OldCount,t.StaleCount,
       t.UnknownStatusCount,total=t.Rows.Length,active=t.Measures["active"].Rows,loadPercent=TechnicianWorkloadService.LoadPercentage(t,8)})};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
