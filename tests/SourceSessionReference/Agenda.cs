using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Agenda {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var database=Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if(!database.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var store=new TeamWorkspaceStore(database);
        var calls=new List<object>();
        var documents=new List<JsonNode>();
        var loaded=false;
        async Task Read(string op,object args){
            var revision=f.App.Revision;
            string error="";
            JsonNode? answer=null;
            try{
                answer=JsonNode.Parse((await f.Call("calendar."+op,args)).GetRawText());
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
            calls.Add(new{loaded,op,args,answer,error,count=documents.Count,delta=f.App.Revision-revision});
        }
        const string key="fictif:écran";
        const string zone="Europe/Paris";
        var view=new {from="2040-01-01",to="2040-03-01",timeZoneId=zone};
        var linked=new {ticketKey=key,from="2040-01-01",to="2040-03-01"};
        await Read("forTicket",new{});
        await Read("forTicket",linked);
        await Read("get",view);
        await Read("summary",view);
        var visit=new CalendarIntervention{
            Id="44444444444444444444444444444444",Title="Rendez-vous bibliothèque",TimeZoneId=zone,
            StartLocal="2040-01-03T10:00",EndLocal="2040-01-03T11:15",
            ParticipantKeys=["A TEST"],Location="Salle 1",TravelBeforeMinutes=5,TravelAfterMinutes=15,
            Tickets=[new CalendarTicketReference{Key=key,Installation="https://calendar.invalid",Id="42",
                Url="https://calendar.invalid/front/ticket.form.php?id=42",Title="Écran"}],
            Recurrence=new CalendarRecurrence{Frequency="weekly",Count=10}
        };
        var replacement=visit.Copy();
        replacement.Recurrence=null;
        replacement.Title="Visite décalée";
        replacement.StartLocal="2040-01-18T14:00";
        replacement.EndLocal="2040-01-18T15:00";
        visit.Exceptions=[new(){OriginalStartLocal="2040-01-10T10:00",Cancelled=true},
                          new(){OriginalStartLocal="2040-01-17T10:00",Replacement=replacement}];
        async Task Seed(CalendarIntervention item){
            var saved=await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(item,"Alice"),null);
            documents.Add(JsonSerializer.SerializeToNode(CalendarWorkspaceDocuments.ReadIntervention(saved),PilotApplication.Json)!);
        }
        await Seed(visit);
        await Read("forTicket",linked);
        await Read("forTicket",new{ticketKey=key,from="2040-01-18",to="2040-01-19"});
        await Read("forTicket",new{ticketKey=key,from="2040-01-01",to="2043-01-01"});
        await Read("forTicket",new{ticketKey=key,from="2040-01-01",to="2040-01-01"});
        await Read("forTicket",new{ticketKey="absent",from="2040-01-01",to="2040-03-01"});
        await Read("forTicket",new{ticketKey=key,from="2040-02-31",to="2040-03-01"});
        await Read("summary",view);
        await Read("get",view);
        await Read("summary",new{view.from,view.to,view.timeZoneId,scope="mine"});
        await Read("summary",new{view.from,view.to,view.timeZoneId,scope="all",technicians=new[]{"Autre"}});
        await Read("get",new{view.from,view.to,view.timeZoneId,scope="unknown"});
        await Read("summary",new{view.from,view.to,timeZoneId="Invalid/Zone"});
        await Read("summary",new{view.from,to="2040-05-01",view.timeZoneId});
        var old=visit.Copy();
        old.Id="55555555555555555555555555555555";
        old.StartLocal="2020-03-10T10:00";old.EndLocal="2020-03-10T11:15";
        old.State="done";old.Exceptions=[];
        await Seed(old);
        f.App.LoadSessionFixture(SessionFixture.Data());loaded=true;
        await Read("forTicket",new{ticketKey=key,from="2020-03-01",to="2020-06-01"});
        await Read("forTicket",linked);
        await Read("summary",new{from="2020-03-01",to="2020-06-01",timeZoneId=zone});
        await Read("get",view);
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{documents,calls}));
    }
}
