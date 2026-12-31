// Only history fields from this temporary profile are projected into the fixture.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RetentionDesk
{
    const string Get="settings.get",Save="settings.save";
    const string Address="https://retention.invalid/glpi/front/ticket.php";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("Temporary profile required");
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var app=typeof(PilotApplication);
        app.GetField("_assignment",flags)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var s=f.App.Settings;
        s.PortalUrl=Address;
        s.ActiveSourceId="";
        s.Sources.Clear();
        s.History=new();
        var calls=new List<object>();
        var json=PilotApplication.Json;
        async Task Call(string role,string op,object? change=null,bool stale=false)
        {
            f.App.UseOperatorFixture(role);
            var prior=f.App.Revision;
            var input=JsonSerializer.SerializeToNode(change??new{},json)!.AsObject();
            var sent=JsonSerializer.SerializeToNode(f.App.Settings,json)!.AsObject();
            foreach(var entry in input)sent["history"]![entry.Key]=entry.Value?.DeepClone();
            JsonNode? result=null;
            string error="";
            try{
                var response=op==Get?await f.Call(op):await f.Call(op,new{revision=prior-(stale?1:0),settings=sent});
                result=JsonNode.Parse((op==Get?response:response.GetProperty("settings")).GetProperty("history").GetRawText());
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException)
            {error=e.Message;}
            calls.Add(new{role,op,input,stale,result,error,changed=f.App.Revision!=prior,
                history=JsonSerializer.SerializeToElement(f.App.Settings.History,json)});
        }
        foreach(var role in new[]{"user","tech","admin"}){
            await Call(role,Get);
            await Call(role,Save,new{retentionDays=60},true);
            await Call(role,Save,new{retentionDays=120,maximumSnapshots=17,storageBudgetMb=128,enabled=false,restoreLastOnStartup=true});
            await Call(role,Get);
        }
        await Call("tech",Save,new{retentionDays=3,maximumSnapshots=1,storageBudgetMb=12});
        await Call("admin",Save,new{retentionDays=3700,maximumSnapshots=5200,storageBudgetMb=40000});
        await Call("tech",Save,new{retentionDays=3650,maximumSnapshots=2,storageBudgetMb=32,restoreLastOnStartup=false});
        await Call("admin",Get);
        f.App.UseOperatorFixture("tech");
        var store=new SnapshotStore(Path.Combine(root,"history"));
        if(store.List().Any())throw new InvalidDataException("A fresh history is required");
        async Task Capture(int index,bool enabled){
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Address;
            data.Provenance.RunId=index.ToString("D32");
            data.ExtractedAt=new DateTimeOffset(2026,1,index,12,0,0,TimeSpan.Zero);
            f.App.Settings.History.Enabled=enabled;
            f.App.LoadSessionFixture(data,null);
            await (Task)app.GetMethod("ArchiveActiveAsync",flags)!.Invoke(f.App,[CancellationToken.None])!;
            var runs=store.List().Select(r=>r.RunId).Order().ToArray();
            calls.Add(new{op="capture",enabled,index,runs});
        }
        await Capture(1,false);
        await Capture(1,true);
        await Capture(1,true);
        await Capture(2,true);
        await Capture(3,true);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{calls},json);
    }
}
