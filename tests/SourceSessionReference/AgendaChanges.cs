using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class AgendaChanges
{
    // Keep transaction revisions and the whole response except wall-clock
    // measurements and opaque, single-use references. Resolve them by name.
    static void Stable(JsonNode? node)
    {
        if(node is JsonArray array)foreach(var row in array)Stable(row);
        if(node is not JsonObject obj)return;
        foreach(var field in new[]{"updatedAt","atUtc"})
            if(obj[field] is JsonValue timestamp)
            {
                if(!DateTimeOffset.TryParse(timestamp.ToString(),out _))throw new InvalidDataException("Invalid time");
                obj[field]="<time>";
            }
        foreach(var pair in obj)Stable(pair.Value);
    }

    public static async Task Run(string path)
    {
        await using var f=new SessionFixture(loadResult:false);
        var database=Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if(!database.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var json=PilotApplication.Json;
        var store=new TeamWorkspaceStore(database);
        var calls=new List<object>();
        var tokens=new Dictionary<string,string>();
        const string id="11111111111111111111111111111111";
        const string series="22222222222222222222222222222222";
        async Task Step(string op,object args,string? remember=null,string role="tech")
        {
            f.App.UseOperatorFixture(role);
            var input=JsonSerializer.SerializeToNode(args,json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["token"] is JsonValue alias && tokens.TryGetValue(alias.ToString(),out var value))sent["token"]=value;
            var before=f.App.Revision;
            string error="";
            JsonNode? answer=null;
            try {answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            if(remember!=null)
            {
                var field=answer?["undoToken"]!=null?"undoToken":"token";
                var raw=answer?[field]?.ToString();
                if(!Guid.TryParseExact(raw,"N",out _)) throw new InvalidDataException("Missing action at "+calls.Count+" "+error);
                tokens.Add(remember,raw!);answer![field]=remember;
            }
            Stable(answer);
            var state=new List<object>();
            foreach(var key in new[]{id,series})
            {
                var item=await store.GetAsync(key);
                if(item==null)continue;
                var record=JsonSerializer.SerializeToNode(CalendarWorkspaceDocuments.ReadIntervention(item),json);
                Stable(record);
                state.Add(new {item.Id,item.Deleted,item.Pending,item.Revision,item.Author,record});
            }
            calls.Add(new {op,input,role,remember,answer,error,state,delta=f.App.Revision-before});
        }
        var visit=new CalendarIntervention {Id=id,Title="Entretien fictif",TimeZoneId="Europe/Paris",
            StartLocal="2040-01-03T10:00",EndLocal="2040-01-03T11:00",Location="Bâtiment A",ReminderMinutes=15};
        var fresh=new {intervention=visit,expectedRevision=0};
        await Step("preview",fresh);
        await Step("preview",new {intervention=visit,scope="occurrence"});
        await Step("save",fresh,role:"user");
        await Step("save",fresh,"create");
        await Step("item",new {id});
        await Step("save",fresh);
        await Step("remove",new {id,expectedRevision=-1});
        await Step("shift",new {items=Array.Empty<object>(),minutes=5});
        var first=new {id,expectedRevision=1};
        await Step("shift",new {items=new[]{first},minutes=0});
        await Step("shift",new {items=new[]{first,first},minutes=25},"repeated");
        await Step("shift",new {items=new[]{first},minutes=25},"shift");
        await Step("shift",new {token="shift"},"commit");
        await Step("shift",new {token="shift"});
        await Step("undo",new {token="create"});
        await Step("undo",new {token="commit"});
        await Step("undo",new {token="commit"});
        visit.Title="Entretien renommé";
        await Step("save",new{intervention=visit,expectedRevision=3},"updated");
        await Step("remove",new{id,expectedRevision=4,scope="unknown"});
        await Step("remove",new{id,expectedRevision=4},"remove");
        await Step("item",new{id});
        await Step("undo",new{token="remove"});
        await Step("item",new{id});
        visit.Id=series;
        visit.Title="Suivi fictif";
        visit.Recurrence=new(){Frequency="weekly",Count=4};
        await Step("save",new {intervention=visit,expectedRevision=0},"series");
        await Step("remove",new{id=series,expectedRevision=1,scope="occurrence"});
        await Step("remove",new{id=series,expectedRevision=1,scope="occurrence",originalStartLocal="2040-01-10T10:00"},"outside");
        await Step("preview",new{intervention=visit,expectedRevision=2});
        await Step("undo",new{token="outside"});
        await Step("remove",new{id=series,expectedRevision=3,scope="following",originalStartLocal="2040-01-17T10:00"},"following");
        await Step("item",new{id=series});
        await Step("undo",new{token="following"});
        await Step("remove",new{id=series,expectedRevision=5},"all");
        await Step("undo",new{token="all"},role:"user");
        await Step("undo",new{token="all"});
        await using var target=new FileStream(path,FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(target,new {calls},json);
    }
}
