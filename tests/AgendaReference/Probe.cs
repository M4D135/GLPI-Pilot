// Isolated .NET 10 reference, with synthetic appointments only.
using System.Text.Json;
using GlpiPilot.Core;
var at=new DateTimeOffset(2026,10,26,8,0,0,TimeSpan.Zero);
CalendarOccurrence Visit(int id,string state,int offset,int duration,string[] people,string[] tickets,string kind="intervention"){
    return new(){Key="event-"+id,Revision=id,Title="Essai "+id,TimeZoneId="UTC",StartUtc=at.AddMinutes(offset),EndUtc=at.AddMinutes(offset+duration),
        StartLocal=at.AddMinutes(offset).ToString("yyyy-MM-ddTHH:mm"),EndLocal=at.AddMinutes(offset+duration).ToString("yyyy-MM-ddTHH:mm"),
        State=state,ParticipantKeys=people.ToList(),Tickets=tickets.Select(n=>new CalendarTicketReference{Key="site-"+n,Id=n}).ToList(),Kind=kind};
}
var first=Visit(1,"planned",0,30,["A","B"],["101","102"]);
first.ReminderMinutes=15;
var visits=new[]{first,Visit(2,"done",30,90,["B"],["102"]),Visit(3,"cancelled",100,60,["C"],["103"]),Visit(4,"confirmed",130,60,["A"],[],"unavailability"),Visit(5,"planned",200,60,[],[])};
var summary=new int[][]{[],[0],[0,0],[1,2],[3,4],[0,1,2,3,4]}.Select(indices=>new{indices,expected=InterventionCalendarService.Summarize(indices.Select(i=>visits[i]))});
var file=InterventionCalendarService.ExportIcs(visits,createdAt:at);
var fields=new[]{"DTSTART:","DTEND:","STATUS:","SEQUENCE:","TRIGGER:","SUMMARY:"};
var keys=new[]{"https://one.example","https://two.example","https://one.example/other"}.Select(site=>{
    var ticket=new TicketReference("42",site+"/front/ticket.form.php?id=42");
    return new{site,key=WorkplaceStore.TicketKey(ticket),installation=ObjectIdentity.Installation(ticket.Url)};
});
var samples=new CalendarResource[]{
    new(){Key="alice",Label="Alice",TimeZoneId="UTC"},
    new(){Key="b",Label="B",TimeZoneId="UTC",WorkPeriods=[new(){Day=1,StartMinute=480,EndMinute=720,CapacityMinutes=120},new(){Day=1,StartMinute=720,EndMinute=780}]},
    new(){Key="c",Label="C",TimeZoneId="UTC",WorkPeriods=[new(){Day=1},new(){Day=1}]},
    new(){Key="d",Label="D",TimeZoneId="UTC",WorkPeriods=[new(){Day=7,CapacityMinutes=181}]},
    new(){Key="e",Label="E",TimeZoneId="UTC",CapacityDays=[new(){Date="2026-10-26",MorningMinutes=0}]},
    new(){Key="f",Label="F",TimeZoneId="UTC",CapacityDays=[new(){Date="2026-10-26"}]},
    new(){Key="g",Label="G",TimeZoneId="UTC",CapacityDays=[new(){Date="2026-10-26",MorningMinutes=60},new(){Date="2026-10-26",AfternoonMinutes=90}]},
    new(){Key="h",Label="H",TimeZoneId="UTC",CapacityDays=[new(){Date="2101-02-02",MorningMinutes=60}]},
    new(){Key="i",Label=" ",TimeZoneId="UTC"},
    new(){Key="j",Label="J",TimeZoneId="UTC",Active=false,TeamKeys=["tech"]},
};
var resources=samples.Select(item=>{
    bool valid=true;
    try{InterventionCalendarService.ValidateResource(item);}catch(InvalidDataException){valid=false;}
    return new{item=JsonSerializer.SerializeToElement(item,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}),valid,id=CalendarWorkspaceDocuments.ResourceId(item.Key)};
});
var result=new{summary,keys,resources,export=file.Split("\r\n").Where(line=>fields.Any(field=>line.StartsWith(field,StringComparison.Ordinal)))};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(result,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
