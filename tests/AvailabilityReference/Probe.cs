// Isolated .NET 10 reference, with synthetic appointments only.
using System.Text.Json;
using GlpiPilot.Core;
var at=new DateTimeOffset(2026,10,26,8,0,0,TimeSpan.Zero);
CalendarOccurrence Visit(int id,string state,int offset,int duration,string[] people,string[] tickets,string kind="intervention"){
    return new(){Key="event-"+id,Revision=id,Title="Essai "+id,TimeZoneId="UTC",StartUtc=at.AddMinutes(offset),EndUtc=at.AddMinutes(offset+duration),
        StartLocal=at.AddMinutes(offset).ToString("yyyy-MM-ddTHH:mm"),EndLocal=at.AddMinutes(offset+duration).ToString("yyyy-MM-ddTHH:mm"),
        State=state,ParticipantKeys=people.ToList(),Tickets=tickets.Select(n=>new CalendarTicketReference{Key="site-"+n,Id=n}).ToList(),Kind=kind};
}
var existing=Visit(1,"planned",0,30,["A","B"],["101","102"]);
existing.TravelBeforeMinutes=10;
existing.TravelAfterMinutes=5;
var request=new CalendarIntervention {TimeZoneId="UTC",StartLocal="2026-10-26T07:00",EndLocal="2026-10-26T08:00",ParticipantKeys=["A"]};
var cases=new CalendarResource[]{
    new(){WorkPeriods=[new(){Day=1,StartMinute=480,EndMinute=720,CapacityMinutes=95}]},
    new(){WorkPeriods=[new(){Day=1,StartMinute=480,EndMinute=720,CapacityMinutes=94}]},
    new(){WorkPeriods=[new(){Day=1,StartMinute=540,EndMinute=780,CapacityMinutes=15}],CapacityDays=[new(){Date="2026-10-26",MorningMinutes=0}]},
    new(){WorkPeriods=[new(){Day=1,StartMinute=540,EndMinute=570},new(){Day=1,StartMinute=570,EndMinute=630}]},
    new(){WorkPeriods=[new(){Day=1,StartMinute=540,EndMinute=570},new(){Day=1,StartMinute=585,EndMinute=630}]},
    new(){Active=false},
    new(){CapacityDays=[new(){Date="2026-10-26",MorningMinutes=0,AfternoonMinutes=90}]}
}.Select(resource=>{
    resource.TimeZoneId="UTC";resource.Key="A";resource.Label="Alice";
    var result=InterventionCalendarService.SuggestSlots(request,[existing],[resource],at.AddHours(-8),at.AddHours(16));
    return new{resource,starts=result.Select(row=>row.StartLocal).ToArray()};
}).ToArray();
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(cases,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,NewLine="\n"}));
