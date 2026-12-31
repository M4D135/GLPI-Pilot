// Real 6.4 capture journal. Only synthetic tickets in a disposable profile,
// no browser, network connection or application-supplied path.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CollectionRecovery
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
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=new LibraryPreferences{AutoSync=false};
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||prefs.SharingEnabled)
            throw new IOException("Expected an isolated profile");
        var journal=new TicketLibraryStore(db);
        var ctx=new TicketLibraryCaptureContext(Site,new string('a',64),TicketLibraryAcquisition.ReaderSignature);
        var run=await journal.BeginCaptureAsync(ctx,"all");
        var calls=new List<object>();
        TicketLibrarySeed Version(string id){
            if(id!="altered")return Seed(id);
            var seed=Seed("1");seed.Title+=" (autre version)";return seed;
        }
        var altered=(TicketLibraryDocument)typeof(TicketLibraryRules).GetMethod("FromSeed",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,new object[]{Version("altered")})!;
        async Task Step(string action,string ids="",string option=""){
            var seeds=ids.Split(',',StringSplitOptions.RemoveEmptyEntries).Select(Version).ToList();
            var index=new TicketLibraryIndex{SourceUrl=Site+"/front/ticket.php",AllStatuses=option!="filtered",Complete=true,
                ScopeDescription="Équipe locale fictive",ScopeFingerprint=option=="other"?"scope-b":"scope-a",
                ObservedAt=Stamp.AddMinutes(-15),Tickets=seeds};
            object? result=null;string error="";
            try{
                switch(action){
                    case "index":await journal.SetCaptureIndexAsync(run,index);break;
                    case "save":{
                        var seed=seeds.Single();
                        var observed=await journal.ObserveCaptureSeedAsync(run,seed);
                        await journal.SaveCaptureDetailAsync(run,seed,Body(ids),observed.Document.LocalRevision);
                        break;
                    }
                    case "finish":await journal.FinishCaptureAsync(run,option,Array.Empty<string>());break;
                    case "resume":{
                        journal=new TicketLibraryStore(db);
                        result=await journal.ResumeCaptureAsync(run,option=="other"?ctx with{Fingerprint=new string('b',64)}:ctx);
                        break;
                    }
                    case "reconcile":result=(await journal.ReconcileCaptureIndexAsync(run,index)).ToArray();break;
                    case "required":result=(await journal.RequiredCollectionReadKeysAsync(run)).Order(StringComparer.Ordinal).ToArray();break;
                    case "confirm":await journal.ConfirmCaptureTicketAsync(run,seeds.Single(),true);break;
                    case "reuse":await journal.RecordCollectionResumeReuseAsync(run,TicketLibraryRules.Key(seeds.Single().Ticket));break;
                    case "verify":await journal.FinishCaptureVerificationAsync(run,true,true);break;
                    default:throw new IOException("Unknown fixture command");
                }
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
            var report=JsonSerializer.SerializeToNode(await journal.GetCaptureAsync(run),Json)!.AsObject();
            if(report["runId"]?.ToString()!=run||!DateTimeOffset.TryParse(report["startedAt"]?.ToString(),out var start))
                throw new IOException("Missing run");
            report["runId"]="run";report["startedAt"]=true;
            if(report["completedAt"] is JsonValue end){
                if(!DateTimeOffset.TryParse(end.ToString(),out var stop)||stop<start)throw new IOException("Invalid stop time");
                report["completedAt"]=true;
            }
            var entries=await journal.CaptureEntriesAsync(run);
            calls.Add(new{action,ids,option,result,error,report,entries});
        }
        try{
            await Step("index","1,3");await Step("save","1");await Step("required");
            await Step("finish",option:"paused");await Step("resume",option:"other");
            await Step("resume");await Step("resume");
            await Step("reconcile","1,3","filtered");await Step("reconcile","1,3","other");
            await Step("reconcile","1,3,4");await Step("required");
            await Step("confirm","1");await Step("reuse","1");await Step("required");
            await Step("save","3");await Step("finish",option:"stopped");await Step("resume");
            await Step("reconcile","altered,3,4");await Step("required");
            await Step("confirm","3");await Step("reuse","3");await Step("save","4");
            await Step("confirm","4");await Step("verify");await Step("finish",option:"completed");
            if((await journal.GetCaptureAsync(run)).Read!=2)throw new IOException("Resumption lost the retained reads");
            await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{site=Site,context=ctx,altered,calls},Json));
        }finally{TicketLibraryStore.ReleaseCapture(run);}
    }
}
