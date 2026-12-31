using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class LaunchDesk
{
    // Do not store an account, browser channel, installation path, diagnostic text
    // or settings outside this list. Even on this disposable profile the probe
    // only needs public command results and fixed, synthetic clipboard contents.
    static readonly string[] Fields=["theme","interfaceZoomPercent","columnPreparationMode",
        "listTimeoutSeconds","detailTimeoutSeconds","reconnectAttempts","maxRows","maxPages"];
    static JsonObject Pick(JsonNode? n,params string[] fields){
        var r=new JsonObject();
        foreach(var k in fields)if(n is JsonObject obj && obj.ContainsKey(k))r[k]=obj[k]?.DeepClone();
        return r;
    }
    static JsonObject Session(JsonNode? n){
        var r=Pick(n,"revision","administration","status","loaded","title","rows","columns","complete","date",
            "historical","demo","demoSimulation","testMode","simulation","fileSource","cachedSource","fileReadComplete");
        r["active"]=n?["profile"]?["active"]?.DeepClone();
        return r;
    }
    static JsonNode? Visible(string name,JsonNode? v){
        switch(name){
            case "session.get": return Session(v);
            case "app.bootstrap":
                var caps=v!["capabilities"]!.AsArray().Select(c=>c!.ToString()).ToHashSet(StringComparer.Ordinal);
                return new JsonObject{
                    ["version"]=v["version"]!.DeepClone(),
                    ["session"]=Session(v["session"]),
                    ["settings"]=Pick(v["settings"],Fields),
                    ["visible"]=JsonSerializer.SerializeToNode(new[]{"session.get","app.copy","app.diagnostic","settings.get",
                        "settings.save","settings.folder","assistant.ask","relais.ticket.create.cancel","profile.select",
                        "app.close","calendar.get","maps.preview","field.open"}.Where(caps.Contains).ToArray())};
            case "settings.get":return Pick(v,Fields);
            case "settings.save":return new JsonObject{["revision"]=v!["revision"]!.DeepClone(),["session"]=Session(v["session"]),["settings"]=Pick(v["settings"],Fields)};
            case "app.diagnostic":return new JsonObject{
                ["hasText"]=!string.IsNullOrWhiteSpace(v?["text"]?.ToString()),["hasJournal"]=v?["operations"] is JsonArray};
            case "settings.folder":
                if(v?["path"]!=null)throw new IOException("unexpected folder choice");
                return Pick(v,"path");
            case "app.copy":return Pick(v,"copied");
            default:throw new IOException("Unhandled operation");
        }
    }
    public static async Task Run(string path){
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        // Set only the disposable application's ceiling. A preferred role alone
        // is capped by the profile that happened to start this test process.
        typeof(PilotApplication).GetField("_assignment",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Private profile required");
        f.App.Settings.PortalUrl="https://launch.invalid/glpi/front/ticket.php";
        f.App.Settings.ActiveSourceId="";
        f.App.Settings.Sources.Clear();
        var json=PilotApplication.Json;
        var calls=new List<object>();
        var loaded=false;
        var initial=Pick(JsonSerializer.SerializeToNode(f.App.Settings,json),Fields);
        async Task Step(string role,string name,object? raw=null){
            f.App.UseOperatorFixture(role);
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(name=="settings.save"){
                var settings=JsonSerializer.SerializeToNode(f.App.Settings,json)!.AsObject();
                foreach(var (key,value) in input)if(key!="stale")settings[key]=value?.DeepClone();
                sent=new JsonObject{["settings"]=settings,["revision"]=f.App.Revision-(input.ContainsKey("stale")?1:0)};
            }
            if(name=="app.copy"&&input["size"] is JsonValue size)sent=new JsonObject{["text"]=new string('é',size.GetValue<int>())};
            var revision=f.App.Revision;
            await f.Host.SetClipboardAsync("presse-papier fictif");
            JsonNode? result=null;string error="";
            try{result=Visible(name,JsonSerializer.SerializeToNode(await f.Call(name,sent),json));}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){
                if(e.Message.Contains(root,StringComparison.OrdinalIgnoreCase)||e.Message.Length>250)throw new IOException("Unexpected error details");
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            if(name=="session.get" && (result?["active"]?.ToString()!=role || error!=""))
                throw new IOException("Wrong effective role");
            var clipboard=f.Host.Clipboard.Length<=80?f.Host.Clipboard:"length="+f.Host.Clipboard.Length;
            calls.Add(new{role,name,input,revision,loaded,result,error,clipboard,after=f.App.Revision,
                settings=Pick(JsonSerializer.SerializeToNode(f.App.Settings,json),Fields)});
        }
        foreach(var role in new[]{"user","tech","admin"}){
            await Step(role,"app.bootstrap");await Step(role,"session.get");
            await Step(role,"app.diagnostic");await Step(role,"app.copy",new{text="Journal fictif · été 🚲"});
            await Step(role,"settings.get");await Step(role,"settings.folder");
            await Step(role,"settings.save",new{stale=true});
        }
        foreach(var value in new object[]{new{},new{text=45},new{text=""},new{text="ligne 1\r\nligne 2 "},new{size=2_000_000},new{size=2_000_001}})
            await Step("tech","app.copy",value);
        foreach(var value in new object[]{new{columnPreparationMode="other"},new{maxPages=0},new{maxPages=10001},new{maxRows=0},new{maxRows=1000001},
            new{reconnectAttempts=6},new{reconnectAttempts=-1},new{listTimeoutSeconds=4},new{detailTimeoutSeconds=601},
            new{maxPages=1,maxRows=1,listTimeoutSeconds=5,detailTimeoutSeconds=600,reconnectAttempts=0,columnPreparationMode="current"},
            new{maxPages=10000,maxRows=1000000,listTimeoutSeconds=600,detailTimeoutSeconds=5,reconnectAttempts=5,columnPreparationMode="all"},
            new{columnPreparationMode="supervision"}})
            await Step("tech","settings.save",value);
        await Step("admin","settings.get");
        var data=SessionFixture.Data();data.SourceUrl=data.Provenance.RequestedUrl=f.App.Settings.PortalUrl;
        data.Title="Relevé de contrôle";
        f.App.LoadSessionFixture(data);loaded=true;
        foreach(var role in new[]{"tech","admin","user"})await Step(role,"session.get");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{initial,calls},json));
    }
}
