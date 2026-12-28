using GlpiPilot.Core;
using System.Globalization;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
var periods = Enumerable.Range(1,5).SelectMany(day => new[] {
    new CalendarWorkPeriod { Day=day, StartMinute=540, EndMinute=720, CapacityMinutes=180 },
    new CalendarWorkPeriod { Day=day, StartMinute=780, EndMinute=1020, CapacityMinutes=240 }
}).ToList();
var team = new CalendarResource { Key="NORA EXEMPLE", Label="Nora Exemple", TimeZoneId="Europe/Paris", WorkPeriods=periods };
var paris=TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
CalendarOccurrence Occ(string id, int start, int end, int before=0, string kind="intervention", string state="planned"){
    DateTime At(int minutes)=>new DateTime(2024,3,4).AddMinutes(minutes);
    return new CalendarOccurrence {
        Key=id, InterventionId=id, StartUtc=TimeZoneInfo.ConvertTimeToUtc(At(start),paris),
        EndUtc=TimeZoneInfo.ConvertTimeToUtc(At(end),paris), Kind=kind, State=state,
        TravelBeforeMinutes=before, ParticipantKeys=[team.Key]
    };
}
object Check(CalendarOccurrence next, params CalendarOccurrence[] rest) {
    var values=rest.Append(next).ToArray();
    var found=InterventionCalendarService.Conflicts(values,[team]).Where(x=>x.OccurrenceKeys.Contains(next.Key));
    return new {
       visits=values.Select(x=>new{x.Key,x.Kind,x.State,x.StartUtc,x.EndUtc,x.TravelBeforeMinutes}),
       issues=found.Select(x=>new{x.Kind,x.Severity,x.ParticipantKey,x.Message,x.OccurrenceKeys})
    };
}
var cases=new[]{
    Check(Occ("b",555,630,15)), Check(Occ("b",540,600,15)),
    Check(Occ("b",710,730)), Check(Occ("b",780,1020)),
    Check(Occ("b",600,640),Occ("a",570,620)), Check(Occ("b",610,630,15),Occ("a",550,600)),
    Check(Occ("b",600,640),Occ("a",570,620,0,"unavailability")),
    Check(Occ("b",600,640),Occ("a",570,620,0,"unavailability","cancelled")),
    Check(Occ("b",630,720),Occ("a",540,630)), Check(Occ("b",600,720),Occ("a",540,660)),
    Check(Occ("b",620,720,20),Occ("a",540,601)), Check(Occ("b",600,640,0,"intervention","cancelled"),Occ("a",570,620)),
    Check(Occ("b",7920,7980)), Check(Occ("b",800,960),Occ("a",780,900)), Check(Occ("b",600,620,0,"unavailability"))
};
var revisions = new[] {Revision.Test(null,0,false),Revision.Test(null,2,false),Revision.Test(1,1,false),Revision.Test(2,1,false),Revision.Test(3,3,true)};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{cases,revisions},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
static class Revision {
    private sealed record TeamWorkspaceItem(long Revision, bool Deleted);
    /*CHECK*/
    public static object Test(long? previous,long expected,bool deleted){
        string error="";
        try { CalendarCheckRevision(previous.HasValue ? new(previous.Value,deleted):null,expected); }
        catch(InvalidOperationException ex) {error=ex.Message;}
        return new{previous,expected,deleted,error};
    }
}
