// Real 6.4 handlers and SQLite store. Only the four GLPI list entries and
// the vector bytes are fixtures. No browser, external URL or model is opened.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TitleIndex
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Site="http://session-glpi.test/glpi";
    const string Scope="fixture-index-a";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketLibrarySeed Row(string id,string title,string category)
        =>new(){Ticket=new(id,Site+"/front/ticket.form.php?id="+id),Title=title,Category=category,
            Status="Clos",StatusCode=6,ObservedAt=new(2026,1,16,10,0,0,TimeSpan.Zero),
            IndexHeaders=["ID","Titre","Catégorie","Statut"],IndexValues=[id,title,category,"Clos"]};

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var type=typeof(PilotApplication);
        var prefs=(LibraryPreferences)type.GetProperty("LibrarySettings",Hidden)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            ||prefs.PostgresEnabled)throw new InvalidOperationException("Expected an isolated library");
        prefs.AutoSync=false;
        var source=(string)type.GetMethod("TicketSearchIndexSourceKey",Hidden)!.Invoke(f.App,null)!;
        var rows=new[]{Row("421","Panne imprimante XR45","Matériel"),Row("422","Accès réseau","Réseau"),
            Row("423","École 📎","Bureau"),Row("424","Imprimante XR45","Matériel")};
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hold=true;int vectors=0;
        Func<AppSettings,TicketSearchIndexState,bool,CancellationToken,Task<TicketSearchIndexPage>> pages=async (_,s,verify,ct)=>{
            if(s.SourceKey!=source||s.Installation!=Site)throw new InvalidDataException("Unexpected source");
            if(!verify&&s.NextStart==2&&hold){reached.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}
            int first=verify?0:s.NextStart;
            return new(Scope,rows.Length,first,2,rows.Skip(first).Take(2).ToArray());
        };
        Func<IReadOnlyList<string>,CancellationToken,Task<byte[][]?>> fakeVectors=(batch,ct)=>{
            ct.ThrowIfCancellationRequested();Interlocked.Add(ref vectors,batch.Count);
            return Task.FromResult<byte[][]?>(batch.Select(_=>Enumerable.Repeat((byte)1,1024).ToArray()).ToArray());
        };
        type.GetProperty("TicketSearchIndexTestPage",Hidden)!.SetValue(f.App,pages);
        type.GetProperty("RelaisTestVectors",Hidden)!.SetValue(f.App,fakeVectors);
        var series=new List<object>(); var ids=new Dictionary<string,string>();
        void Stable(JsonNode? n)
        {
            if(n is JsonArray a){foreach(var x in a)Stable(x);return;}
            if(n is not JsonObject row)return;
            if(row["sourceKey"] is JsonValue key&&key.ToString().Length>0){
                if(key.ToString()!=source)throw new InvalidDataException("Index source changed");
                row["sourceKey"]="@source";
            }
            if(row["runId"] is JsonValue run&&run.ToString().Length>0){
                var raw=run.ToString();
                if(!Guid.TryParse(raw,out var guid)||guid==Guid.Empty)throw new InvalidDataException("Invalid index run");
                if(!ids.TryGetValue(raw,out var id)){id="@run"+ids.Count;ids.Add(raw,id);}
                row["runId"]=id;
            }
            foreach(var k in new[]{"startedAt","updatedAt","totalObservedAt","nextAt"}){
                if(row[k] is not JsonValue v)continue;
                if(!DateTimeOffset.TryParse(v.ToString(),out _))throw new InvalidDataException("Invalid date");
                row[k]="@date";
            }
            foreach(var pair in row)Stable(pair.Value);
        }
        async Task Step(string command,object? args=null,string role="tech")
        {
            args??=new{};
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? answer=null;string error="";
            try{
                var raw=await f.Call("library."+command,args);
                answer=JsonNode.Parse(raw.GetRawText());
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(f.App.Revision!=revision)throw new InvalidDataException("Unexpected change to active collection");
            Stable(answer);
            series.Add(new{command,args,role,answer,error});
        }
        async Task Complete()
        {
            var job=type.GetField("_ticketSearchIndexJob",Hidden)!.GetValue(f.App)!;
            var completion=(Task)job.GetType().GetField("Completion",Hidden)!.GetValue(job)!;
            await completion.WaitAsync(TimeSpan.FromSeconds(15));
        }
        async Task Reopen(){
            var store=new TicketLibraryStore(db);
            var index=await store.ReadSearchIndexStateAsync(source);
            var schedule=await store.ReadSearchIndexScheduleAsync(source);
            var enabled=await (Task<bool>)typeof(TicketLibraryStore).GetMethod("HistoryEnabledAsync",Hidden)!.Invoke(store,[source,CancellationToken.None,null])!;
            var answer=JsonSerializer.SerializeToNode(new{state=index,schedule,enabled},Json);
            Stable(answer);series.Add(new{command="reopen",answer});
        }
        foreach(var cmd in new[]{"history.get","history.pause","history.resume","history.package","index.get","index.start","index.resume","index.pause","index.embed","index.settings","index.search","index.open"})
            await Step(cmd,new{},"user");
        await Step("history.get");await Step("history.pause");await Step("history.get",new{},"admin");
        await Reopen();await Step("history.resume");await Step("history.get");await Reopen();
        await Step("history.package",new{accept=false});await Step("history.package",new{accept=true});
        await Step("index.get");await Step("index.get",new{},"admin");
        await Step("index.resume");await Step("index.embed");await Step("index.pause");await Reopen();
        await Step("index.settings",new{schedule=new{automatic=true}});
        foreach(var (interval,delay) in new[]{(4,1000),(10081,3000),(5,999),(120,60001),(5,1000),(10080,60000),(37,1250)}){
            await Step("index.settings",new{schedule=new{automatic=false,intervalMinutes=interval,delayMilliseconds=delay,held=true}});
        }
        await Step("index.get");await Reopen();
        foreach(var filter in new object[]{new{status="open"},new{status="all",priority=0},new{priority=7},
            new{dateFrom="2026-02-29"},new{dateTo="9999-12-31"},new{dateFrom="2026-02-12",dateTo="2026-01-11"},
            new{technician="X\tY"},new{text=new string('x',199)+"📎"}})await Step("index.start",new{filter});
        // A nonempty index requires a freshly verified GLPI session. Only exercise
        // the public search/open handlers here while no run exists.
        await Step("index.search");await Step("index.search",new{text="XR45",limit=1,offset=0});
        await Step("index.search",new{limit=0});await Step("index.search",new{limit=101});
        await Step("index.search",new{offset=-1});await Step("index.search",new{text=new string('x',1999)+"📎"});
        await Step("index.open",new{id="421"});await Step("index.open",new{id="invalide"});
        await Step("index.start",new{filter=new{status=" all ",text=" ",category=" "}});
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Step("index.get");await Step("index.settings",new{schedule=new{}});
        await Step("index.start",new{filter=new{}});await Step("index.resume");await Step("index.embed");
        await Step("index.pause");await Complete();await Step("index.get");await Reopen();
        await Step("index.start",new{filter=new{}});
        hold=false;await Step("index.resume");await Complete();
        await Step("index.get");await Reopen();await Step("index.resume");
        await Step("index.settings",new{schedule=new{automatic=true,intervalMinutes=10,delayMilliseconds=1570}});
        await Reopen();await Step("index.pause");await Reopen();
        await Step("index.embed");await Complete();await Step("index.get");await Reopen();
        if(vectors!=rows.Length)throw new InvalidDataException("Duplicate/missing vector preparation");
        var lib=new TicketLibraryStore(db);
        var current=await lib.ReadSearchIndexStateAsync(source);
        if(!current.Complete||current.Indexed!=rows.Length||current.Scope!=Scope)throw new InvalidDataException("Incomplete page fixture");
        foreach(var (text,limit,offset) in new[]{("",30,0),("421",30,0),("#422",30,0),("imprimante",1,0),("XR45",1,1),
            ("ecole",30,0),("reseau",30,0),("Matériel",10,0),("absent",1,0),("imprimante",30,100)}){
            var results=await lib.SearchTicketIndexAsync(current.RunId,Scope,text,limit,offset);
            var answer=JsonSerializer.SerializeToNode(new{results.Total,results.IndexOnly,ids=results.Items.Select(x=>x.Seed.Ticket.Id).ToArray()},Json);
            series.Add(new{command="store.search",args=new{text,limit,offset},answer});
        }
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{site=Site,scope=Scope,rows,calls=series},Json));
    }
}
