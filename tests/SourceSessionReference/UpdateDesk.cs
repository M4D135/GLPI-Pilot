// Real 6.4 handlers in SessionFixture and fail-only PrepareArchive against two
// disposable directories. Never call PrepareAsync with usable publication input,
// Authenticode, LaunchUpdater, any share, or the real workstation's profile.
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class UpdateDesk
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Client="GLPI-Pilot.exe", Index="wad/SHA256SUMS.txt", VersionFile="wad/version.json";
    const string Prod="GLPI-Pilot_9.4.0_PROD_Windows-x64.zip", Light="GLPI-Pilot_9.5.0_PROD-LIGHT_Windows-x64.zip";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static byte[] Zip(IEnumerable<KeyValuePair<string,string>> entries)
    {
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        foreach(var (name,value) in entries){
            var file=archive.CreateEntry(name,CompressionLevel.NoCompression);
            file.LastWriteTime=new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);
            file.ExternalAttributes=0;
            using var stream=file.Open();
            stream.Write(Encoding.UTF8.GetBytes(value));
        }
        return buffer.ToArray();
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var app=Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if(!OperatingSystem.IsWindows()||root.StartsWith(@"\\",StringComparison.Ordinal)
           ||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
           ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
           ||File.Exists(Path.Combine(app,Client))||File.Exists(Path.Combine(app,VersionFile)))
            throw new InvalidDataException("Expected private Windows fixture outside any installed pack");
        typeof(PilotApplication).GetField("_assignment",Fields)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        string role="user";
        void Profile(string r){
            role=r;f.App.UseOperatorFixture(role);
            if(typeof(PilotApplication).GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        var folder=Directory.CreateDirectory(Path.Combine(root,"diffusion")).FullName;
        var manifest=Path.Combine(folder,"SHA256SUMS.txt");
        var bad=Zip(new Dictionary<string,string>{{"a","b"}});
        File.WriteAllBytes(Path.Combine(root,"atelier.zip"),bad);
        File.WriteAllBytes(Path.Combine(root,"vide.zip"),[]);
        File.WriteAllBytes(Path.Combine(root,"partie.ZIP.001"),[1]);
        var calls=new List<object>();
        var tokens=new Dictionary<string,string>();
        var releases=new Dictionary<string,string>();
        string release="";
        void Publish(string id,string content){release=id;releases[id]=content;File.WriteAllText(manifest,content,new UTF8Encoding(false));}
        string? Folder(string? value)=>value switch{null=>null,""=>"",_ when value==folder=>"@folder",_=>throw new InvalidDataException("Unexpected folder")};
        var prepared=typeof(PilotApplication).GetField("_terrainPreparedUpdate",Fields)!;
        var archive=typeof(PilotApplication).GetField("_terrainUpdateArchive",Fields)!;
        async Task<string> Call(string command,object? args=null,string pick="")
        {
            long before=f.App.Revision;
            f.Host.OpenPath=pick.Length==0?null:Path.Combine(root,pick);
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["folder"]?.ToString()=="@folder")sent["folder"]=folder;
            if(sent["token"] is JsonValue t && tokens.TryGetValue(t.ToString(),out var raw))sent["token"]=raw;
            JsonNode? answer=null;
            string error="",alias="";
            if(prepared.GetValue(f.App)!=null)throw new InvalidDataException("A package was unexpectedly prepared");
            if(command=="prepareLocal"&&sent["sha256"]?.ToString().Length==64
                &&sent["commit"]?.ToString().Length==40)throw new InvalidDataException("No valid preparation in application context");
            try{answer=JsonNode.Parse((await f.Call("update."+command,sent)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
            if(answer?["installRoot"] is JsonValue location){
                if(location.ToString()!=app||answer["version"]?.ToString()!=AppPaths.ApplicationVersion)
                    throw new InvalidDataException("Unexpected application");
                answer["installRoot"]="@app";answer["version"]="@version";
                answer["sharedFolder"]=Folder(answer["sharedFolder"]?.ToString());
            }
            if(answer?["folder"] is JsonValue d)answer["folder"]=Folder(d.ToString());
            if(answer?["token"] is JsonValue token){
                if(command!="shared.find"||!Guid.TryParseExact(token.ToString(),"N",out _)||tokens.ContainsValue(token.ToString()))
                    throw new InvalidDataException("Unexpected handle");
                alias="offer"+(tokens.Count+1);tokens.Add(alias,token.ToString());answer["token"]=alias;
            }
            if(command is "prepareLocal" or "shared.prepare" or "prepareRollback" or "install" && error=="")
                throw new InvalidDataException("No test is allowed to prepare or install a pack");
            if(before!=f.App.Revision||prepared.GetValue(f.App)!=null||error.Contains(root,StringComparison.OrdinalIgnoreCase)
                ||answer?.ToJsonString().Contains("GLPI-Pilot-Checks-Session-")==true||f.Host.Clipboard!=""||f.Host.SaveRequests.Count!=0)
                throw new InvalidDataException("Unexpected side effect");
            var setting=Path.Combine(root,"update-share.json");
            var policy=UpdatePolicy.Load(Path.Combine(root,"update-policy.json"));
            var share=File.Exists(setting)?Folder(JsonSerializer.Deserialize<string>(File.ReadAllText(setting),Json)):"";
            var selected=Path.GetFileName(archive.GetValue(f.App) as string);
            var progress=f.Events.ToArray().Where(e=>e.Name=="update.progress").Select(e=>e.Data).ToArray();
            f.Events.Clear();
            calls.Add(new{role,command,args=input,pick,release,answer,error,policy,share,selected,progress});
            return alias;
        }
        Profile("user");
        foreach(var name in new[]{"state","policy","selectArchive","prepareLocal","prepareRollback","install","shared.pick","shared.find","shared.save","shared.prepare"})
            await Call(name);
        Profile("tech");await Call("state");await Call("shared.pick");await Call("policy",new{policy=new{}});
        Profile("admin");await Call("state");await Call("prepareLocal",new{path="atelier.zip"});await Call("install",new{token="invalid",confirmed=true});
        await Call("prepareRollback");await Call("prepareRollback",new{confirmed="yes"});await Call("prepareRollback",new{confirmed=true});
        await Call("policy");await Call("policy",new{policy="invalid"});await Call("policy",new{policy=new{pad=new string('x',2000)}});
        await Call("policy",new{policy=new{requireSignature=true}});
        await Call("policy",new{policy=new{trustedPublisherSha256="ABCD"}});
        await Call("policy",new{policy=new{trustedPublisherSha256=new string('g',64)}});
        await Call("policy",new{policy=new{trustedPublisherSha256=(string?)null}});
        var publisher=new string('A',64);
        await Call("policy",new{policy=new{requireSignature=true,trustedPublisherSha256=publisher}});
        await Call("state");await Call("policy",new{policy=new{requireSignature=false,trustedPublisherSha256=publisher}});
        await Call("policy",new{policy=new{}});await Call("state");
        await Call("shared.pick");await Call("shared.find");await Call("shared.find",new{consent=1});
        await Call("shared.find",new{consent=true});await Call("shared.prepare",new{token="none",consent=true});
        await Call("shared.save",new{folder="relative"});await Call("shared.save",new{folder=new string('a',3001)});
        await Call("shared.save",new{folder="@folder"});await Call("state");
        File.WriteAllBytes(Path.Combine(folder,Prod),bad);File.WriteAllBytes(Path.Combine(folder,Light),bad);
        var prod=Hash(bad)+"  "+Prod+"\n";
        var light=Hash(bad)+"  "+Light+"\n";
        Task<string> Find()=>Call("shared.find",new{consent=true});
        Task<string> Prepare(string token)=>Call("shared.prepare",new{token,consent=true});
        Publish("empty","");await Find();
        Publish("line","incorrect\n");await Find();
        Publish("duplicate",prod+prod);await Find();
        Publish("absent",prod.Replace("9.4.0","9.4.1"));await Find();
        Publish("ok",prod);var first=await Find();
        await Call("shared.prepare",new{token=first});await Prepare("unknown");
        Publish("changed",prod+light);await Prepare(first);var second=await Find();
        await Prepare(second);
        Publish("wrong",new string('b',64)+"  "+Prod+"\n");var third=await Find();await Prepare(third);
        Publish("ok",prod);var stale=await Find();
        await Call("shared.save",new{folder=" "});await Prepare(stale);await Call("state");
        await Call("selectArchive",new{path="atelier.zip"});
        foreach(var name in new[]{"vide.zip","partie.ZIP.001","absent.zip","atelier.zip",""})await Call("selectArchive",pick:name);
        await Call("state");await Call("prepareLocal");
        await Call("prepareLocal",new{sha256=new string('f',65)});
        await Call("prepareLocal",new{commit=new string('a',41)});
        await Call("prepareLocal",new{sha256=123});
        await Call("prepareLocal",new{sha256=Hash(bad),commit="zzz"});
        await Call("state");await Call("policy",new{policy=new{requireSignature=true,trustedPublisherSha256=publisher}});
        await Call("state");await Call("install");
        if(Directory.Exists(Path.Combine(root,"Updates"))&&Directory.EnumerateFiles(Path.Combine(root,"Updates"),"*",SearchOption.AllDirectories).Any())
            throw new InvalidDataException("A temporary file survived");
        var result=new{calls,releases,archiveBytes=bad,packages=Rejections(root)};
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(result,Json));
    }
    static object Rejections(string root)
    {
        var current=Directory.CreateDirectory(Path.Combine(root,"synthetic")).FullName;
        Directory.CreateDirectory(Path.Combine(current,"wad"));
        var exe=Path.Combine(current,Client);
        File.WriteAllText(exe,"Not executable");
        var stage=Path.Combine(root,"scratch");
        var zip=Path.Combine(root,"sample.zip");
        var prepare=typeof(UpdateService).GetMethod("PrepareArchive",BindingFlags.Static|BindingFlags.NonPublic)!;
        var samples=new List<object>();
        void Refuse(string name,Dictionary<string,string> files,string? expected=null,string commit="")
        {
            var bytes=Zip(files);File.WriteAllBytes(zip,bytes);
            var sha256=expected??Hash(bytes);
            try{
                prepare.Invoke(null,[zip,sha256,commit,current,stage,"6.4.0",false,CancellationToken.None]);
                throw new InvalidDataException("A reject-only pack was accepted: "+name);
            }
            catch(TargetInvocationException ex)when(ex.InnerException is InvalidDataException){
                if(Directory.Exists(stage)&&Directory.EnumerateFileSystemEntries(stage).Any()||File.ReadAllText(exe)!="Not executable")
                    throw new InvalidDataException("Unexpected change");
                samples.Add(new{name,bytes,sha256,commit,error=ex.InnerException!.Message});
            }
        }
        Refuse("hash",new(){{"ignored",""}},new string('f',64));
        Refuse("entries",new(){{"ignored",""}});
        foreach(var file in new[]{"wad/../x","wad/COm².txt","wad/NUL","wad/aux .data","wad/a:b","wad/"+new string('x',237),"models/x","other","wad/ok","wad/OK"}){
            var files=new Dictionary<string,string>{{Client,"text"},{"wad/other","text"},{file,"text"}};
            if(file=="wad/OK")files["wad/ok"]="text";
            Refuse(file.Length>240?"length":file,files);
        }
        var good=new string('d',64);
        foreach(var item in new[]{"no","duplicate","traversal","undeclared","driver"}){
            var list=item switch{
                "no"=>"bad",
                "duplicate"=>good+"  wad/foo\n"+good+"  wad/FOO",
                "traversal"=>good+"  wad/../x",
                "undeclared"=>good+"  "+Client,
                _=>good+"  "+Client+"\n"+good+"  "+VersionFile};
            Refuse(item,new(){{Client,"text"},{VersionFile,"{}"},{Index,list}});
        }
        foreach(var item in new[]{"target","commit","admin","version","sdk","runtime","resources","old"}){
            var files=new Dictionary<string,string>{{Client,"launcher"},{"wad/.playwright/node/win32_x64/node.exe","node"},{"wad/.playwright/package/cli.js","cli"}};
            if(item=="admin")files["GLPI-Pilot-Admin.exe"]="admin";
            if(item=="old")foreach(var n in new[]{"web/index.html","web/css/app.css","web/js/app.js","web/js/bridge.js","web/js/ui.js","licenses/WebView2-SDK-LICENSE.txt"})files["wad/"+n]="data";
            files[VersionFile]=JsonSerializer.Serialize(new{application="GLPI Pilot",version=item=="version"?"x":item=="old"?"6.4.0":"9.0.0",target=item=="target"?"win-arm64":"win-x64",
                distribution="PROD-LIGHT",source_commit=new string('a',40),self_contained=true,ui="webview2",webview2_sdk=item=="sdk"?"0":"1.0.1.0",
                webview2_loader="evergreen-installed",webview2_runtime=item=="runtime"?"1.0.1.0":"",executable_sha256=Hash(Encoding.UTF8.GetBytes(files[Client]))});
            files[Index]=string.Join("\n",files.Select(f=>Hash(Encoding.UTF8.GetBytes(f.Value))+"  "+f.Key));
            Refuse(item,files,commit:item=="commit"?new string('b',40):"");
        }
        return samples;
    }
}
