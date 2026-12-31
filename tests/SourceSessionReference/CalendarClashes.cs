// Real calendar workspace changes, transactionally consumed by the 6.4
// SQLite store. No replica, browser, network or operator data is involved.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarClashes
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,1,8,0,0,TimeSpan.Zero);
    static string Id(int n)=>n.ToString("x32");
    static TeamWorkspaceItem Visit(int index,bool proposed=false,string? title=null,bool recurring=false,bool deleted=false)
    {
        var item=CalendarWorkspaceDocuments.ForIntervention(new CalendarIntervention{
            Id=Id(index),Title=title??(proposed?"Proposition ":"Intervention ")+index,
            StartLocal=proposed?"2027-01-18T10:00":"2027-01-18T09:00",
            EndLocal=proposed?"2027-01-18T11:00":"2027-01-18T10:00",
            TimeZoneId="Europe/Paris",Location=proposed?"Salle B":"Salle A",Notes="Note de test "+index,
            Recurrence=recurring?new CalendarRecurrence{Frequency="weekly",WeekDays=[1],Count=3}:null
        },proposed?"Équipe B":"Équipe A");
        item.Deleted=deleted;return item;
    }
    static TeamWorkspaceItem Resource(bool proposed)=>CalendarWorkspaceDocuments.ForResource(
        new CalendarResource{Key="TEST TECH",Label=proposed?"Équipe B":"Équipe A",TimeZoneId="Europe/Paris"},proposed?"Bob":"Alice");

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var db=Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The calendar requires a disposable local workspace");
        var store=new TeamWorkspaceStore(db);await store.InitializeAsync();
        if(await store.CalendarConflictGroupCountAsync()!=0)throw new InvalidDataException("A fresh fixture is required");
        var apply=typeof(TeamWorkspaceStore).GetMethod("ApplyCalendarChangesAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var record=typeof(CalendarWorkspaceDocuments).GetMethod("RecordBase",BindingFlags.Static|BindingFlags.NonPublic)!;
        var aliases=new Dictionary<string,string>();var reviewed=new Dictionary<string,string>();
        var clocks=new Dictionary<string,DateTimeOffset>();var calls=new List<object>();
        var start=DateTimeOffset.UtcNow.AddSeconds(-2);long sequence=0;
        var snapshots=new List<JsonNode>();var seed=-1;var token="";
        JsonNode Normalize(JsonNode node)
        {
            void Walk(JsonNode? n)
            {
                if(n is JsonArray array){foreach(var v in array)Walk(v);return;}
                if(n is not JsonObject obj)return;
                foreach(var (key,value) in obj.ToArray())
                {
                    if(key is "recordedAt" or "exportedAt" or "updatedAt" or "atUtc")
                    {
                        var time=value!.GetValue<DateTimeOffset>();
                        if(key=="updatedAt"&&time==Stamp)continue;
                        if(time<start||time>DateTimeOffset.UtcNow.AddSeconds(1))throw new InvalidDataException("Unexpected generated timestamp "+key);
                        obj[key]=key=="recordedAt"?clocks[obj["id"]!.GetValue<string>()]:Stamp.AddDays(1);
                    }
                    else Walk(value);
                }
            }
            Walk(node);return node;
        }
        JsonNode Shape(object raw)=>Normalize(JsonNode.Parse(JsonSerializer.Serialize(raw,Json))!);
        async Task Seed(int group,params (TeamWorkspaceItem Now,TeamWorkspaceItem? Proposal)[] entries)
        {
            var id=Id(group);
            var changes=new List<TeamWorkspaceChange>();
            foreach(var (now,proposal) in entries)
            {
                now.CentralRevision=++sequence;now.CreatedAt=now.UpdatedAt=Stamp;
                if(proposal!=null)proposal.CreatedAt=proposal.UpdatedAt=Stamp;
                changes.Add(new TeamWorkspaceChange(sequence,now,proposal,proposal==null?"":"calendar-batch-conflict"){
                    BatchId=id,BatchSize=entries.Length});
            }
            var count=await (Task<int>)apply.Invoke(store,new object[]{changes,CancellationToken.None})!;
            if(count!=entries.Count(pair=>pair.Proposal!=null))throw new InvalidDataException("Incomplete conflict receipt");
            var snapshot=new JsonObject();
            if(count>0)
            {
                var clash=await store.CalendarConflictGroupAsync(id)??throw new InvalidDataException("Missing conflict group");
                clocks[id]=Stamp.AddMinutes(snapshots.Count+1);
                foreach(var member in clash.Members)clocks[member.Id]=clocks[id];
                snapshot["group"]=Shape(clash);
            }
            else snapshot["latest"]=Shape((await store.GetAsync(entries[0].Now.Id))!);
            seed=snapshots.Count;snapshots.Add(snapshot);
        }
        async Task Step(string name,object? raw=null,string role="tech",string file="")
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if(name is "resolve" or "export"&&!input.ContainsKey("token"))input["token"]=token;
            var actual=input.DeepClone().AsObject();string? lookup=null;
            if(input["token"] is JsonNode label&&aliases.TryGetValue(label.GetValue<string>(),out var real))
            {actual["token"]=real;lookup=reviewed[label.GetValue<string>()];}
            var before=await store.CalendarConflictGroupCountAsync();
            var revision=f.App.Revision;
            string? selected=file switch{""=>null,"active"=>db,_=>Path.Combine(root,file)};
            f.Host.SavePath=selected;f.Events.Clear();f.App.UseOperatorFixture(role);
            string error="";JsonObject? result=null;JsonNode? exported=null;JsonNode? saved=null;
            try{result=JsonNode.Parse((await f.Call("calendar.conflicts."+name,actual)).GetRawText())!.AsObject();}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.Host.SavePath=null;f.App.UseOperatorFixture("tech");}
            if(result?["token"] is JsonNode ticket)
            {
                var value=ticket.GetValue<string>();
                if(name=="get")
                {
                    if(!Guid.TryParseExact(value,"N",out var guid)||guid==Guid.Empty||aliases.ContainsValue(value))throw new InvalidDataException("Invalid review identity");
                    token="e"+(aliases.Count+1).ToString("D31");aliases[token]=value;reviewed[token]=input["id"]!.GetValue<string>();
                }
                result["token"]=aliases.Single(pair=>pair.Value==value).Key;
            }
            if(result?["path"] is JsonNode output)
            {
                if(selected==null||selected==db||output.GetValue<string>()!=selected||lookup==null)throw new InvalidDataException("Unexpected export path");
                exported=Normalize(JsonNode.Parse(File.ReadAllBytes(selected))!);result["path"]=file;
                if(!JsonNode.DeepEquals(exported["group"],Shape((await store.CalendarConflictGroupAsync(lookup))!)))throw new InvalidDataException("Incomplete exported group");
            }
            if(result!=null)Normalize(result);
            var resolved=result?["resolved"]?.GetValue<bool>()==true;
            var reopened=new TeamWorkspaceStore(db);
            var after=await reopened.CalendarConflictGroupCountAsync();
            if(resolved)
            {
                var group=await reopened.CalendarConflictGroupAsync(lookup!)??throw new InvalidDataException("Lost review");
                if(!group.Resolved||group.Latest.Any(item=>!item.Pending))throw new InvalidDataException("Resolution did not persist");
                saved=Shape(group.Latest);
            }
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "library.changed").Select(e=>new{e.Name,e.Data}).ToArray();
            if(f.App.Revision!=revision||events.Length!=(resolved?2:0)||after!=before-(resolved?1:0))throw new InvalidDataException("Unexpected effect at "+name);
            calls.Add(new{op="calendar.conflicts."+name,role,input,revision,seed,file,result,error,events,saved,exported,after});seed=-1;
        }
        foreach(var name in new[]{"list","get","resolve","export"})await Step(name,role:"user");
        await Step("list");await Step("list",new{offset=-1});await Step("list",new{offset=100001});
        await Step("list",new{limit=0});await Step("list",new{limit=51});
        await Step("get");await Step("get",new{id=42});await Step("get",new{id=new string('x',79)+"🎯"});
        await Step("get",new{id=Id(1)});await Step("resolve");await Step("export");
        await Step("resolve",new{token=new string('a',33)});await Step("export",new{token=new string('a',33)});
        var current=Visit(1);var incoming=Visit(1,true);
        var original=Visit(1,title:"Initiale");original.CentralRevision=1;
        record.Invoke(null,new object[]{current,original});record.Invoke(null,new object[]{incoming,original});
        await Seed(101,(current,incoming));await Step("list",new{limit=1});
        await Step("get",new{id=Id(101),revision=-1});var prior=token;
        await Step("export");await Step("export",file:"active");await Step("export",file:"versions.json");
        await Step("resolve",new{choice="none"});await Step("resolve",new{choice=new string('a',21)});
        await Step("resolve",new{choice="merge"});await Step("resolve",new{choice="merge",fields=new{schedule="current"}});
        await Seed(401,(Visit(1,title:"Révision suivante"),null));await Step("resolve",new{choice="current"});
        await Step("get",new{id=Id(101)});
        var fields=new{schedule="incoming",place="current",participants="current",notes="incoming",details="incoming"};
        await Step("resolve",new{choice="merge",fields});
        await Step("resolve",new{choice="incoming"});await Step("export");
        await Step("resolve",new{token=prior,choice="current"});await Step("list");
        await Seed(102,(Visit(2),Visit(2,true)),(Visit(3,deleted:true),Visit(3,true)));await Step("list");
        await Seed(103,(Resource(false),Resource(true)));await Step("list",new{limit=1},role:"admin");
        await Step("list",new{offset=1,limit=1});await Step("list",new{offset=2});
        await Step("get",new{id=Id(102)});await Step("resolve",new{choice="merge",fields});
        await Step("export",file:"lot.json");await Step("resolve",new{choice="current"});
        await Step("get",new{id=Id(103)});await Step("resolve",new{choice="merge",fields});
        await Step("resolve",new{choice="incoming"});await Step("list");
        await Seed(104,(Visit(4,recurring:true),Visit(4,true,recurring:true)));await Step("get",new{id=Id(104)});
        await Step("resolve",new{choice="merge",fields});await Step("resolve",new{choice="current"});
        await Seed(105,(Visit(5),Visit(5,true)));await Step("get",new{id=Id(105)},role:"admin");
        await Step("resolve",new{choice="incoming",revision=-1},role:"admin");await Step("list");
        if(snapshots.Count!=6||await store.CalendarConflictGroupCountAsync()!=0)
            throw new InvalidDataException("Incomplete calendar review exercise");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,snapshots,at=Stamp.AddDays(1)},Json));
    }
}
