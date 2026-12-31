// Real 6.4 backup handlers. The only databases used by the fixture are two
// new local SQLite files below the disposable test root. No reset, automatic
// startup, application of requested settings, external service or sharing.
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class BackupDesk
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const StringComparison Ord=StringComparison.OrdinalIgnoreCase;
    static void Check(bool ok){if(!ok)throw new IOException("Backup fixture containment or integrity check failed");}
    static void Private(string target){
        var path=Path.GetFullPath(target);
        Check(OperatingSystem.IsWindows()&&!path.StartsWith(@"\\",StringComparison.Ordinal)
            &&new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Fixed);
        var parts=new Stack<DirectoryInfo>();
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)parts.Push(dir);
        foreach(var dir in parts)if(dir.Exists)Check((dir.Attributes&FileAttributes.ReparsePoint)==0);
    }
    static void CheckEntries(string folder){
        foreach(var item in new DirectoryInfo(folder).EnumerateFileSystemInfos()){
            Check((item.Attributes&FileAttributes.ReparsePoint)==0);
            if(item is DirectoryInfo dir)CheckEntries(dir.FullName);
        }
    }
    static string Id(int n)=>n.ToString("x32");
    static TeamWorkspaceItem Note(int n,string suffix="")=>new(){
        Id=Id(n),Kind="note",Title="Note témoin "+n+suffix,Body="Texte synthétique "+n,Status="open"
    };
    public static async Task Run(string path, bool technicianOnly = false)
    {
        Private(Path.GetTempPath());
        Private(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Check(!File.Exists(path)&&!Directory.Exists(path));
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        Private(root);
        var prefix="GLPI-Pilot-Checks-Session-";
        Check(string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),Path.GetDirectoryName(root),Ord)
            &&Path.GetFileName(root).StartsWith(prefix,StringComparison.Ordinal)
            &&Guid.TryParseExact(Path.GetFileName(root)[prefix.Length..],"N",out _)
            &&!Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,Ord));
        var settings=Path.Combine(root,"settings.json");
        var folder=Path.Combine(root,"Backups");
        void Isolated(){
            Check(!f.App.IsTestMode&&string.Equals(root,AppPaths.TestDataRoot,Ord)
                &&string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),Ord)
                &&string.Equals(AppPaths.SettingsFile,settings,Ord));
            Private(root);CheckEntries(root);
        }
        Isolated();
        Check(!Directory.Exists(folder)&&!File.Exists(settings));
        // A second run keeps the technician ceiling throughout, including after a refusal.
        var ceiling = technicianOnly ? "tech" : "admin";
        typeof(PilotApplication).GetField("_assignment",Fields)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment(ceiling,"tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new IOException("Unexpected model invocation"));
        var prefField=typeof(PilotApplication).GetField("_libraryPreferences",Fields)!;
        var storeField=typeof(PilotApplication).GetField("_teamWorkspace",Fields)!;
        TeamWorkspaceStore Open(string leaf){
            Isolated();
            Check(leaf is "first" or "second");
            var dir=Path.Combine(root,leaf);
            Check(!Directory.Exists(dir)&&!File.Exists(dir));
            Directory.CreateDirectory(dir);Private(dir);
            var prefs=new LibraryPreferences{LocalFolder=dir,SyncMode="local",AutoSync=false};
            Check(!prefs.SharingEnabled&&Path.GetDirectoryName(Path.GetFullPath(prefs.DatabasePath))==dir&&!File.Exists(prefs.DatabasePath));
            var team=new TeamWorkspaceStore(prefs.DatabasePath);
            Check(team.DatabasePath==prefs.DatabasePath);
            prefField.SetValue(f.App,prefs);storeField.SetValue(f.App,team);
            return team;
        }
        var team=Open("first");
        void Guard(){
            Isolated();
            Check(prefField.GetValue(f.App) is LibraryPreferences p&&!p.SharingEnabled&&!p.AutoSync&&p.DatabasePath==team.DatabasePath
                &&ReferenceEquals(storeField.GetValue(f.App),team)&&Path.GetFullPath(team.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,Ord));
        }
        string role=ceiling,setup="";
        void Profile(string r){
            role=r;f.App.UseOperatorFixture(role);
            Check(typeof(PilotApplication).GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()==role);
        }
        // Verify all variable copy metadata against the actual files before
        // replacing names, compressed sizes and local times by stable markers.
        var names=new Dictionary<string,string>();
        var clocks=new Dictionary<string,DateTimeOffset>();
        var known=new Dictionary<string,long>();
        string Alias(string name)=>name==""?"":names.Single(pair=>pair.Value==name).Key;
        void Observe(string key){
            var files=Directory.EnumerateFiles(folder,"before-*.zip").Select(p=>Path.GetFileName(p))
                .Where(n=>!names.ContainsValue(n)).ToArray();
            Check(files.Length==1&&files[0].StartsWith("before-",StringComparison.Ordinal));
            names.Add(key,files[0]);
        }
        JsonObject State(JsonObject state){
            var seen=new HashSet<string>();
            var last=DateTimeOffset.MaxValue;
            foreach(var entry in state["copies"]!.AsArray()){
                var row=entry!.AsObject();
                var raw=row["name"]!.GetValue<string>();
                var key=Alias(raw);
                var actual=new FileInfo(Path.Combine(folder,raw));
                var bytes=row["bytes"]!.GetValue<long>();
                var stamp=row["createdAt"]!.GetValue<DateTimeOffset>();
                Check(seen.Add(key)&&actual.Exists&&bytes==actual.Length&&bytes>0&&stamp<=last);
                Check((!clocks.TryGetValue(key,out var prev)||prev==stamp)&&(!known.TryGetValue(key,out var old)||old==bytes));
                clocks[key]=stamp;known[key]=bytes;last=stamp;
                if(row["readable"]!.GetValue<bool>()){
                    using var archive=ZipFile.OpenRead(actual.FullName);
                    using var input=archive.GetEntry("manifest.json")!.Open();
                    var manifest=JsonNode.Parse(input)!;
                    Check(manifest["createdAt"]!.GetValue<DateTimeOffset>()==stamp);
                    foreach(var part in manifest["files"]!.AsArray())
                        Check(part!["name"]!.ToString() is "settings.json" or "workspace.jsonl");
                    foreach(var field in new[]{"beforeVersion","previousVersion"}){
                        var value=row[field]!.ToString();Check(value==""||value==AppPaths.ApplicationVersion);
                        if(value!="")row[field]="@version";
                    }
                }
                row["name"]=key;row["createdAt"]="@time";row["bytes"]=1;
            }
            Check(seen.SetEquals(names.Keys));
            foreach(var marker in new[]{"refused","requested"})state[marker]=Alias(state[marker]!.GetValue<string>());
            return state;
        }
        var calls=new List<object>();
        async Task Call(string command,object? rawArgs=null,string made=""){
            Guard();f.Events.Clear();
            var before=f.App.Revision;
            var args=JsonSerializer.SerializeToNode(rawArgs??new{},Json)!.AsObject();
            var sent=args.DeepClone().AsObject();
            if(sent["name"] is JsonValue name&&names.TryGetValue(name.ToString(),out var actual))sent["name"]=actual;
            JsonObject? answer=null;
            string error="";
            try{answer=JsonNode.Parse((await f.Call("backup."+command,sent)).GetRawText())!.AsObject();}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
            Guard();
            if(made!=""){Check(answer!=null);Observe(made);}
            if(answer?["state"] is JsonObject nested)State(nested);
            else if(answer?["copies"]!=null)State(answer);
            Check(f.Host.Clipboard==""&&f.Host.SaveRequests.Count==0&&before==f.App.Revision
                &&!error.Contains(root,Ord)&&!error.Contains("GLPI-Pilot-Checks-",Ord));
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "library.changed").Select(e=>new{e.Name,e.Data}).ToArray();
            var rows=new List<object>();
            for(int i=1;i<=4;i++)if(await team.GetAsync(Id(i)) is { } item)
                rows.Add(new{item.Id,item.Title,item.Deleted,item.Revision,item.Pending});
            calls.Add(new{role,command,args,made,setup,answer,error,events,rows,
                requested=Alias(StartupBackupService.RequestedRestore(root)),refused=Alias(StartupBackupService.RefusedRestore(root))});
            setup="";
        }

        Profile("user");
        foreach(var cmd in new[]{"list","create","preview","settings","restore"})await Call(cmd);
        Profile(ceiling);
        await Call("list");await Call("create");await Call("list");
        await Call("preview");await Call("preview",new{name=9});
        await Call("preview",new{name=new string('x',201)});
        await Call("preview",new{name=@"..\invalid.zip"});
        await Call("settings");await Call("settings",new{confirmed="yes"});
        await Call("settings",new{confirmed=true,name="absent"});
        await Call("restore");await Call("restore",new{confirmed=7});
        await Call("restore",new{confirmed=true,name="absent"});
        Guard();
        for(int i=1;i<=4;i++)await team.SaveAsync(Note(i),null);
        setup="notes";
        await Call("create",null,"@notes");await Call("preview",new{name="@notes"});
        await Call("settings",new{name="@notes",confirmed=true});
        Guard();
        using(var s=new FileStream(settings,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            s.Write(Encoding.UTF8.GetBytes("""{"label":"Réglages témoins"}"""));
        setup="settings";
        await Call("create",null,"@mixed");await Call("create");await Call("list");
        Profile("tech");
        await Call("list");await Call("create");await Call("preview",new{name="@mixed"});
        await Call("restore",new{name="@mixed"});await Call("settings",new{name="@mixed"});
        Profile(ceiling);
        team=Open("second");Guard();
        await team.SaveAsync(Note(1),null);
        await team.SaveAsync(Note(2," modifiée"),null);
        var removed=await team.SaveAsync(Note(3),null);await team.RemoveAsync(removed.Id,removed.Revision);
        setup="second";
        await Call("preview",new{name="@mixed"});
        await Call("restore",new{name="@mixed",confirmed=true,missing=0});
        await Call("restore",new{name="@mixed",confirmed=true,deleted="yes"});
        await Call("restore",new{name="@mixed",confirmed=true,changed=1});
        await Call("restore",new{name="@mixed",confirmed=true,missing=false});
        await Call("restore",new{name="@mixed",confirmed=true});
        await Call("preview",new{name="@mixed"});
        await Call("restore",new{name="@mixed",confirmed=true,missing=false,deleted=true,changed=true});
        await Call("preview",new{name="@mixed"});
        await Call("settings",new{name="@mixed",confirmed=false});
        await Call("settings",new{name="@mixed",confirmed=true});await Call("list");
        await Call("settings",new{name="@mixed",confirmed=true});
        // Read a synthetically supplied workspace addition, including one
        // unrecognised line and a result page above the 50-row display limit.
        Guard();
        var rows=string.Join('\n',Enumerable.Range(5,53).Select(n=>TeamWorkspaceCodec.Write(Note(n))))+"\n{}\n";
        StartupBackupService.Create(root,AppPaths.ApplicationVersion,[(StartupBackupService.WorkspaceEntry,Encoding.UTF8.GetBytes(rows))]);
        Observe("@long");setup="long";await Call("preview",new{name="@long"});
        Guard();
        using(var zip=ZipFile.Open(Path.Combine(folder,"before-absent.zip"),ZipArchiveMode.Create))
            using(var output=zip.CreateEntry("nothing").Open())output.WriteByte(0);
        Observe("@broken");setup="broken";await Call("list");
        await Call("preview",new{name="@broken"});
        await Call("settings",new{name="@broken",confirmed=true});
        await Call("restore",new{name="@broken",confirmed=true});
        Profile("user");
        foreach(var cmd in new[]{"list","create","preview","settings","restore"})await Call(cmd,new{name="@mixed",confirmed=true});
        Profile(ceiling);await Call("list");
        Guard();
        Check(File.ReadAllText(settings)=="""{"label":"Réglages témoins"}"""&&StartupBackupService.RequestedRestore(root)==names["@mixed"]
            &&StartupBackupService.RefusedRestore(root)=="");
        var result=JsonSerializer.SerializeToUtf8Bytes(new{calls},Json);
        Check(!Encoding.UTF8.GetString(result).Contains(root,Ord));
        using var outputFile=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        outputFile.Write(result);
    }
}
