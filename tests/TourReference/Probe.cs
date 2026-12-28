// Standalone probe for the pinned Core. Filesystem output is the fixture only.
using System.Text.Json;
using GlpiPilot.Core;
var cities=new CitySettings{Cities=[new(){Id=new string('1',32),Name="Paris",Latitude=48.85,Longitude=2.35},new(){Id=new string('2',32),Name="Lyon",Latitude=45.76,Longitude=4.83},new(){Id=new string('3',32),Name="Nice",Latitude=43.7,Longitude=7.26}]};
var data=new ExtractionResult{
 Headers=["ID","Titre","Statut","Lieu","Attribué à - Technicien"],
 Rows=[["101","Paris écran","Nouveau","Paris","Alice"],["102","Lyon réseau","Nouveau","Lyon","Bob"],["103","Nice réseau","Nouveau","Nice","Alice"],["104","Paris vidéo","Nouveau","Paris","Bob"]],
 Complete=true,SourceUrl="https://terrain.example.invalid/glpi/front/ticket.php",ExtractedAt=new DateTimeOffset(2026,10,25,12,0,0,TimeSpan.Zero)};
var settings=new DashboardSettings();
TourPlanningContext Context()=>TourPlanningService.Prepare(CityDetectionService.Enrich(data,cities,settings),cities,settings,data.ExtractedAt);
var context=Context();
var day=new DateOnly(2026,10,26);
var t=ScheduledTourService.Create(context,[0,1,2,3,1],"Essai",day,"Alice");
t.TimeZoneId="UTC";t.StartTime="09:00";t.EndTime="13:00";t.ReturnMinutes=10;
t.Stops[0].Earliest="09:40";t.Stops[1].Latest="11:00";t.Stops[1].DurationMinutes=35;
t.Stops[2].Date="2026-10-27";
var now=new DateTimeOffset(2026,10,28,12,0,0,TimeSpan.Zero);
static bool Valid(Action action){try{action();return true;}catch(Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException){return false;}}
var plan=new[]{0,5,25,26,60,180,1440}.Select(delay=>{
 var s=delay==0?ScheduledTourService.Calculate(t,context):ScheduledTourService.SimulateDeparture(t,context,t.Stops[0].Id,delay,default);
 int Clock(DateTime d)=>(int)(d-day.ToDateTime(TimeOnly.MinValue)).TotalMinutes;
 return new{delay,visits=s.Visits.OrderBy(v=>v.Number).Select(v=>new[]{Clock(v.Arrival),Clock(v.Start),Clock(v.Finish),v.WaitMinutes,v.Late?1:0}),loads=s.Technicians.OrderBy(v=>v.Date).Select(v=>new[]{v.Stops,v.Tickets,v.InterventionMinutes,v.TravelMinutes,v.WaitMinutes,Clock(v.Finish),v.OutsideDay?1:0})};
}).ToArray();
var moves=new[]{(0,-1,false),(1,1,false),(2,1,false),(1,-1,true),(0,1,true),(1,0,false)}.Select(m=>{
 var c=t.Copy();c.Stops[0].Locked=m.Item3;ScheduledTour? moved=null;
 bool ok=Valid(()=>moved=ScheduledTourService.Move(c,c.Stops[m.Item1].Id,m.Item2));
 return new{index=m.Item1,delta=m.Item2,locked=m.Item3,ok,order=moved?.Stops.Select(s=>s.TicketIds.First())};
}).ToArray();
ScheduledTour Change(ScheduledTour a,string target,string reason="Test")=>ScheduledTourService.Transition(a,context,target,reason,now);
var ready=Change(t,"ready");
var done=Change(ready,"done");
var copy=ScheduledTourService.Duplicate(done,"Copie");
var dist=ScheduledTourService.Distribute(t,["Alice","Bob"]);
var store=new ScheduledTourStore().With(t);
var windows=new[]{("2026-03-28","02:15"),("2026-03-29","02:15"),("2026-03-30","02:15"),("2026-10-25","02:15"),("2026-10-26","02:15"),("2026-12-24","09:15")}.Select(x=>{
 var sample=ScheduledTourService.Create(context,[0],"Équipe",DateOnly.ParseExact(x.Item1,"yyyy-MM-dd"),"Alice");
 sample.TimeZoneId="Romance Standard Time";sample.StartTime=x.Item2;sample.Stops[0].TravelMinutes=0;
 string content="";
 var ok=Valid(()=>content=ScheduledTourService.ToCalendar(ScheduledTourService.Calculate(sample,context),now));
 return new{date=x.Item1,start=x.Item2,ok,times=content.Split("\r\n").Where(s=>s.StartsWith("DTSTART:")||s.StartsWith("DTEND:"))};
}).ToArray();
var output=new{
 windows,
 data.Headers,data.Rows,groups=t.Stops.Select(s=>s.TicketIds),plan,moves,
 distributed=dist.Stops.Select(s=>s.TechnicianKey),
 states=new[]{Valid(()=>Change(t,"done")),Valid(()=>Change(t,"ready","")),Valid(()=>Change(t,"ready")),Valid(()=>Change(ready,"ready")),Valid(()=>Change(ready,"done")),Valid(()=>Change(done,"ready")),Valid(()=>Change(done,"draft")),Valid(()=>ScheduledTourService.Transition(ready,context,"done","Test",now.AddDays(-4)))},
 copy=new{copy.State,history=copy.StateHistory.Count,newId=copy.Id!=done.Id,newStops=!copy.Stops.Any(s=>done.Stops.Any(x=>x.Id==s.Id))},
 dates=new[]{0,1,2}.Select(i=>store.ForDate(day.AddDays(i)).SelectMany(g=>g.TicketIds)),
 limits=new[]{-1,0,1,1440,1441}.Select(m=>{var a=t.Copy();a.Stops[0].DurationMinutes=m;var b=t.Copy();b.Stops[0].TravelMinutes=m;return new{m,duration=Valid(a.Validate),travel=Valid(b.Validate)};}).ToArray(),
};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(output,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
