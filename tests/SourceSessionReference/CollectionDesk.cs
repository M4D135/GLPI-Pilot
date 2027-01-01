// Real 6.4 capture journal. Only synthetic tickets in a disposable profile,
// no browser, network connection or application-supplied path.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CollectionDesk
{
    const string Site="https://capture.invalid/support";
    static readonly DateTimeOffset Stamp=new(2026,1,16,11,0,0,TimeSpan.Zero);
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static TicketLibrarySeed Seed(string id)=>new(){
        Ticket=new(id,Site+"/front/ticket.form.php?id="+id),
        Title="Fiche synthétique "+id,Status="Résolu",StatusCode=5,Category="Matériel",
        LastModifiedRaw="2026-01-15 09:00:00",LastModifiedAt=Stamp.AddDays(-1).AddHours(-2),
        LastModifiedReliable=true,LastModifiedPrecision="seconds",ObservedAt=Stamp.AddMinutes(-15),
        IndexHeaders=["ID","Titre"],IndexValues=[id,"Fiche synthétique "+id]
    };
    static TicketLibraryDetailRead Body(string id)
    {
        var seed=Seed(id);var complete=id!="2";
        return new(){
            Detail=new(){
                Ticket=seed.Ticket,Title=seed.Title,ReadAt=Stamp,
                Sections=[new(){Name="Fil",TabKey="history",Kind="timeline",Data=new(){
                    Headers=["Type","Date","Auteur","Contenu"],Complete=complete,
                    Rows=[new[]{"Solution","16/01/2026","Essai","Redémarrer le service fictif "+id}],
                    ExtractedAt=Stamp,Provenance=new(){RunId=id.PadLeft(32,'0'),StartedAt=Stamp,FinishedAt=Stamp}
                }}]
            },
            Coverage=new(){Complete=complete,Limitations=complete?[]:["Onglet indisponible."]}
        };
    }
    const string Session="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Alias="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string Missing="ffffffffffffffffffffffffffffffff";
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    public static async Task Run(string path, bool saved=false, string phase="completed")
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",Hidden)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||prefs.SharingEnabled)
            throw new IOException("Expected a disposable local workspace");
        prefs.AutoSync=false;
        var settings=f.App.Settings;
        settings.PortalUrl=Site+"/front/ticket.php";
        settings.Sources.Single(x=>x.Id==SessionFixture.ProfileA).Capture(settings);
        var source=SessionFixture.Data();source.SourceUrl=source.Provenance.RequestedUrl=settings.PortalUrl;
        source.Provenance.SourceKind="browser";source.Provenance.ScopeFingerprint="scope-a";
        source.Provenance.RunId=new string('9',32);source.ExtractedAt=Stamp;
        f.App.LoadSessionFixture(source);
        var rev=f.App.Revision;
        var ctx=TicketLibraryCaptureContext.FromSettings(settings,prefs);
        if(ctx.Installation!=Site)throw new IOException("Test installation mismatch");
        var journal=new TicketLibraryStore(db);
        var calls=new List<object>();var stage="empty";var run="";
        FieldInfo Field(string name)=>typeof(PilotApplication).GetField(name,Hidden)!;
        void Set(string name,object? value)=>Field(name).SetValue(f.App,value);
        Set("_assignment",new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.UseOperatorFixture("tech");
        using var cancellation=new CancellationTokenSource();
        // Precondition equivalent to the local start of the worker without calling
        // CaptureLibraryAsync. The handlers and the cancellation below are real.
        void Start(){
            var activity=Activator.CreateInstance(Field("_collectionActivity").FieldType,true)!;
            void Put(string name,string value)=>activity.GetType().GetProperty(name)!.SetValue(activity,value);
            Put("SessionId",Session);Put("RunId",run);Put("State","running");
            Put("Phase","Lecture de l’index accessible");Put("PhaseCode","index");
            Put("Message","Journal ouvert ; lecture des tickets de tous les statuts dans les entités accessibles.");
            Set("_collectionContextFingerprint",ctx.Fingerprint);Set("_collectionIntent","");
            Set("_collectionActivity",activity);Set("_collectionCancellation",cancellation);
        }
        void Stable(JsonNode? n){
            if(n is JsonArray list)foreach(var x in list)Stable(x);
            else if(n is JsonObject row)foreach(var pair in row.ToArray()){
                if(pair.Value is null)continue;
                if(pair.Key=="runId"&&run.Length>0&&pair.Value.ToString()==run)row[pair.Key]=Alias;
                else if(pair.Key=="sessionId"&&stage=="interrupted"&&pair.Value.ToString().Length>0){
                    if(!Guid.TryParseExact(pair.Value.ToString(),"N",out var id)||id==Guid.Empty)throw new IOException("Invalid local session");
                    row[pair.Key]=Session;
                }else if(pair.Key is "updatedAt" or "startedAt" || pair.Key=="at"&&row["code"]?.ToString()=="interrupted"){
                    if(!DateTimeOffset.TryParse(pair.Value.ToString(),out var at)||at==default)throw new IOException("Invalid local time");
                    row[pair.Key]="<time>";
                }else Stable(pair.Value);
            }
        }
        async Task Step(string command,object? args=null,string role="tech"){
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["runId"]?.ToString()==Alias)sent["runId"]=run;
            // No call to the scope reader. Preview only with a non-existent run
            // (also during the active phase, to check precedence of the refusal).
            if(command=="resumePreview"&&sent["runId"]?.ToString()!=Missing&&sent["runId"]?.ToString()!=Missing+"a")
                throw new IOException("Real browser access is forbidden in this fixture");
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;string error="";
            try{
                var raw=await f.Call("library.collection."+command,sent);
                if(command=="resumePreview")throw new IOException("Unexpected scope read");
                result=JsonSerializer.SerializeToNode(raw,Json);Stable(result);
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            var progress=f.Events.Where(e=>e.Name=="library.collection.progress")
                .Select(e=>JsonSerializer.SerializeToNode(e.Data,Json)).ToArray();
            foreach(var item in progress)Stable(item);
            var active=Field("_collectionCancellation").GetValue(f.App) is not null;
            calls.Add(new{stage,command,role,input,result,error,progress,active,
                cancelled=active&&cancellation.IsCancellationRequested,intent=(string)Field("_collectionIntent").GetValue(f.App)!});
        }
        var revision=new{revision=rev};
        foreach(var cmd in new[]{"status","events","reception","resumePreview","control"})
            await Step(cmd,new{runId=Missing,revision=rev,action="stop",sessionId=Session},"user");
        await Step("status");await Step("status",role:"admin");
        await Step("control");await Step("control",new{action="resume"});
        await Step("control",new{action=new string('x',21)});
        await Step("control",new{action="pause",sessionId=new string('é',31)+"😀"});
        await Step("control",new{action="pause",sessionId=Session});
        await Step("events");await Step("events",new{offset=1_000_000,limit=100});
        await Step("events",new{offset=1_000_001});await Step("events",new{offset=-1});
        await Step("events",new{limit=0});await Step("events",new{limit=101});
        await Step("events",new{runId="invalid"});await Step("events",new{runId=Missing});
        await Step("events",new{runId=Missing+"a"});
        await Step("reception");await Step("reception",new{revision=rev-1});await Step("reception",revision);
        await Step("resumePreview",new{runId=Missing});await Step("resumePreview",new{runId=Missing+"a"});
        run=await journal.BeginCaptureAsync(ctx,"all");
        if(!Guid.TryParseExact(run,"N",out var guid)||guid==Guid.Empty||run==Missing)throw new IOException("Unexpected local run id");
        try{
            var state=await journal.SaveCollectionStateAsync(ctx.Fingerprint,new(){RunId=run,State="running"},0);
            stage="active";Start();
            await Step("status");await Step("events");await Step("reception",revision);
            await Step("resumePreview",new{runId=Missing});await Step("resumePreview",new{runId=Missing+"a"});
            await Step("control",new{action="pause",sessionId=Session},"user");
            await Step("control",new{action="pause"});await Step("control",new{action="stop",sessionId=Missing});
            await Step("control",new{action="pause",sessionId=Session});
            await Step("status");await Step("resumePreview",new{runId=Missing});
            await Step("control",new{action="stop",sessionId=Session},"admin");
            await Step("status");await Step("control",new{action="pause",sessionId=Session});
            await Step("status");await Step("resumePreview",new{runId=Missing});
            if(!cancellation.IsCancellationRequested||!Equals(Field("_collectionIntent").GetValue(f.App),"stop"))
                throw new IOException("Stop did not survive pause");
            Set("_collectionCancellation",null);Set("_collectionIntent","");Set("_collectionContextFingerprint","");
            var entries=new[]{
                new TicketLibraryCollectionEvent{At=Stamp,Stage="Lecture de l’index accessible",Code="index-start",
                    Message="Journal ouvert ; lecture des tickets de tous les statuts dans les entités accessibles."},
                new TicketLibraryCollectionEvent{At=Stamp.AddSeconds(1),Stage="Lecture d’une fiche",Level="error",Code="read-timeout",
                    Message=TicketLibraryCaptureMessages.For("read-timeout"),TicketId="1"},
                new TicketLibraryCollectionEvent{At=Stamp.AddSeconds(2),Stage="Collecte suspendue",Level="warning",Code="collection-stopped",
                    Message="Collecte suspendue. Les contenus enregistrés et le journal sont conservés."}
            };
            await journal.AppendCollectionEventsAsync(run,ctx,entries);
            await journal.FinishCaptureAsync(run,"stopped",new[]{entries[2].Message});TicketLibraryStore.ReleaseCapture(run);
            state.State="stopped";state=await journal.SaveCollectionStateAsync(ctx.Fingerprint,state,state.Revision);
            stage="stopped";journal=new TicketLibraryStore(db);
            await Step("control",new{action="stop",sessionId=Session});
            await Step("status");await Step("events");await Step("events",new{runId=Alias,limit=1});
            await Step("events",new{offset=1,limit=2},"admin");await Step("events",new{offset=3});
            await Step("events",new{runId=Missing});await Step("reception",revision);
            stage="foreign";settings.ActiveSourceId=SessionFixture.ProfileB;
            if(TicketLibraryCaptureContext.FromSettings(settings,prefs).Fingerprint==ctx.Fingerprint)throw new IOException("Context switch failed");
            await Step("events");await Step("events",new{runId=Alias});await Step("reception",revision);
            await Step("status");await Step("resumePreview",new{runId=Missing});
            settings.ActiveSourceId=SessionFixture.ProfileA;
            // An unindexed local run can be reopened in-place, without querying GLPI.
            await journal.ResumeCaptureAsync(run,ctx);
            state.State="running";state=await journal.SaveCollectionStateAsync(ctx.Fingerprint,state,state.Revision);
            var seed=Seed("1");
            await journal.SetCaptureIndexAsync(run,new(){SourceUrl=settings.PortalUrl,AllStatuses=true,Complete=true,
                ScopeDescription="Équipe locale fictive",ScopeFingerprint="scope-a",ObservedAt=Stamp.AddMinutes(-15),Tickets=[seed]});
            var observed=await journal.ObserveCaptureSeedAsync(run,seed);
            await journal.SaveCaptureDetailAsync(run,seed,Body("1"),observed.Document.LocalRevision);
            stage="unconfirmed";
            await Step("events",new{runId=Alias,offset=2,limit=1});await Step("reception",revision);
            if(saved && phase!="completed")
            {
                if(phase is not ("running" or "paused" or "stopped" or "interrupted"))
                    throw new ArgumentException("Invalid offline scenario");
                if(phase!="running")
                {
                    await journal.FinishCaptureAsync(run,phase,Array.Empty<string>());
                    state.State=phase;
                    await journal.SaveCollectionStateAsync(ctx.Fingerprint,state,state.Revision);
                }
                // Drop only the in-process lease, as when a window disappears before
                // the worker closes its journal. The cache must not resume this run.
                TicketLibraryStore.ReleaseCapture(run);
            }
            else
            {
                await journal.ConfirmCaptureTicketAsync(run,seed,true);
                await journal.FinishCaptureVerificationAsync(run,true,true);
                await journal.FinishCaptureAsync(run,"completed",Array.Empty<string>());TicketLibraryStore.ReleaseCapture(run);
                state.State="completed";await journal.SaveCollectionStateAsync(ctx.Fingerprint,state,state.Revision);
                stage="completed";
                await Step("reception",revision);await Step("reception",revision,"admin");await Step("events");
                await Step("reception",revision,"user");await Step("events",new{runId=Alias},"user");
            }
            if(saved)
            {
                settings.TicketDetails.AutoReadTreatment=false;
                new LastSourceCacheStore().Save(source,settings);
                settings.PortalUrl="https://other.invalid/new/front/ticket.php";
                settings.ActiveSourceId=SessionFixture.ProfileB;
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new IOException("Cache expected");
                var items=new List<object>();
                JsonObject Project(JsonNode node,params string[] keys)
                {
                    var projection=new JsonObject();
                    foreach(var key in keys) projection[key]=node[key]?.DeepClone();
                    return projection;
                }
                async Task Offline(string op,object? args=null)
                {
                    var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
                    var sent=input.DeepClone().AsObject();
                    if(sent["runId"]?.ToString()==Alias)sent["runId"]=run;
                    JsonNode? result=null;var error="";
                    try{
                        var v=JsonNode.Parse((await f.Call(op,sent)).GetRawText())!;
                        Stable(v);
                        if(op is "library.collection.get" or "library.collection.scope")
                        {
                            var snapshot=Project(v,"installation","available","offlineSavedRun","automaticBlocked","automaticBlockReason","catalog","coverage","inventory","message");
                            snapshot["state"]=Project(v["state"]!,"state","runId");
                            snapshot["report"]=Project(v["report"]!,"status","runId","targeted","isSuccessful");
                            snapshot["availability"]=Project(v["availability"]!,"runId","observed","stored","missing","confirmed","unconfirmed");
                            snapshot["readiness"]=Project(v["readiness"]!,"isReady","missingContent","incomplete","unconfirmed");
                            result=snapshot;
                        }
                        else if(op=="library.capture.latest")result=Project(v,"status","runId","targeted","isSuccessful");
                        else result=v;
                    }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                    items.Add(new{op,input,result,error});
                }
                await Offline("library.collection.get");
                await Offline("library.collection.scope",new{column="Statut"});
                await Offline("library.capture.latest");
                await Offline("library.capture.entries",new{runId=Alias});
                await Offline("library.capture.entries",new{runId=Alias,retryOnly=true});
                await Offline("library.capture.entries",new{runId=Missing});
                await Offline("library.collection.events");
                await Offline("library.collection.events",new{runId=Alias,offset=1,limit=1});
                await Offline("library.collection.events",new{runId=Missing});
                await Offline("library.collection.events",new{limit=0});
                await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(
                    new{site=Site,runId=Alias,entries,items},Json));
                return;
            }
            // Actual failure path for a preparation cancelled before any journal could bind.
            stage="interrupted";
            var failure=typeof(PilotApplication).GetMethod("RecordCollectionPreparationFailureAsync",Hidden)!;
            await (Task)failure.Invoke(f.App,new object[]{new OperationCanceledException(),true,Session})!;
            await Step("status");await Step("control",new{action="pause",sessionId=Session});
            await Step("events");await Step("events",new{offset=1});await Step("events",new{runId=Alias});
            source.Provenance.SourceKind="file";f.App.LoadSessionFixture(source);
            stage="file";await Step("reception",new{revision=f.App.Revision});
            await Step("resumePreview",new{runId=Missing});
            await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(
                new{site=Site,rev,sessionId=Session,runId=Alias,entries,calls},Json));
        }finally{
            Set("_collectionCancellation",null);Set("_collectionIntent","");TicketLibraryStore.ReleaseCapture(run);
        }
    }
}
