// Real 6.4 save/shift/undo/preview over a disposable SQLite team outbox.
// The only peer is the in-process replica; no contact with a shared service.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarEditor
{
    const string A="11111111111111111111111111111111",B="22222222222222222222222222222222";
    const string Zone="Europe/Paris",Key="ESSAI AGENDA";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static void Stable(JsonNode? node)
    {
        if(node is JsonArray array)foreach(var row in array)Stable(row);
        if(node is not JsonObject obj)return;
        foreach(var name in new[]{"updatedAt","atUtc","createdAt"})
            if(obj[name] is JsonValue clock){
                if(!DateTimeOffset.TryParse(clock.ToString(),out _))throw new InvalidDataException("Invalid stored time");
                obj[name]="<time>";
            }
        foreach(var pair in obj)Stable(pair.Value);
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var settings=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(settings.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The calendar requires a disposable local workspace");
        settings.AutoSync=false;settings.SharedFolder=Path.Combine(root,"synthetic");settings.SyncMode="folder";
        var store=new TeamWorkspaceStore(db);var peer=new InMemoryTeamWorkspaceReplica();
        await TeamWorkspaceSyncService.SynchronizeAsync(store,peer);
        var calls=new List<object>();var aliases=new Dictionary<string,string>();
        var resourceId=CalendarWorkspaceDocuments.ResourceId(Key);
        var ids=new[]{A,B,resourceId};
        async Task<JsonArray> Snapshot()
        {
            var reopened=new TeamWorkspaceStore(db);
            var rows=new JsonArray();
            foreach(var key in ids){
                var item=await reopened.GetAsync(key);
                if(item==null)continue;
                var row=JsonNode.Parse(TeamWorkspaceCodec.Write(item))!.AsObject();
                if(item.Kind==CalendarWorkspaceDocuments.InterventionKind)row["payload"]!["revision"]=item.Revision;
                Stable(row);rows.Add(row);
            }
            return rows;
        }
        async Task<long> Rev(string id)=>(await store.GetAsync(id))?.Revision??0;
        async Task Step(string op,object input,string? remember=null,string role="tech")
        {
            var original=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
            var sent=original.DeepClone().AsObject();
            if(sent["token"] is JsonNode alias&&aliases.TryGetValue(alias.ToString(),out var value))sent["token"]=value;
            var revision=f.App.Revision;var before=await Snapshot();
            JsonObject? answer=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{
                if(op=="sync"){
                    var result=await TeamWorkspaceSyncService.SynchronizeAsync(store,peer);
                    if(result.Conflicts!=0||result.Pending!=0)throw new IOException("Unexpected failed synchronization");
                    answer=new JsonObject{{"pushed",result.Pushed},{"pending",result.Pending}};
                }else answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText())!.AsObject();
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(remember!=null){
                var key=answer?["undoToken"]!=null?"undoToken":"token";
                var raw=answer?[key]?.ToString();
                if(!Guid.TryParseExact(raw,"N",out var guid)||guid==Guid.Empty||aliases.ContainsValue(raw!))
                    throw new InvalidDataException("Missing action at "+calls.Count+" "+op+" "+error);
                aliases.Add(remember,raw!);answer![key]=remember;
            }
            Stable(answer);
            var current=await Snapshot();
            var changed=!JsonNode.DeepEquals(before,current);
            if(error!=""&&(changed||revision!=f.App.Revision))throw new InvalidDataException("Failed edit changed the agenda");
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "workplace.changed").Select(e=>new{e.Name,e.Data}).ToArray();
            calls.Add(new{op,input=original,role,remember,answer,error,events,saved=changed?current:null,
                revision,next=f.App.Revision,personal=f.App.Settings.Dashboard.PersonalTechnician});
        }
        var a=new CalendarIntervention{Id=A,Title="Entretien partagé",StartLocal="2040-01-03T10:00",EndLocal="2040-01-03T11:00",
            TimeZoneId=Zone,Location="Salle A",Notes="Version initiale"};
        var b=new CalendarIntervention{Id=B,Title="Intervention suivante",StartLocal="2040-01-04T10:00",EndLocal="2040-01-04T11:00",
            TimeZoneId=Zone,Location="Salle B"};
        var hours=new{day=2,startMinute=480,endMinute=720,capacityMinutes=240};
        var resource=new{key=Key,label="Atelier d’essai",timeZoneId=Zone,workPeriods=new[]{hours}};
        var window=new{from="2040-01-03",to="2040-01-10",timeZoneId=Zone};
        foreach(var op in new[]{"get","summary","item","preview","save","remove","shift","undo","resource.save","identity"})
            await Step(op,new{},role:"user");
        await Step("get",window);await Step("item",new{id=A});
        await Step("preview",new{intervention=a,expectedRevision=0});
        await Step("save",new{intervention=a,expectedRevision=0},"a");
        await Step("item",new{id=A});await Step("sync",new{});await Step("item",new{id=A});
        await Step("save",new{intervention=a,expectedRevision=1});await Step("undo",new{token="a"});
        a.Title="Entretien révisé";a.Notes="Nouvelle note";a.History=[new(){Action="forged",Actor="inconnu",AtUtc=DateTimeOffset.UnixEpoch}];
        await Step("preview",new{intervention=a,expectedRevision=await Rev(A)});
        await Step("save",new{intervention=a,expectedRevision=await Rev(A)},"edit");
        await Step("item",new{id=A});await Step("undo",new{token="edit"});await Step("undo",new{token="edit"});
        await Step("sync",new{});await Step("item",new{id=A});
        await Step("save",new{intervention=b,expectedRevision=0},"b");await Step("sync",new{});
        var both=new[]{new{id=A,expectedRevision=await Rev(A)},new{id=B,expectedRevision=await Rev(B)}};
        await Step("shift",new{minutes=-30,items=both},"two");
        await Step("shift",new{token="two"},"shifted");await Step("shift",new{token="two"});
        await Step("get",window);await Step("summary",window);await Step("sync",new{});
        await Step("undo",new{token="shifted"});await Step("shift",new{minutes=5,items=both});
        await Step("item",new{id=A});await Step("item",new{id=B});
        await Step("remove",new{id=A,expectedRevision=await Rev(A)},"remove");
        await Step("item",new{id=A});await Step("undo",new{token="remove"});await Step("item",new{id=A});
        await Step("sync",new{});await Step("remove",new{id=B,expectedRevision=await Rev(B)},"deleted");
        await Step("sync",new{});await Step("item",new{id=B});await Step("undo",new{token="deleted"});
        await Step("resource.save",new{resource,expectedRevision=10});
        await Step("resource.save",new{resource,expectedRevision=0},role:"admin");
        await Step("get",window);await Step("sync",new{});
        await Step("resource.save",new{resource,expectedRevision=1});
        await Step("resource.save",new{resource,expectedRevision=await Rev(resourceId)});
        await Step("identity",new{key=Key});await Step("identity",new{key=Key});
        await Step("identity",new{key="ABSENT"});
        await Step("resource.save",new{resource=new{key=Key,label="Service révisé",timeZoneId=Zone},expectedRevision=await Rev(resourceId)});
        await Step("get",window);await Step("summary",window);await Step("sync",new{});
        await Step("get",window);await Step("item",new{id=A});
        if(aliases.Count!=7||calls.Count<60||!(await store.GetAsync(B))!.Deleted)
            throw new InvalidDataException("Incomplete team exercise");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,ids},Json));
    }
}
