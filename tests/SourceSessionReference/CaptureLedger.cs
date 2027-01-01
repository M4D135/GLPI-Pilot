// Real 6.4 capture journal. Only synthetic tickets in a disposable profile,
// no browser, network connection or application-supplied path.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CaptureLedger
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
    static string Key(string id)=>TicketLibraryRules.Key(Seed(id).Ticket);
    static string[] IDs(string list)=>list.Split(',',StringSplitOptions.RemoveEmptyEntries);
    static TicketLibraryCaptureTarget[] Targets(string list)=>IDs(list).Select(id=>new TicketLibraryCaptureTarget(Key(id),id)).ToArray();
    static TicketLibraryCaptureContext Context(string name)=>new(Site,new string(name=="other"?'b':'a',64),
        name=="wide"?TicketLibraryAcquisition.AllTabsReader:TicketLibraryAcquisition.ReaderSignature);

    // Keep clock, reader and stored body identical to captureledger-session.json.
    internal static IEnumerable<object> Classifications()
    {
        foreach(var mode in new[]{"same","raw","stamp","precision","uncertain","conflict","pending","partial","absent","reader"}){
            var id=mode=="partial"?"2":"1";
            var b=Body(id);
            var original=Seed(id);
            var doc=(TicketLibraryDocument)typeof(TicketLibraryRules)
                .GetMethod("FromDetail",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[original,b.Detail,b.Coverage,b.ReaderSignature])!;
            var seed=Seed(id);
            if(mode=="raw")seed.LastModifiedRaw="15/01/2026 09:00:00";
            if(mode=="stamp")seed.LastModifiedAt=seed.LastModifiedAt!.Value.AddSeconds(1);
            if(mode=="precision")seed.LastModifiedPrecision="minutes";
            if(mode=="uncertain")seed.LastModifiedReliable=false;
            if(mode=="conflict")doc.Conflicts=1;
            if(mode=="pending")doc.ConfirmationPending=true;
            var reader=mode=="reader"?TicketLibraryAcquisition.AllTabsReader:TicketLibraryAcquisition.ReaderSignature;
            var state=LibraryCollectionScopePlanner.Classify(seed,mode=="absent"?null:doc,reader);
            yield return new{mode,id,reader,seed.LastModifiedRaw,seed.LastModifiedAt,seed.LastModifiedPrecision,seed.LastModifiedReliable,state};
        }
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected private capture fixture");
        prefs.AutoSync=false;
        var journal=new TicketLibraryStore(db);
        var names=new Dictionary<string,string>();
        var calls=new List<object>();
        string Id(string alias)=>names.GetValueOrDefault(alias,alias);
        string Alias(string id)=>names.Single(kv=>kv.Value==id).Key;
        void Stable(JsonNode? n)
        {
            if(n is not JsonObject row||row["runId"] is not JsonValue id)return;
            row["runId"]=Alias(id.ToString());
            if(!DateTimeOffset.TryParse(row["startedAt"]?.ToString(),out var start))throw new InvalidDataException("No start time");
            row["startedAt"]=true;
            if(row["completedAt"] is JsonValue end){
                if(!DateTimeOffset.TryParse(end.ToString(),out var at)||at<start)throw new InvalidDataException("Invalid end time");
                row["completedAt"]=true;
            }
        }
        async Task Step(string action,string run="",string list="",string option="",string parent="",string ctx="",string role="tech")
        {
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);
            f.Events.Clear();
            JsonNode? answer=null;
            string error="";
            var id=Id(run);
            try{
                object? res=null;
                switch(action){
                    case "begin":{
                        var start=await journal.BeginCaptureAsync(Context(ctx),option=="missing"?"retry":option,Id(parent),
                            retryTargets:list.Length==0?null:Targets(list),missingOnly:option=="missing");
                        if(!Guid.TryParseExact(start,"N",out var guid)||guid==Guid.Empty||names.ContainsValue(start))
                            throw new InvalidDataException("Repeated run identifier");
                        names.Add(run,start);res=run;break;
                    }
                    case "index":{
                        var index=new TicketLibraryIndex{SourceUrl=(option=="other"?"https://other.invalid":Site)+"/front/ticket.php",
                            AllStatuses=option!="filtered",Complete=true,ScopeDescription="Équipe locale fictive",
                            ScopeFingerprint=option=="scope"?"scope-b":"scope-a",ObservedAt=Stamp.AddMinutes(-15),
                            Tickets=IDs(list).Select(Seed).ToList(),Limitations=["Index synthétique.","","Index synthétique."]};
                        await journal.SetCaptureIndexAsync(id,index,option=="expand"?Targets(list):null);
                        break;
                    }
                    case "reading":await journal.RecordCaptureReadingAsync(id,Key(list));break;
                    case "failure":await journal.RecordCaptureFailureAsync(id,Key(list),option);break;
                    case "reuse":await journal.RecordCaptureReuseAsync(id,Key(list));break;
                    case "save":{
                        var seed=Seed(list);
                        if(option=="altered")seed.Title+=" (autre version)";
                        var initial=await journal.ObserveCaptureSeedAsync(id,seed);
                        await journal.SaveCaptureDetailAsync(id,seed,Body(list),initial.Document.LocalRevision);
                        break;
                    }
                    case "confirm":await journal.ConfirmCaptureTicketAsync(id,Seed(list),option!="unverified");break;
                    case "verify":await journal.FinishCaptureVerificationAsync(id,option!="failed",option=="ok");break;
                    case "finish":await journal.FinishCaptureAsync(id,option,["", "Limite locale.", "Limite locale."]);break;
                    case "abandon":TicketLibraryStore.ReleaseCapture(id);break;
                    case "reopen":journal=new TicketLibraryStore(db);break;
                    case "get":res=await journal.GetCaptureAsync(id);break;
                    case "wide":res=await journal.CaptureReadsAllTabsAsync(id,Context(ctx),default);break;
                    case "targets":res=await journal.CaptureRetryTargetsAsync(id,Context(ctx),missingOnly:option=="missing");break;
                    case "deferrals":{
                        var method=typeof(TicketLibraryStore).GetMethod("CollectionDeferralsAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
                        var task=(Task)method.Invoke(journal,[Context(ctx),System.Threading.CancellationToken.None])!;
                        await task;
                        var delays=(System.Collections.IDictionary)task.GetType().GetProperty("Result")!.GetValue(task)!;
                        var pairs=new List<(string,object)>();
                        var enumerator=delays.GetEnumerator();
                        while(enumerator.MoveNext()){
                            var pair=enumerator.Current!;
                            pairs.Add(((string)pair.GetType().GetProperty("Key")!.GetValue(pair)!,pair.GetType().GetProperty("Value")!.GetValue(pair)!));
                        }
                        var rows=pairs.OrderBy(p=>p.Item1,StringComparer.Ordinal).Select(p=>{
                            var delay=p.Item2;
                            return new{ticketId=p.Item1,reason=delay.GetType().GetProperty("Reason")!.GetValue(delay),
                                excluded=(bool)delay.GetType().GetProperty("Excluded")!.GetValue(delay)!,
                                passes=(int)delay.GetType().GetProperty("Passes")!.GetValue(delay)!};
                        }).ToList();
                        res=rows;break;
                    }
                    case "latest":res=await f.Call("library.capture.latest",new{});break;
                    case "entries":{
                        var parameters=new{runId=id,offset=option=="page"?1:option=="invalid"?-1:0,
                            limit=option=="page"?2:50,retryOnly=option=="retry"};
                        res=await f.Call("library.capture.entries",parameters);
                        break;
                    }
                    default:throw new ArgumentException("Unknown test operation");
                }
                answer=JsonSerializer.SerializeToNode(res,Json);
                Stable(answer);
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException){
                if(e.Message is "Repeated run identifier" or "No start time" or "Invalid end time")throw;
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            if(f.App.Revision!=revision||f.Events.Any(e=>e.Name is "session.changed" or "library.changed" or "workplace.changed"))
                throw new InvalidDataException("Unexpected source transition");
            calls.Add(new{action,run,list,option,parent,ctx,role,answer,error});
        }
        try{
            await Step("latest");await Step("latest",role:"user");
            await Step("entries","none",role:"user");
            await Step("entries","none");await Step("entries",new string('a',32));
            await Step("entries","none",option:"invalid");
            await Step("begin","no",option:"mystery");await Step("begin","no",option:"retry",parent:"bad");
            await Step("begin","first",option:"incremental");
            await Step("begin","busy",option:"all");await Step("latest");
            await Step("index","first","1,2","filtered");await Step("index","first","1,2","other");
            await Step("index","first","1,2,3,4,5");
            await Step("index","first","1,2,3,4,5");
            await Step("entries","first");await Step("targets","first");
            await Step("reading","first","9");await Step("failure","first","1","unknown");
            await Step("reading","first","1");await Step("entries","first",option:"page");
            await Step("save","first","1","altered");await Step("save","first","1");
            await Step("save","first","2");await Step("failure","first","3","access-denied");
            await Step("failure","first","4","read-timeout");await Step("reading","first","5");
            await Step("get","first");await Step("entries","first");
            await Step("confirm","first","1");await Step("confirm","first","2");
            await Step("verify","first",option:"ok");await Step("finish","first",option:"unknown");
            await Step("finish","first",option:"completed");await Step("finish","first",option:"failed");
            await Step("deferrals");
            await Step("reading","first","1");await Step("reopen");await Step("latest");
            await Step("entries","first",role:"admin");await Step("entries","first",option:"retry");
            await Step("entries","first",option:"page");await Step("targets","first");
            await Step("targets","first",ctx:"other");await Step("targets","first",option:"missing");
            await Step("begin","bad","2,2","retry","first");await Step("begin","bad","1","retry","first");
            await Step("begin","bad","3","retry","first","other");
            await Step("begin","second","3,5","missing","first");
            await Step("latest");await Step("reopen");await Step("entries","second");
            await Step("index","second","3,4","scope");await Step("index","second","3,4","expand");
            await Step("index","second","3,4");await Step("entries","second");
            await Step("reading","second","5");await Step("reading","second","4");
            await Step("save","second","3");await Step("confirm","second","3");
            await Step("verify","second",option:"ok");await Step("finish","second",option:"completed");
            await Step("latest");await Step("entries","second");await Step("entries","first");
            await Step("deferrals");await Step("deferrals",ctx:"other");
            await Step("targets","first",option:"missing");await Step("targets","second");
            await Step("begin","aborted","4","retry","first");await Step("abandon","aborted");await Step("reopen");
            await Step("latest");await Step("targets","aborted");await Step("entries","aborted");
            await Step("begin","third",option:"all",ctx:"wide");await Step("index","third","1,4,5");
            await Step("wide","third");await Step("wide","third",ctx:"other");await Step("reuse","third","1");
            await Step("save","third","4");await Step("reading","third","5");
            await Step("verify","third",option:"failed");await Step("finish","third",option:"paused");
            await Step("latest");await Step("entries","third");await Step("targets","third");
            await Step("targets","third",option:"missing");
            await Step("begin","fourth",option:"incremental");await Step("index","fourth","1");
            await Step("reuse","fourth","1");await Step("confirm","fourth","1");
            await Step("verify","fourth",option:"ok");await Step("finish","fourth",option:"completed");
            await Step("latest");await Step("entries","fourth",option:"retry");await Step("entries","fourth");
            await Step("deferrals");
            await Step("begin","nothing",option:"all");await Step("index","nothing");
            await Step("verify","nothing",option:"ok");await Step("finish","nothing",option:"completed");await Step("latest");
            await Step("begin","stopped",option:"all");await Step("index","stopped","5");
            await Step("reading","stopped","5");await Step("abandon","stopped");await Step("latest");
            await Step("get","first");await Step("entries","stopped");
            if(names.Count!=7)throw new InvalidDataException("Unexpected capture sequence");
            if(!(await journal.GetCaptureAsync(Id("fourth"))).IsSuccessful||
                (await journal.GetCaptureAsync(Id("first"))).Read!=2||
                (await journal.GetCaptureAsync(Id("stopped"))).Status!="interrupted")
                throw new InvalidDataException("Capture proof failed");
            TicketLibraryDocument Source(string method,params object[] values)=>
                (TicketLibraryDocument)typeof(TicketLibraryRules).GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,values)!;
            var seeds=IDs("1,2,3,4,5").Select(s=>Source("FromSeed",Seed(s))).ToList();
            var reads=IDs("1,2,3,4").Select(s=>{
                var b=Body(s);
                var document=Source("FromDetail",Seed(s),b.Detail,b.Coverage,b.ReaderSignature);
                if(!Guid.TryParseExact(document.ConfirmationId,"N",out var guid)||guid==Guid.Empty)
                    throw new InvalidDataException("Invalid input document");
                // A captured body is provisional until the second index observation.
                document.ConfirmationId="";document.ConfirmedContentHash="";
                document.DetailsCurrent=false;document.ConfirmationPending=true;
                return document;
            }).ToList();
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{site=Site,context=Context(""),seeds,reads,calls},Json));
        }
        finally{foreach(var id in names.Values)TicketLibraryStore.ReleaseCapture(id);}
    }
}
