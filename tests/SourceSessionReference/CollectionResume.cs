// Only the list DOM is synthetic. The 6.4 handler, scope reader, planner,
// SQLite journal and permissions all belong to the reference application.
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class CollectionResume
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Site="https://scopes.invalid/glpi";
    const string Url=Site+"/front/ticket.php";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a fresh reference path");
        await using var f=new SessionFixture(loadResult:false);
        var app=f.App;
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",Hidden)!.GetValue(app)!;
        if(root!=AppPaths.TestDataRoot || root!=Path.GetFullPath(AppPaths.DataRoot) || prefs.SharingEnabled ||
            !Path.GetFullPath(prefs.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh local library is required");
        prefs.AutoSync=false;
        var settings=app.Settings;
        settings.PortalUrl=Url;
        settings.Dashboard.ColumnMappings["entity"]="Entité";
        settings.Sources.Single(x=>x.Id==SessionFixture.ProfileA).Capture(settings);
        FieldInfo Field(string name)=>typeof(PilotApplication).GetField(name,Hidden)!;
        Field("_assignment").SetValue(app,new AdministrationCapabilities.Assignment("admin","tech",false));
        app.UseOperatorFixture("tech");
        var data=ScopePlanner.Data();
        data.ExpectedTotal=data.Rows.Count;
        app.LoadSessionFixture(data);
        var ctx=TicketLibraryCaptureContext.FromSettings(settings,prefs);
        if(ctx.Installation!=Site)throw new IOException("Wrong site");
        var db=new TicketLibraryStore(prefs.DatabasePath);
        var plan=LibraryCollectionScopePlanner.Build(data,settings,new(){Enabled=true,TicketIds=["42","7"]},prefs);
        if(plan.Selected!=2)throw new IOException("Unexpected selection");
        var live="alpha";var visits=0;var reads=0;
        bool switchDuringRead=false;
        Task<IResponse?> Visit(string address)
        {
            if(address!=Url)throw new IOException("Unexpected navigation");
            visits++;
            return Task.FromResult<IResponse?>(null);
        }
        Task<string> Read()
        {
            reads++;
            if(switchDuringRead)settings.ActiveSourceId=SessionFixture.ProfileB;
            return Task.FromResult(JsonSerializer.Serialize(new{ready=true,documentReady=true,scope=live}));
        }
        var frame=PanelsPort.For<IFrame>((method,args)=>method.Name switch{
            "get_Url"=>Url,"get_IsDetached"=>false,
            "EvaluateAsync" when method.ReturnType==typeof(Task<string>)=>Read(),
            _=>throw new NotSupportedException("Unexpected frame call "+method.Name)
        });
        IBrowserContext? port=null;
        Task<IPage> Open()
        {
            var closed=false;
            Task Close(){closed=true;return Task.CompletedTask;}
            return Task.FromResult(PanelsPort.For<IPage>((method,args)=>method.Name switch{
                "get_Url"=>Url,"get_IsClosed"=>closed,"get_MainFrame"=>frame,"get_Frames"=>new IFrame[]{frame},
                "get_Context"=>port,"GotoAsync"=>Visit((string)args![0]!),
                "CloseAsync"=>Close(),"OpenerAsync"=>Task.FromResult<IPage?>(null),
                _=>throw new NotSupportedException("Unexpected page call "+method.Name)
            }));
        }
        port=PanelsPort.For<IBrowserContext>((method,args)=>method.Name switch{
            "get_Pages"=>Array.Empty<IPage>(),"NewPageAsync"=>Open(),
            "get_Browser" or "SetDefaultTimeout" or "SetDefaultNavigationTimeout"=>null,
            "CloseAsync"=>Task.CompletedTask,
            _=>throw new NotSupportedException("Unexpected context call "+method.Name)
        });
        var browser=typeof(BrowserService);
        browser.GetMethod("AttachForTesting",Hidden)!.Invoke(app.Browser,[port,Url,settings.BrowserChannel]);
        var read=browser.GetMethod("ReadLibrarySessionScopeAsync",Hidden)!;
        var first=await (Task<TicketLibraryIndex>)read.Invoke(app.Browser,[settings.Copy(),CancellationToken.None])!;
        if(first.ScopeFingerprint.Length!=64||visits!=1||reads!=1)throw new IOException("Expected a single scope observation");
        var calls=new List<object>();
        async Task Pass(bool indexed,bool targeted)
        {
            var run=await db.BeginCaptureAsync(ctx,"all");
            try{
                if(targeted)await db.SaveCollectionPlanAsync(run,ctx,plan);
                if(indexed)await db.SetCaptureIndexAsync(run,new(){
                    SourceUrl=Url,AllStatuses=true,Complete=true,ObservedAt=data.ExtractedAt,
                    ScopeDescription="Équipe fictive",ScopeFingerprint=first.ScopeFingerprint,Tickets=plan.Tickets
                });
                await db.FinishCaptureAsync(run,"stopped",Array.Empty<string>());
            }finally{TicketLibraryStore.ReleaseCapture(run);}
            var state=await db.CollectionStateAsync(ctx.Fingerprint);
            state.State="stopped";state.RunId=run;
            state.LastSuccess=indexed?data.ExtractedAt.AddDays(-1):null;
            state=await db.SaveCollectionStateAsync(ctx.Fingerprint,state,state.Revision);
            async Task Step(string name,string list="entity-synthetic",string session="alpha",string role="tech")
            {
                visits=reads=0;live=session;switchDuringRead=name=="switched";
                var current=ScopePlanner.Data();current.ExpectedTotal=current.Rows.Count;
                current.Provenance.ScopeFingerprint=list;
                if(name=="changed")foreach(var row in current.Rows)row[7]="Entité C";
                app.LoadSessionFixture(current);
                var rev=app.Revision;
                var old=Field("_collectionActivity").GetValue(app);
                if(name=="active"){
                    var activity=Activator.CreateInstance(Field("_collectionActivity").FieldType,true)!;
                    activity.GetType().GetProperty("State")!.SetValue(activity,"running");
                    Field("_collectionActivity").SetValue(app,activity);
                    Field("_collectionContextFingerprint").SetValue(app,ctx.Fingerprint);
                }
                if(name=="foreign")settings.ActiveSourceId=SessionFixture.ProfileB;
                app.UseOperatorFixture(role);
                JsonElement? result=null;var error="";
                try{
                    result=await f.Call("library.collection.resumePreview",new{runId=run});
                }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                finally{
                    settings.ActiveSourceId=SessionFixture.ProfileA;app.UseOperatorFixture("tech");
                    Field("_collectionActivity").SetValue(app,old);
                    Field("_collectionContextFingerprint").SetValue(app,"");
                }
                var after=await db.CollectionStateAsync(ctx.Fingerprint);
                if(app.Revision!=rev||after.Revision!=state.Revision||after.State!="stopped"||after.RunId!=run||
                    visits!=reads||reads>1||result.HasValue&&reads!=1)
                    throw new IOException("Preview changed the journal or did not read the scope once");
                calls.Add(new{name,indexed,targeted,role,list,session,reads,result,error});
            }
            await Step("same");
            if(targeted){
                await Step("other",session:"beta");
                await Step("changed",list:"entity-changed",role:"admin");
                await Step("unknown",list:"");
            }
            if(indexed&&targeted){
                await Step("foreign");await Step("switched");await Step("active");await Step("denied",role:"user");
            }
        }
        await Pass(true,true);await Pass(false,true);await Pass(true,false);
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{site=Site,source=data.Provenance.ScopeFingerprint,calls},PilotApplication.Json));
    }
}
