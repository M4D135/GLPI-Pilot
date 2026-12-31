// Read-only commands against a disposable SQLite library. The browser port
// belongs to a different fictitious installation and cannot open a page.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class LibraryTotal
{
    const string Site="http://session-glpi.test/glpi";
    const string Other="https://elsewhere.invalid/glpi/front/ticket.php";
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Epoch=new(2022,1,1,9,0,0,TimeSpan.Zero);

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var app=typeof(PilotApplication);
        var preferences=(LibraryPreferences)app.GetProperty("LibrarySettings",Hidden)!.GetValue(f.App)!;
        var root=Path.GetFullPath(f.Root);
        var db=Path.GetFullPath(preferences.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            ||preferences.PostgresEnabled)
            throw new InvalidDataException("A fresh isolated library is required");
        preferences.AutoSync=false;
        var settings=f.App.Settings;
        settings.TicketDetails.AutoReadTreatment=false;
        var source=TicketLibraryCaptureContext.FromSettings(settings,preferences);
        if(source.Installation!=Site)throw new InvalidDataException("Wrong fixture source");
        // The ceiling applies to this disposable app instance only.
        app.GetField("_assignment",Hidden)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.UseOperatorFixture("tech");
        var port=PanelsPort.For<IBrowserContext>((method,_)=>method.Name switch{
            "get_Pages"=>Array.Empty<IPage>(),
            "get_Browser" or "SetDefaultTimeout" or "SetDefaultNavigationTimeout"=>null,
            "CloseAsync"=>Task.CompletedTask,
            _=>throw new NotSupportedException("No page or network in this fixture: "+method.Name)
        });
        var browser=typeof(BrowserService);
        browser.GetMethod("AttachForTesting",Hidden)!.Invoke(f.App.Browser,[port,Other,settings.BrowserChannel]);
        var remember=app.GetMethods(Hidden).Single(m=>m.Name=="RememberTicketTotal"&&m.GetParameters().Length==2);
        var calls=new List<object>();
        var indexDates=new Dictionary<DateTimeOffset,string>();
        var mode="none";
        void Load(string name)
        {
            mode=name;
            var data=SessionFixture.Data();
            data.ExpectedTotal=83; // Deliberately different from both the page size and any all-status total.
            data.Provenance.Method="browser";
            data.Quality=new(){FinalTotalVerified=true};
            data.ExtractedAt=Epoch.AddDays(10);
            if(name=="foreign")data.Provenance.RequestedUrl=SessionFixture.SourceB;
            if(name=="newEntity")data.Provenance.ScopeFingerprint="entity-changed";
            if(name=="unproved")data.Provenance.SearchVerified=false;
            if(name=="noScope")data.Provenance.ScopeVerified=false;
            if(name=="file")data.Provenance.SourceKind="file";
            if(name=="local")data.Provenance.SourceKind="local";
            if(name.StartsWith("history",StringComparison.Ordinal)){
                data.Provenance.Method="ticket-history-index";
                data.ExpectedTotal=1;
                if(name=="historyPartial")data.Complete=false;
                if(name=="historyUnknown")data.Quality!.FinalTotalVerified=false;
                if(name=="historyOther")data.SourceUrl=Other;
            }
            if(name is "cache" or "cacheOther" or "archive"){
                var document=new SnapshotDocument{Data=data,Dashboard=SessionFixture.MappingA(),
                    Cities=new(),Queries=QueryLibrarySettings.CreateDefault()};
                document.Metadata.SourceKey=name=="cacheOther"?"different":SnapshotStore.SourceKey(data);
                if(name!="archive")app.GetField("_cachedDocument",Hidden)!.SetValue(f.App,document);
                f.App.LoadSessionFixture(data,document);
                if(f.App.IsCachedSource!=(name!="archive"))throw new InvalidDataException("Unexpected cache state");
            }else f.App.LoadSessionFixture(data);
        }
        void Activity(string state)
        {
            var field=app.GetField("_collectionActivity",Hidden)!;
            var activity=Activator.CreateInstance(field.FieldType,true)!;
            activity.GetType().GetProperty("State")!.SetValue(activity,state);
            field.SetValue(f.App,activity);
            app.GetField("_collectionContextFingerprint",Hidden)!.SetValue(f.App,source.Fingerprint);
            calls.Add(new{kind="activity",state});
        }
        async Task Read(string role="tech",object? args=null)
        {
            args??=new{};
            var rev=f.App.Revision;
            if(!ReferenceEquals(port,browser.GetField("_context",Hidden)!.GetValue(f.App.Browser)))
                throw new InvalidDataException("Unexpected browser context");
            f.App.UseOperatorFixture(role);
            if(!Equals(app.GetProperty("CurrentAudience",Hidden)!.GetValue(f.App),role))
                throw new InvalidDataException("Unexpected audience");
            var error="";
            JsonNode? answer=null;
            try{answer=JsonNode.Parse((await f.Call("library.tickets.total",args)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(f.App.Revision!=rev)throw new InvalidDataException("Counting changed the list");
            if(answer?["observedAt"] is JsonValue stamp){
                var at=DateTimeOffset.Parse(stamp.ToString(),CultureInfo.InvariantCulture);
                if(indexDates.TryGetValue(at,out var label))answer!["observedAt"]=label;
                else if(at<Epoch||at>Epoch.AddDays(30))throw new InvalidDataException("Unknown observation date");
            }
            calls.Add(new{kind="read",mode,role,args,answer,error});
        }
        void Note(int? total,int day,string variant="valid")
        {
            var date=Epoch.AddDays(day);
            var inventory=new TicketLibraryIndex{SourceUrl=variant=="other"?Other:SessionFixture.SourceA,
                ExpectedTotal=total,ObservedAt=date,IsTargeted=variant=="targeted",
                ScopeFingerprint=variant=="missingScope"?"":"fixture-inventory",
                AllStatuses=variant!="filtered"};
            var accepted=remember.Invoke(f.App,[source,inventory]) is not null;
            calls.Add(new{kind="remember",variant,total,date,accepted});
        }
        await Read("user");await Read();await Read("admin");
        Load("active");await Read("tech",new{refresh=false});
        await Read("user",new{refresh=true});await Read("tech",new{refresh="true"});
        await Read("tech",new{refresh=true});
        foreach(var n in new[]{"unproved","noScope","foreign","file","local","archive","cacheOther","cache","historyPartial","historyUnknown","historyOther","history"}){
            Load(n);await Read();
        }
        Load("active");
        foreach(var v in new[]{"targeted","filtered","other","missingScope"})Note(7,1,v);
        Note(null,1);Note(-1,1);await Read();
        Note(0,2);await Read();await Read("admin");
        Note(43,1);await Read();
        Note(8,3);await Read();
        Load("newEntity");await Read();
        Load("history");await Read();
        Load("active");Note(12,11);Load("history");await Read();
        Load("cache");await Read("tech",new{refresh=true});await Read("admin");
        Load("cacheOther");await Read();
        Load("active");
        foreach(var state in new[]{"running","pausing","stopping","paused"}){
            Activity(state);await Read("tech",new{refresh=state!="paused"});
        }
        Activity("idle");
        await Read("tech",new{refresh=true});await Read();
        var store=new TicketLibraryStore(db);
        var count=0;
        async Task Index(string scope,bool filtered,int expected,int n,bool completed=false)
        {
            await Task.Delay(45); // Distinguish generations even on a coarse Windows clock.
            var filter=new TicketSearchIndexFilter{Status=filtered?"active":"all"};
            var begin=await store.BeginSearchIndexAsync(source.Fingerprint,Site,filter,expectedScope:scope);
            var rows=Enumerable.Range(1,n).Select(i=>new TicketLibrarySeed{
                Ticket=new(i.ToString(),Site+"/front/ticket.form.php?id="+i),Title="Essai "+i,
                ObservedAt=Epoch,Status="Nouveau",StatusCode=1,IndexHeaders=["ID","Titre"],IndexValues=[i.ToString(),"Essai "+i]}).ToArray();
            if(n!=0||expected==0)await store.AppendSearchIndexPageAsync(begin.RunId,new(scope,expected,0,Math.Max(1,n),rows));
            var state=await store.SetSearchIndexStateAsync(begin.RunId,completed?"completed":"paused","Test");
            var label="@index"+(++count);
            if(state.TotalObservedAt is DateTimeOffset at){
                if((at-DateTimeOffset.UtcNow).Duration()>TimeSpan.FromMinutes(2))throw new InvalidDataException("Unexpected index clock");
                indexDates.Add(at,label);
            }
            calls.Add(new{kind="index",scope,filtered,state.Expected,state.Indexed,state.Pages,state.Complete,label});
            await Read();
        }
        await Index("a",true,1,1);
        await Index("a",false,5,2);
        await Read("admin");await Read("user");
        await Index("a",false,3,3,true);
        await Index("a",true,2,2);
        await Index("a",false,3,0);
        await Index("b",true,1,1);
        await Index("b",false,0,0,true);
        await Read("admin",new{refresh=false});
        Load("cache");await Read("tech",new{refresh=true});
        Load("active");await Read();
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{calls},Json));
    }
}
