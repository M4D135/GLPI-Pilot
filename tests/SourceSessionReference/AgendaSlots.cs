using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class AgendaSlots
{
    public static async Task Run(string path)
    {
        await using var f = new SessionFixture(loadResult: false);
        var database = Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if (!database.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var store = new TeamWorkspaceStore(database);
        var calls = new List<object>();
        var documents = new List<JsonNode>();
        var json = PilotApplication.Json;
        const string zone = "Europe/Paris";
        var value = new CalendarIntervention {
            Id="44444444444444444444444444444444",Title="Rendez-vous bibliothèque",TimeZoneId=zone,
            StartLocal="2040-01-03T10:07",EndLocal="2040-01-03T11:22", ParticipantKeys=[]
        };
        async Task Probe(object? overrides=null, string role="tech")
        {
            f.App.UseOperatorFixture(role);
            var input = JsonSerializer.SerializeToNode(new {from="2040-01-03",to="2040-01-04",timeZoneId=zone,
                limit=3,intervention=value},json)!.AsObject();
            if(overrides!=null) foreach(var kv in JsonSerializer.SerializeToNode(overrides,json)!.AsObject())
                input[kv.Key]=kv.Value?.DeepClone();
            var before = f.App.Revision;
            string error = "";
            JsonNode? answer = null;
            try { answer=JsonNode.Parse((await f.Call("calendar.suggest",input)).GetRawText()); }
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            calls.Add(new {role, input, error, answer, delta=f.App.Revision-before, count=documents.Count});
        }
        await Probe();
        await Probe(new {from="2040-01-01",to="2040-01-05"});
        await Probe(new {from="2028-03-26",to="2028-03-27"});
        await Probe(new {limit=0});
        await Probe(new {limit=31});
        await Probe(new {from="2040-01-01",to="2040-02-02"});
        await Probe(new {exclusiveRoom=true,compatibleRooms=Array.Empty<string>()});
        await Probe(new {scope="occurrence"});
        await Probe(new {intervention=false});
        await Probe(role:"user");
        value.ParticipantKeys=["A TEST"];
        await Probe();
        await Probe(new {scope="mine"});
        var other=value.Copy();
        other.Id="55555555555555555555555555555555";
        other.Title="Réunion";
        other.StartLocal="2040-01-03T10:00"; other.EndLocal="2040-01-03T11:15";
        other.TravelBeforeMinutes=25; other.TravelAfterMinutes=15;
        var saved=await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(other,"Alice"),null);
        documents.Add(JsonSerializer.SerializeToNode(CalendarWorkspaceDocuments.ReadIntervention(saved),json)!);
        await Probe();
        await Probe(new {technicians=new[]{"AUTRE"}});
        await Probe(new {intervention=other});
        value.ParticipantKeys=["A TEST","B TEST"];
        await Probe();
        value.ParticipantKeys=[];
        value.StartLocal="2040-01-03T00:00";value.EndLocal="2040-01-04T00:00";value.AllDay=true;
        await Probe(new {to="2040-01-07"});
        value.EndLocal="2040-01-05T00:00";
        await Probe(new {to="2040-01-07"});
        await using var target = new FileStream(path,FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(target,new {documents,calls},json);
    }
}
