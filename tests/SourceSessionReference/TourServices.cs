using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TourServices
{
    // Configuration only. No route, forecast or external provider is contacted.
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var file=Path.Combine(root,"terrain-services.json");
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)||File.Exists(file))
            throw new InvalidOperationException("Tour services require a disposable profile");
        var calls=new List<object>();
        var json=PilotApplication.Json;
        async Task Step(string name,object input,string role="tech")
        {
            var args=JsonSerializer.SerializeToNode(input,json)!.AsObject();
            var before=File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>();
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;string error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call("terrain.services."+name,args),json);}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or JsonException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var saved=name=="save"&&error=="";
            if(revision!=f.App.Revision||(!saved&&!before.SequenceEqual(File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>())))
                throw new InvalidDataException("Unexpected change at "+name);
            var active=TourServiceSettings.Load(file);
            if(saved&&(!File.Exists(file)||!JsonNode.DeepEquals(result,JsonSerializer.SerializeToNode(active,json))))
                throw new InvalidDataException("Reopening did not return the saved settings");
            calls.Add(new{name,role,input=args,result,error,active});
        }
        var config=new {settings=new{routingEndpoint="https://routing.invalid/a",weatherEndpoint="https://weather.invalid/b",routingProfile="cargo-2_A"}};
        await Step("get",new{});
        await Step("get",new{},"user");
        await Step("save",config,"user");
        await Step("save",config);
        await Step("get",new{},"admin");
        await Step("save",new{});
        await Step("save",new{settings=42});
        await Step("save",new{settings=new{weatherEndpoint=new string('x',5001)}});
        foreach(var routingProfile in new[]{"","A B","équipe","bus/rail",new string('b',41),new string('c',40)})
            await Step("save",new{settings=new{routingProfile}});
        foreach(var routingEndpoint in new[]{"file:///x","https://routing.invalid/path?a=b","https://routing.invalid/path#fragment","absent",new string('x',1001)," http://routing.invalid/v1 "})
            await Step("save",new{settings=new{routingEndpoint}});
        await Step("save",new{settings=new{routingProfile=(string?)null}});
        await Step("save",new{settings=new{weatherEndpoint="wrong"}});
        await Step("get",new{});
        await Step("save",new{settings=new{}},"admin");
        await Step("get",new{});
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls},json));
    }
}
