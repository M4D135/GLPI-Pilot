// Real 6.4 admission, one-shot offer, cancellation source and execution gate.
// Only the ordinary collection and ticket bodies are substituted. Never launch
// a browser or touch a remote session, network, export or user profile.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CollectDesk
{
    const string Start="collect.startup", Stop="collect.startup.interrupt";
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(10);

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(var mode in new[]{"ready","admin","disabled","missing","browser","offline","editor","locked",
            "local","file","history","other","busy","configuration","source","observation","laterEditor","laterLock","laterBrowser",
            "laterOffline","failure","interrupt","records.list","workplace.ticket.list","workplace.ticket.open"})
        {
            await using var f=new SessionFixture();
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
                ||!Path.GetFullPath(f.App.Settings.ExportFolder).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A fresh isolated session is required");
            var app=f.App;
            // Confined to this disposable instance, not a deployment change.
            typeof(PilotApplication).GetField("_assignment",Hidden)!.SetValue(app,new AdministrationCapabilities.Assignment("admin","tech",false));
            var role=mode=="admin"?"admin":"tech";
            app.UseOperatorFixture(role);
            var entered=Signal();var release=Signal();var restoring=Signal();var restored=Signal();
            bool cleanup=false;var calls=new List<object>();var token="";
            var dispatches=new List<string>();
            var ticket=mode is "records.list" or "workplace.ticket.list" or "workplace.ticket.open";
            var interrupt=mode=="interrupt"||ticket;
            app.ConfigureStartupCollectionFixture(async (a,ct)=>{
                if(app.Browser.IsOpen||!app.IsBusy)throw new NotSupportedException("A real browser or non-exclusive dispatch is forbidden");
                dispatches.Add(app.CurrentOperation);
                if(app.CurrentOperation==Start){
                    if(!a.TryGetProperty("displayedSearch",out var flag)||flag.ValueKind!=JsonValueKind.True||a.EnumerateObject().Count()!=1)
                        throw new NotSupportedException("Expected only the displayed search");
                    entered.TrySetResult();
                    if(mode=="failure")throw new InvalidOperationException("Lecture fictive interrompue.");
                    if(interrupt){
                        try{await Task.Delay(Timeout.Infinite,ct);}
                        finally{restoring.TrySetResult();await restored.Task.WaitAsync(Limit);cleanup=true;}
                    }else if(mode=="ready")await release.Task.WaitAsync(Limit);
                }
                return new{fixture=true,displayedSearch=a.TryGetProperty("displayedSearch",out var selected)&&selected.GetBoolean()};
            });
            if(ticket){
                var handlers=(Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>>)typeof(PilotApplication).GetField("_handlers",Hidden)!.GetValue(app)!;
                if(!handlers.ContainsKey(mode))throw new InvalidDataException("Missing ticket operation");
                handlers[mode]=(_,_)=>cleanup?Task.FromResult<object?>(new{afterCleanup=true}):throw new NotSupportedException("Ticket ran before cleanup");
            }
            app.Settings.Automation.CollectOnStartup=mode!="disabled";
            if(mode=="missing")app.Settings.PortalUrl="";
            app.SetStartupAvailabilityFixture(mode!="browser",mode!="offline");
            if(mode=="editor")app.EditorOpen=true;
            if(mode=="locked")app.SessionLocked=true;
            if(mode is "file" or "local" or "history"){
                var data=SessionFixture.Data();
                if(mode=="history")app.LoadSessionFixture(data,new(){Data=data,Dashboard=SessionFixture.MappingA()});
                else{data.Provenance.SourceKind=mode;data.Provenance.Method=mode=="local"?"ticket-library":"csv";app.LoadSessionFixture(data);}
            }
            void Stable(JsonNode? n){
                if(n is not JsonObject row)return;
                if(row["token"] is JsonValue raw&&raw.ToString().Length>0){
                    var value=raw.ToString();
                    if(!Guid.TryParseExact(value,"N",out var g)||g==Guid.Empty||token.Length>0&&value!=token)
                        throw new InvalidDataException("Unexpected launch token");
                    token=value;row["token"]="@launch";
                }
                if(row["startupCollection"] is JsonNode state)Stable(state);
            }
            async Task Step(string op,string input="valid",string? audience=null,Task<JsonElement>? pending=null)
            {
                var who=audience??role;app.UseOperatorFixture(who);
                object a=input switch{"foreign"=>new{token="other"},"missing"=>new{},"numeric"=>new{token=3},_=>new{token}};
                var revision=app.Revision;var previous=app.Result;
                JsonNode? answer=null;var error="";var cancelled=false;
                try{
                    var raw=await (pending??f.Call(op,a)).WaitAsync(Limit);
                    if(op=="app.bootstrap")raw=raw.GetProperty("startupCollection");
                    answer=JsonNode.Parse(raw.GetRawText());Stable(answer);
                }
                catch(OperationCanceledException){cancelled=true;}
                catch(Exception e)when(e is InvalidOperationException or UnauthorizedAccessException){error=e.Message;}
                finally{app.UseOperatorFixture(role);}
                if(app.Browser.IsOpen||app.Revision!=revision||!ReferenceEquals(app.Result,previous))throw new InvalidDataException("Unexpected collection side effect");
                calls.Add(new{op,input,role=who,answer,error,cancelled,count=dispatches.Count});
            }
            if(mode=="ready"){await Step(Start,"foreign");await Step(Stop,"missing");}
            await Step("app.bootstrap");
            if(token.Length==0)throw new InvalidDataException("Expected a startup offer");
            if(mode is "ready" or "admin"){
                await Step(Start,"valid","user");await Step(Stop,"valid","user");
                await Step(Start,"missing");await Step(Start,"numeric");await Step(Start,"foreign");
                await Step(Stop,"foreign");await Step(Stop);await Step("app.bootstrap");
            }
            switch(mode){
                case "disabled":app.Settings.Automation.CollectOnStartup=true;break;
                case "missing":app.Settings.PortalUrl=SessionFixture.SourceA;break;
                case "configuration":app.Settings.MaxRows++;break;
                case "source":app.Settings.PortalUrl=SessionFixture.SourceB;break;
                case "observation":app.LoadSessionFixture(SessionFixture.Data());break;
                case "laterEditor":app.EditorOpen=true;break;
                case "laterLock":app.SessionLocked=true;break;
                case "laterOffline":app.SetStartupAvailabilityFixture(true,false);break;
                case "laterBrowser":app.SetStartupAvailabilityFixture(false,true);break;
                case "other":await Step("collect.run");break;
            }
            if(mode=="busy"){
                app.RegisterSessionFixture("test.busy",async (_,ct)=>{entered.TrySetResult();await release.Task.WaitAsync(ct);return new{};});
                var run=f.Call("test.busy");await entered.Task.WaitAsync(Limit);
                try{await Step(Start);}finally{release.TrySetResult();await run.WaitAsync(Limit);}
            }else if(mode=="ready"||interrupt){
                var run=f.Call(Start,new{token});
                Task<JsonElement>? reading=null;
                try{
                    await entered.Task.WaitAsync(Limit);
                    await Step(Start);await Step(Stop,"foreign");
                    if(interrupt){
                        if(ticket)reading=f.Call(mode);
                        else await Step(Stop);
                        await restoring.Task.WaitAsync(Limit);
                        if(reading?.IsCompleted==true||!app.IsBusy)throw new InvalidDataException("Ticket bypassed cancellation cleanup");
                        await Step(Stop);
                    }
                }finally{release.TrySetResult();restored.TrySetResult();}
                await Step(Start,"finish",pending:run);
                if(reading!=null)await Step(mode,"finish",pending:reading);
            }else await Step(Start);
            app.SessionLocked=false;app.EditorOpen=false;
            await Step(Stop);await Step(Start);await Step("app.bootstrap");
            if(mode=="ready")await Step("collect.run");
            if(app.IsBusy||app.Browser.IsOpen)throw new InvalidDataException("Unfinished fixture operation");
            cases.Add(new{mode,role,calls,dispatches,cleanup});
        }
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{cases},Json));
    }
}
