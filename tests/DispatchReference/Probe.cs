// Reference-only executable. All people, tickets and sites are fictitious.
using System.Text.Json;
using GlpiPilot.Core;
using Plan=GlpiPilot.Core.TechnicianPlanningService;
var day=new DateTime(2026,10,26);
var data=new ExtractionResult{
    Headers=["ID","Titre","Statut","Attribué à - Technicien","Lieu","Catégorie"],
    Rows=[
        ["41","Réseau","Nouveau","Alice; Bruno;ALICE","Nord","VPN"],
        ["42","Clavier","En attente","Alice","Ouest","Autre"],
        ["43","Écran","Résolu","Bruno","Nord","Matériel"],
        ["44","Imprimante","En cours","Chloé","Nord","Matériel"],
        ["45","WiFi","Nouveau","","Sud","VPN"],
        ["46","Borne","Non classé","Chloé","Est","VPN"]],
    Complete=true
};
var model=TechnicianWorkloadService.Calculate(data,new(),referenceTime:new DateTimeOffset(2026,10,26,12,0,0,TimeSpan.Zero));
if(model.Technicians.Count!=3)throw new InvalidDataException("Affectations de test non reconnues");
var alice=new TechnicianPreference{ActiveTarget=4,Favorite=true,DailyCapacityMinutes=450,EstimatedTicketMinutes=60,
    WorkPeriods=[new(){Day=DayOfWeek.Monday,StartMinute=600,EndMinute=840,CapacityMinutes=181}],
    CapacityDays=[new(){Date=day.AddDays(1),MorningMinutes=80}],PrimaryTerritories=["Nord"],Skills=["Réseau","Postes"],
    CategoryEstimates=[new(){Category="VPN",MinimumMinutes=10,Minutes=20,MaximumMinutes=40}]};
var bruno=new TechnicianPreference{EstimatedTicketMinutes=40,DailyCapacityMinutes=320,Skills=["Réseau"],BackupTerritories=["Nord"],UnavailableFrom=day.AddDays(1),UnavailableUntil=day.AddDays(2)};
var chloe=new TechnicianPreference{DailyCapacityMinutes=0,EstimatedTicketMinutes=50,Skills=["Postes"],PrimaryTerritories=["Sud"]};
var prefs=new TechnicianPreferences().With("Alice",alice).With("Bruno",bruno).With("Chloé",chloe);
var people=model.Technicians.Select(t=>new{t.Key,t.Name,t.Rows,t.ActiveCount,t.UnknownStatusCount,t.MultipleAssignmentCount,ratio=TechnicianWorkloadService.LoadPercentage(t,prefs.Get(t.Key).ActiveTarget)});
var tickets=data.Rows.Select((r,i)=>new DispatchTicket(r[0].PadLeft(64,'0'),r[0],r[1],r[4],r[5],TechnicianDashboardService.SplitTechnicians(r[3]).Select(TechnicianDashboardService.IdentityKey).ToArray(),i,i is 0 or 1 or 3 or 4)).ToArray();
var scenario=new DispatchScenario{Date=day};
var comparisons=new List<object>();
void Measure(){
    var loads=Plan.EstimateLoads(model,prefs,tickets,scenario).Select(t=>new{t.Technician,t.BeforeMinutes,t.AfterMinutes,t.CapacityMinutes,t.ProposedTickets,t.BeforeMinimumMinutes,t.BeforeMaximumMinutes,t.AfterMinimumMinutes,t.AfterMaximumMinutes});
    var list=new[]{"Réseau","Postes"}.SelectMany(skill=>new[]{0,4}.Select(i=>new{skill,i,rows=Plan.Recommend(tickets[i],model,prefs,day,[skill],scenario,tickets).Select(r=>new{r.TechnicianKey,r.AvailableForScenario,r.Score,r.EstimatedLoadMinutes,r.CapacityMinutes}).ToArray()})).ToArray();
    comparisons.Add(new{loads=loads.ToArray(),list});
}
Measure();
scenario.Assignments.Add(new(){TicketKey=tickets[0].Key,TicketId="41",TechnicianKey="BRUNO",EstimatedMinutes=90});
Measure();
scenario.Assignments.Add(new(){TicketKey=tickets[4].Key,TicketId="45",TechnicianKey="ALICE",EstimatedMinutes=30});
Measure();
var capacity=new[]{alice,bruno,chloe,new TechnicianPreference(),new TechnicianPreference{DailyCapacityMinutes=80,CapacityDays=[new(){Date=day,MorningMinutes=20}]}}.Select(p=>Enumerable.Range(0,4).Select(n=>{
    var d=day.AddDays(n);return new{am=Plan.CapacityForDate(p,d,"morning"),pm=Plan.CapacityForDate(p,d,"afternoon"),total=Plan.CapacityForDate(p,d),absent=Plan.IsUnavailable(p,d)};
}));
var coverage=Plan.CoverageMatrix(model,prefs,["Nord","Sud"],["Réseau","Postes"],day,2).Select(row=>new{row.Territory,row.Skill,date=row.Date.ToString("yyyy-MM-dd"),row.Period,row.Technicians,row.CapacityMinutes});
var split=new[]{"  Alice ; alice | Bob<br/>Chloé;Chloe\u0301","A|B;—;Aucun;Non affecté;0","  Du Pont, Alex  ;DU  PONT, ALEX ","Camille (21); Camille (22)","Chloé;Chloe","Alice\r\nBruno"}.Select(raw=>new{raw,names=TechnicianDashboardService.SplitTechnicians(raw)});
var reference=new{data.Headers,data.Rows,people,comparisons,capacity,coverage,split};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(reference,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
