using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class JobsDesk
{
    const string Cancel="operations.cancel",ListOp="operations.list",Ack="operations.acknowledge";
    const string Url="https://jobs.invalid/glpi/front/ticket.php";
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(AppPaths.LogFile).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh isolated session is required");
        // Only this disposable instance, not the Windows policy or an installed profile.
        var app=typeof(PilotApplication);
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        void Profile(string role)
        {
            f.App.UseOperatorFixture(role);
            if(app.GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        var journal=(OperationJournal)app.GetField("_journal",Fields)!.GetValue(f.App)!;
        var health=(CollectionHealthStore)app.GetField("_health",Fields)!.GetValue(f.App)!;
        var logs=(ConcurrentQueue<string>)app.GetField("_logs",Fields)!.GetValue(f.App)!;
        void Log(string text)=>app.GetMethod("Log",Fields)!.Invoke(f.App,new object[]{text});
        if(journal.Entries.Count!=0||health.Entries.Count!=0||!logs.IsEmpty)
            throw new InvalidDataException("Expected an empty operation journal");
        var calls=new List<object>();
        var changes=new List<object>();
        async Task Call(string op,string role,object? args=null,int inFlight=0)
        {
            Profile(role);
            var input=args??new{};
            JsonElement? result=null;var error="";
            try{result=await f.Call(op,input);}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException)
            {error=e.Message;}
            if((role=="user"&&op!=Cancel)!=(error!=""))throw new InvalidDataException("Unexpected refusal "+op+" "+error);
            if(op==Cancel&&(result!.Value.GetProperty("count").GetInt32()!=inFlight
                ||result.Value.GetProperty("cancelled").GetBoolean()!=(inFlight>0)))
                throw new InvalidDataException("Cancellation did not match the admitted requests");
            calls.Add(new{role,op,input,inFlight,applied=changes.Count,result,error});
        }
        await Call(ListOp,"tech");
        await Call(ListOp,"user");
        await Call(Cancel,"user",new{count=8,cancelled=true});
        await Call(Cancel,"admin");
        // Keep the exclusive handler blocked until the control has observed the
        // running request and all waiting requests. No timers drive admission.
        int started=0;
        TaskCompletionSource release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.App.RegisterSessionFixture("fixture.jobs",async (_,ct)=>{
            Interlocked.Increment(ref started);
            await release.Task;
            ct.ThrowIfCancellationRequested();
            return new{finished=true};
        });
        foreach(var (count,role) in new[]{(1,"tech"),(3,"admin"),(2,"user")})
        {
            Profile("tech");
            started=0;release=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks=Enumerable.Range(0,count).Select(_=>f.Call("fixture.jobs")).ToArray();
            try{
                if(started!=1)throw new InvalidDataException("Exclusive operation did not start");
                await Call(Cancel,role,new{operation="unrelated"},count);
            }finally{release.TrySetResult();}
            foreach(var task in tasks)
            {
                try{await task;throw new InvalidDataException("A cancelled request unexpectedly finished");}
                catch(OperationCanceledException){}
            }
            if(started!=1)throw new InvalidDataException("A cancelled request entered its handler");
            await Call(Cancel,role);
        }
        // Every source, label, address and result below is synthetic. The
        // production stores perform the real safe URL projection, status,
        // stable ordering, day rollover and health updates.
        var at=new DateTimeOffset(2026,1,16,15,0,0,TimeSpan.Zero);
        string Id(int n)=>n.ToString("x32",CultureInfo.InvariantCulture);
        void Record(int number,int minute,string state,string code,string detail,int? seconds)
        {
            var entry=journal.Start("Collecte GLPI",Url+"?filter=omitted#part");
            entry.Id=Id(number);entry.StartedAt=at.AddMinutes(minute);
            if(seconds.HasValue)
            {
                journal.Finish(entry,state,code,detail);
                entry.FinishedAt=entry.StartedAt.AddSeconds(seconds.Value);
                if(code is not ("INTERRUPTED" or "CANCELLED"))
                    health.Record(SessionFixture.ProfileA,"Source A",state=="Terminé",detail,entry.FinishedAt.Value);
            }
            journal.Save();
            Log(state+" · "+code);
            changes.Add(new{number,minute,state,code,detail,seconds});
        }
        Record(1,0,"Terminé","COLLECTED","6 titres",86403);
        Record(2,1500,"À vérifier","COLLECTED","Lecture incomplète.",13);
        Record(3,1540,"Échec","TIMEOUT","Délai dépassé.",11);
        Record(4,1540,"Annulé","CANCELLED","Opération annulée.",0);
        await Call(ListOp,"user");
        await Call(ListOp,"tech",new{page=999,limit=1});
        await Call(Ack,"user",new{id=Id(3)});
        await Call(Ack,"tech",new{id=Id(3)});
        await Call(ListOp,"admin");
        Record(5,1600,"Terminé","COLLECTED","12 titres",51);
        Record(6,1730,"En cours","RUNNING","",null);
        await Call(ListOp,"tech");
        await Call(Cancel,"tech");
        await Call(ListOp,"tech");
        // Simulate reopening while preserving only the original identifiers
        // and deterministic timestamps in the exported evidence.
        var recovered=new OperationJournal(Path.Combine(root,"operations.json")).Entries.Single(e=>e.Id==Id(6));
        if(!recovered.FinishedAt.HasValue||recovered.Code!="INTERRUPTED")throw new InvalidDataException("Missing interruption");
        var reopened=new CollectionHealthStore(Path.Combine(root,"collection-health.json"));
        if(JsonSerializer.Serialize(health.Entries,Json)!=JsonSerializer.Serialize(reopened.Entries,Json))
            throw new InvalidDataException("Unexpected collection history");
        logs.Clear();
        for(int i=0;i<500;i++)logs.Enqueue("Message "+i.ToString(CultureInfo.InvariantCulture));
        Log("Fin de la file");
        var capped=await f.Call(ListOp);
        var tail=capped.GetProperty("log");
        if(tail.GetArrayLength()!=500||tail[0].GetString()!="Message 1")throw new InvalidDataException("Log not bounded");
        var limit=new{count=tail.GetArrayLength(),first=tail[0].GetString(),last=tail[499].GetString()};
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{at,source=Url,sourceId=SessionFixture.ProfileA,name="Source A",changes,calls,
            interruption=new{recovered.Id,recovered.State,recovered.Code,recovered.Detail},limit},Json);
    }
}
