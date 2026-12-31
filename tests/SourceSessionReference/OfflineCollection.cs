using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class OfflineCollection
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(var mode in new[]{"file","browser"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A fresh isolated session is required");
            // Only the disposable fixture, no connection or operator profile.
            var app=typeof(PilotApplication);
            app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
            var settings=f.App.Settings;
            settings.PortalUrl="https://elsewhere.invalid/glpi/front/ticket.php";
            settings.TicketDetails.AutoReadTreatment=false;
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode;
            data.SourceUrl=data.Provenance.RequestedUrl=mode=="file"?"":"https://cache.invalid/desk/front/ticket.php";
            f.App.UseOperatorFixture("tech");
            new LastSourceCacheStore().Save(data,settings);
            await f.Call("cache.restore");
            if(!f.App.IsCachedSource)throw new InvalidDataException("Cache restore required");
            var revision=f.App.Revision;
            var calls=new List<object>();
            async Task Step(string role,string op,object? args=null)
            {
                f.App.UseOperatorFixture(role);
                var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
                if(!input.ContainsKey("revision"))input["revision"]=revision;
                JsonNode? result=null;var error="";
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json);}
                catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or KeyNotFoundException)
                {error=e.Message;}
                // Check machine-specific defaults before comparing the cross-machine fixture.
                if(op=="library.collection.get"&&result is not null)
                {
                    var options=result["state"]!["options"]!;
                    if(options["timeZone"]!.ToString()!=TimeZoneInfo.Local.Id)throw new InvalidDataException("Local zone required");
                    options["timeZone"]="local";
                }
                var activity=op=="library.collection.get"?result?["activity"]:op=="library.collection.status"?result:null;
                if(activity is not null)
                {
                    if(!DateTimeOffset.TryParse(activity["updatedAt"]?.ToString(),out _))
                        throw new InvalidDataException("Activity timestamp missing");
                    activity["updatedAt"]="observed";
                }
                if(!f.App.IsCachedSource || f.App.Revision!=revision)throw new InvalidDataException("Unexpected source change");
                calls.Add(new{role,op,input,result,error});
            }
            foreach(var role in new[]{"tech","admin","user"})
            {
                foreach(var op in new[]{"library.collection.get","library.collection.events","library.collection.reception",
                    "library.capture.latest","library.capture.entries","library.collection.status","library.collection.settings"})
                    await Step(role,op);
            }
            foreach(var input in new object[]{new{limit=0},new{limit=101},new{limit=100,offset=9},
                new{offset=-1},new{offset=1000001},new{runId=new string('a',33)},new{runId="other",limit=2}})
                await Step("tech","library.collection.events",input);
            await Step("admin","library.collection.reception",new{revision=revision+1});
            cases.Add(new{mode,revision,calls});
        }
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(cases,Json));
    }
}
