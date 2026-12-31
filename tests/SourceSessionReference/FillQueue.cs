using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class FillQueue
{
    const string Home="https://recheck.invalid/glpi/";
    const string Prefix="workplace.enrichment.";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    // No browser or connection. The reference browser service can only read
    // the in-memory page for the single synthetic ticket implemented by Memory.
    public static async Task Run(string path)
    {
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource","archive","search","scope","otherList"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
                throw new InvalidOperationException("The queue requires a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var queuePath=Path.Combine(root,"ticket-enrichment.json");
            if(File.Exists(workplace)||File.Exists(queuePath))throw new InvalidDataException("Profile not empty");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            WorkplaceStore.Remember(seed,Ref("42"),"Dossier privé",false).Notes="Préserver";
            WorkplaceStore.Save(workplace,seed);
            var data=SessionFixture.Data();
            data.Rows.Add(["75","Deux","En cours","75","Autre"]);
            data.Rows.Add(["42","Doublon","Nouveau","42","Autre"]);
            data.Rows.Add(["T3","Entrée invalide","Nouveau","3","Autre"]);
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.SearchVerified=mode!="search";data.Provenance.ScopeVerified=mode!="scope";
            var settings=f.App.Settings;
            var portalUrl=settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode switch{"file"=>"","otherList"=>portalUrl+"?status=all",_=>portalUrl};
            settings.BrowserChannel=BrowserChannels.Firefox;
            settings.TicketDetails.AutoReadTreatment=false;
            settings.TicketDetails.IncludeAutoDetected=true;
            settings.TicketDetails.Sections.Clear();
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached"){
                new LastSourceCacheStore().Save(data,settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline fixture was not restored");
            } else if(mode=="archive")
                f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=settings.Dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            var port=new Recheck.Memory{Kind="fields",Rows=[["Statut","En attente"],["Description","Lecture fictive"]]};
            const BindingFlags Methods=BindingFlags.Instance|BindingFlags.NonPublic;
            var attach=typeof(BrowserService).GetMethod("AttachForTesting",Methods)??throw new MissingMethodException();
            var matched=typeof(BrowserService).GetMethod("HasMatchingBrowserContext",Methods)??throw new MissingMethodException();
            attach.Invoke(f.App.Browser,[port.Context,portalUrl,settings.BrowserChannel]);
            var revision=f.App.Revision;
            var sourceKey=SnapshotStore.SourceKey(data);
            var calls=new List<object>();
            var readTimes=new HashSet<DateTimeOffset>();
            JsonNode? Normalize(object? value)
            {
                var node=JsonSerializer.SerializeToNode(value,Json);
                void Walk(JsonNode? n){
                    if(n is JsonArray a)foreach(var child in a)Walk(child);
                    if(n is not JsonObject obj)return;
                    if(obj["readAt"] is JsonNode date){
                        if(!readTimes.Contains(date.Deserialize<DateTimeOffset>(Json)))throw new InvalidDataException("Unproven read date");
                        obj["readAt"]="2026-01-18T12:34:56+01:00";
                    }
                    foreach(var child in obj)Walk(child.Value);
                }
                Walk(node);return node;
            }
            async Task Step(string name,object input,string role="tech")
            {
                var op=Prefix+name;
                var reads=port.Reads;
                if(matched.Invoke(f.App.Browser,[settings.Copy()]) is not true)throw new InvalidOperationException("Missing memory page");
                f.App.UseOperatorFixture(role);f.Events.Clear();
                JsonElement? result=null;string error="";
                try{result=await f.Call(op,input);}
                catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var queue=TicketEnrichmentService.Load(queuePath);
                var doc=WorkplaceStore.Load(workplace);
                if(doc.Tickets.Single(t=>t.Id=="42").Notes!="Préserver"||doc.OpenTicketKeys.Count!=0||f.App.Revision!=revision)
                    throw new InvalidDataException("Queue changed notes, tabs or source");
                foreach(var outcome in queue.Results)
                    if(outcome.ReadAt is {} at)readTimes.Add(at);
                var events=f.Events.Where(e=>e.Name.StartsWith("workplace.enrichment.",StringComparison.Ordinal)).Select(e=>new{e.Name,data=Normalize(e.Data)}).ToArray();
                var tickets=doc.Tickets.Select(t=>new{t.Key,t.Id,t.Url,t.Title,t.Notes}).ToArray();
                calls.Add(new{role,op,input,result=Normalize(result),error,queue=Normalize(queue),tickets,events,reads=port.Reads-reads});
            }
            var prepare=new{revision,rows=new[]{0,1,2,3},label="À relire",limit=2};
            foreach(var role in new[]{"user","tech"}){
                await Step("get",new{},role);
                await Step("prepare",prepare,role);
                await Step("update",new{label="Révision",limit=3},role);
                await Step("open",new{ticketKey=Key("75")},role);
                if(mode!="browser"||role=="user")await Step("run",new{},role);
            }
            if(mode=="browser"){
                await Step("get",new{},"admin");
                await Step("prepare",new{revision=revision+1,rows=new[]{1}});
                await Step("prepare",new{revision,rows=new[]{0,-1}});
                await Step("prepare",new{revision,rows=new[]{4}});
                await Step("prepare",new{revision,rows=new[]{1},limit=101});
                await Step("prepare",new{revision,rows=new[]{1},limit=0});
                await Step("prepare",new{revision,rows=new[]{0},label=123});
                await Step("open",new{ticketKey=Key("100")});
                await Step("update",new{priorityKey=Key("75"),limit=1});
                await Step("update",new{removeKey=Key("75")});
                await Step("update",new{reset=true});
                await Step("update",new{reset="oui"});
                await Step("prepare",new{revision,references=new[]{Ref("42")}});
                await Step("prepare",new{revision,sourceKey="wrong",references=new[]{Ref("42")}});
                await Step("prepare",new{revision,sourceKey,references=new[]{new TicketReference("42",Home+"front/ticket.form.php?id=75")}});
                await Step("prepare",new{revision,sourceKey,references=new[]{Ref("42"),Ref("42")}});
                await Step("get",new{});
                if(!TicketEnrichmentService.Load(queuePath).Tickets.SequenceEqual(new[]{Ref("42")}))throw new InvalidDataException("Only a single stub may be visited");
                await Step("run",new{});
                if(port.Reads!=1)throw new InvalidDataException("Expected a single read");
                await Step("run",new{});
                if(port.Reads!=1)throw new InvalidDataException("Completed ticket was reread");
                await Step("get",new{});
                await Step("update",new{reset=true,confirmed=true});
                await Step("open",new{ticketKey=Key("42")});
                await Step("prepare",new{revision,rows=Array.Empty<int>()});
                await Step("run",new{});
            }
            var session=new{historical=f.App.IsHistorical,provenance=new{data.Provenance.RequestedUrl,data.Provenance.SourceKind,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified,data.Provenance.ScopeFingerprint}};
            cases.Add(new{mode,revision,portalUrl,session,sourceKey,cached=f.App.IsCachedSource,calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
