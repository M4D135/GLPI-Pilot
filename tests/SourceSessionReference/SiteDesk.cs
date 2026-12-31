// Real 6.4 request handlers, temporary private profile, local hand-written
// publications. A picker can return only the controlled export root or null.
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class SiteDesk
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        C="cccccccccccccccccccccccccccccccc", D="dddddddddddddddddddddddddddddddd",
        E="eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", F="ffffffffffffffffffffffffffffffff",
        H="11111111111111111111111111111111", W="22222222222222222222222222222222",
        R="33333333333333333333333333333333";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string FileName=SharedUpdateSource.SiteFile, Sum=SharedUpdateSource.SiteHashes;
    const string Preview="update.sites.preview", Page="update.sites.page", Apply="update.sites.apply", Export="admin.sites.export";
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    sealed class Picker(string target):IPilotHost
    {
        public bool Accept;
        public int Picks;
        public Task<string?> PickFolderAsync(string title){Picks++;return Task.FromResult(Accept?target:null);}
        public Task<string?> OpenFileAsync(string title,string filter)=>throw new IOException("Unexpected file selection");
        public Task<string?> SaveFileAsync(string title,string filter,string name)=>throw new IOException("Unexpected file save");
        public Task SetClipboardAsync(string text)=>throw new IOException("No clipboard");
        public Task OpenExternalAsync(string url)=>throw new IOException("No navigation");
        public Task CloseAsync()=>Task.CompletedTask;
        public Task<byte[]> CapturePngAsync()=>throw new IOException("No screen");
        public Task PrintPdfAsync(string path)=>throw new IOException("No printer");
        public Task<bool> NotifyAsync(string title,string message)=>Task.FromResult(false);
    }

    static CityDefinition Common()=>new(){Id=B,Name="Beta",PostalCode="00200"};
    static CitySettings Initial()=>new(){
        TitleColumn="Titre",LocationColumn="Lieu",SourcePriority=["manual","combined","title"],
        Cities=[new(){Id=A,Name="Alpha",Aliases=["Nord","Sud"],PostalCode="00001"},Common()],
        Sites=[new(){Id=C,CityId=A,Name="Ancien",Contact="Accueil",ClosedDates=["2026-01-01"]}],
        Buildings=[new(){Id=H,SiteId=C,Name="Bureau",Floor="RDC"}]
    };
    static CitySettings Incoming()=>new(){
        Cities=[new(){Id=A,Name="Alpha étendue",Aliases=["Nord | Sud","Accueil; Test","Nom \"test\""],
            PostalCode="00990",Region="Région ouest",Department="01",Sector="Support",TerritoryPath="Secteur A/Groupe B",
            Latitude=45.625,Longitude=-1.375,ExcludedTerms=["hors zone","équipement"],
            Rules=[new(){Id=R,Term="bureau",RequiredTerms=["école"],ExcludedTerms=["mobile"],Priority=22,ContextColumn="Lieu"}]},
            Common(),new(){Id=D,Name="Nouvelle ville",Aliases=["Bourg; Parc"],PostalCode="00400"}],
        Sites=[new(){Id=C,CityId=D,Name="@Atelier",Aliases=["N°1","A | B"],Address="12 ; rue \"Bleue\"",
            Latitude=46.5,Longitude=-2.25,Contact="=FICTIF",Equipment="~glpi-text-v1:exemple",
            Openings=[new(){Day=DayOfWeek.Monday,From="08:30",Until="17:45"}],ClosedDates=["2026-12-24","2026-12-25"]},
            new(){Id=E,Name="Site libre",Aliases=["Un","Deux"],Contact="+12345",Equipment="'Unité"},
            new(){Id=F,Name="Rattaché",CityId=A,Contact="~glpi-list-v1:réserve",Equipment="\u200b=Test"}],
        Buildings=[new(){Id=H,SiteId=E,Name="Bureau",Floor="-1"},new(){Id=W,SiteId=C,Name="Annexe",Floor="Étage 2",Aliases=["Salle 1","Salle 2"]}]
    };

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        string root=Path.GetFullPath(f.Root);
        if(!OperatingSystem.IsWindows()||root.StartsWith(@"\\",StringComparison.Ordinal)
            ||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(AppPaths.SettingsFile).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Expected a private Windows test profile");
        string Local(string part)=>Directory.CreateDirectory(Path.Combine(root,part)).FullName;
        var share=Local("publication");var exports=Local("exports-sites");var other=Local("alternative");
        var picker=new Picker(exports);
        var settings=f.App.Settings.Copy();
        settings.Cities=Initial();settings.Cities.Validate();
        await using var app=new PilotApplication(picker,(name,data)=>f.Events.Enqueue((name,data)),settings,
            snapshots:new SnapshotStore(Local("historique-test")));
        // Ceiling on this disposable application only, never on a workstation.
        typeof(PilotApplication).GetField("_assignment",Fields)!.SetValue(app,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        app.SealRelaisMemoryFixture();
        app.ScriptRelaisModelFixture((_,_,_)=>throw new IOException("Unexpected model invocation"));
        string role="admin";
        void Profile(string r){
            role=r;app.UseOperatorFixture(role);
            if(typeof(PilotApplication).GetProperty("CurrentAudience",Fields)!.GetValue(app)?.ToString()!=role)
                throw new IOException("Wrong profile");
        }
        var draft=typeof(PilotApplication).GetField("_sitePatchDraft",Fields)!;
        var cityDraft=typeof(PilotApplication).GetField("_terrainCityDraft",Fields)!;
        var tokens=new Dictionary<string,string>();
        var payloads=new Dictionary<string,object>();
        var calls=new List<object>();var states=new List<JsonNode>();
        var pubFile=Path.Combine(share,FileName);var sumFile=Path.Combine(share,Sum);
        SitePatchFormat.Write(Incoming(),pubFile);
        var original=File.ReadAllBytes(pubFile);
        string manifest=Hash(original)+"  "+FileName+"\n";
        string publish="",folder="",last="",setup="";
        bool dirty=false,historical=false;
        void Publish(string id,byte[] bytes,string? inventory=null)
        {
            var checksum=inventory??(Hash(bytes)+"  "+FileName+"\n");
            File.WriteAllBytes(pubFile,bytes);File.WriteAllText(sumFile,checksum,new UTF8Encoding(false));
            publish=id;
            payloads[id]=new{csv=Convert.ToBase64String(bytes),manifest=checksum};
        }
        byte[] Replace(string from,string to)
        {
            var csv=Encoding.UTF8.GetString(original);
            if(!csv.Contains(from,StringComparison.Ordinal))throw new IOException("Missing sample column: "+from);
            return Encoding.UTF8.GetBytes(csv.Replace(from,to,StringComparison.Ordinal));
        }
        void DirectoryChoice(string name)
        {
            folder=name;
            var where=name switch{""=>"", "original"=>share, "other"=>other,_=>throw new IOException("Unexpected folder")};
            File.WriteAllText(Path.Combine(root,"update-share.json"),JsonSerializer.Serialize(where,Json),new UTF8Encoding(false));
        }
        JsonNode Snapshot()=>JsonSerializer.SerializeToNode(app.Settings.Cities,Json)!;
        int State(){
            var now=Snapshot();
            var index=states.FindIndex(item=>JsonNode.DeepEquals(item,now));
            if(index<0){index=states.Count;states.Add(now);}
            return index;
        }
        int initial=State();
        string Backups()=>Path.Combine(root,"Backups");
        int Count()=>Directory.Exists(Backups())?Directory.GetFiles(Backups(),"sites-avant-patch-*.json").Length:0;
        async Task Call(string command,object? raw=null,bool pick=false)
        {
            var args=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if((command==Page||command==Apply)&&!args.ContainsKey("token"))args["token"]=last;
            var sent=args.DeepClone().AsObject();
            if(sent["token"] is JsonValue t&&tokens.TryGetValue(t.ToString(),out var value))sent["token"]=value;
            var before=State();var backups=Count();var revision=app.Revision;
            f.Events.Clear();picker.Accept=pick;picker.Picks=0;
            JsonObject? answer=null;
            string error="";object? output=null;
            try{
                var result=await app.ExecuteAsync(command,JsonSerializer.SerializeToElement(sent,Json));
                answer=JsonSerializer.SerializeToNode(result,Json)!.AsObject();
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
            if(error.Contains(root,StringComparison.OrdinalIgnoreCase))throw new IOException("Unstable path-bearing error");
            if(answer?["token"] is JsonValue id){
                var actual=id.ToString();
                if(!Guid.TryParseExact(actual,"N",out var guid)||guid==Guid.Empty)throw new IOException("Expected a fresh preview");
                if(command==Preview){
                    if(tokens.ContainsValue(actual))throw new IOException("Reused preview");
                    last="e"+(tokens.Count+1).ToString("D31");tokens.Add(last,actual);
                    var current=draft.GetValue(app)??throw new IOException("Missing preview");
                    var expiry=(DateTimeOffset)current.GetType().GetProperty("Expires")!.GetValue(current)!;
                    if((expiry-DateTimeOffset.UtcNow).TotalMinutes is <29 or >30.01)throw new IOException("Wrong validity");
                }
                answer["token"]=tokens.Single(pair=>pair.Value==actual).Key;
            }
            if(answer?["folder"] is JsonValue location){
                var target=Path.GetFullPath(location.ToString());
                if(Path.GetDirectoryName(target)!=exports||!Regex.IsMatch(Path.GetFileName(target),@"^GLPI-Pilot-Sites-\d{8}-\d{6}-[a-f0-9]{8}$")
                    ||Directory.GetFileSystemEntries(target).Length!=2)throw new IOException("Unexpected export path");
                var bytes=File.ReadAllBytes(Path.Combine(target,FileName));
                var checksum=File.ReadAllText(Path.Combine(target,Sum));
                if(checksum!=Hash(bytes)+"  "+FileName+"\n"||answer["sha256"]?.ToString()!=Hash(bytes))throw new IOException("Unexpected export hash");
                output=new{csv=Convert.ToBase64String(bytes),manifest=checksum};
                answer["folder"]="@export";
            }
            if(answer?["backupPath"] is JsonValue saved){
                if(saved.ToString().Length>0){
                    var backup=Path.GetFullPath(saved.ToString());
                    if(Path.GetDirectoryName(backup)!=Backups()||!File.Exists(backup)||Count()!=backups+1)throw new IOException("Missing snapshot");
                    var old=JsonNode.Parse(File.ReadAllText(backup))!["Settings"]!["Cities"]!.Deserialize<CitySettings>(Json)!;
                    if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(old,Json),states[before]))throw new IOException("Wrong snapshot contents");
                    answer["backupPath"]="@backup";
                }else if(Count()!=backups)throw new IOException("Spurious snapshot");
                var loaded=AppSettings.Load();
                if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(loaded.Cities,Json),Snapshot())||loaded.SitePatchAppliedHash!=app.Settings.SitePatchAppliedHash)
                    throw new IOException("Lost update");
            }
            var events=f.Events.Count(e=>e.Name=="terrain.reference.changed");
            var currentDraft=draft.GetValue(app);
            var active=currentDraft==null?"":tokens.Single(pair=>pair.Value==(string)currentDraft.GetType().GetProperty("Token")!.GetValue(currentDraft)!).Key;
            calls.Add(new{role,command,args,pick,setup,dirty,historical,publish,folder,answer,error,active,output,before,after=State(),
                hash=app.Settings.SitePatchAppliedHash,backups=Count(),events,picks=picker.Picks,revision=app.Revision-revision});
            setup="";
        }

        Profile("user");foreach(var op in new[]{Preview,Page,Apply,Export})await Call(op,pick:true);
        Profile("tech");await Call(Export,pick:true);await Call(Preview);
        Profile("admin");await Call(Export);await Call(Export,pick:true);
        await Call(Preview);await Call(Page);await Call(Apply,new{confirmed=true});
        DirectoryChoice("original");
        Publish("empty",[]);await Call(Preview);
        Publish("wrong",original,"??\n");await Call(Preview);
        Publish("other",original,manifest.Replace(FileName,"Autre.csv"));await Call(Preview);
        Publish("duplicates",original,manifest+manifest);await Call(Preview);
        Publish("mismatch",original,new string('0',64)+"  "+FileName+"\n");await Call(Preview);
        Publish("header",Replace("CodePostal","CodeAutre"));await Call(Preview);
        Publish("guid",Replace(A,new string('0',32)));await Call(Preview);
        Publish("text",Replace("~glpi-text-v1:","~glpi-text-v1:!"));await Call(Preview);
        Publish("list",Replace("~glpi-list-v1:","~glpi-list-v1:!"));await Call(Preview);
        Publish("raw",Replace("~glpi-list-v1:","liste:"));await Call(Preview);
        Publish("duplicate-city",Replace(B,A));await Call(Preview);
        Publish("valid",original);await Call(Preview);
        if(last.Length==0)throw new IOException("Baseline preview failed");
        var first=last;
        await Call(Page,new{offset=1,limit=2});await Call(Page,new{offset=1000000,limit=200});
        await Call(Page,new{offset=-1});await Call(Page,new{offset=1000001});await Call(Page,new{limit=0});await Call(Page,new{limit=201});
        await Call(Page,new{token="unknown"});await Call(Page,new{token=new string('a',41)});await Call(Page,new{token=7});
        await Call(Apply);await Call(Apply,new{confirmed=false});await Call(Apply,new{confirmed="yes"});
        await Call(Apply,new{token="stale",confirmed=false});
        Profile("user");await Call(Apply,new{confirmed=true});await Call(Page);
        Profile("admin");
        await Call(Preview);await Call(Page,new{token=first});await Call(Page,new{offset=3,limit=5});
        var holder=draft.GetValue(app)!;
        holder.GetType().GetProperty("Expires")!.SetValue(holder,DateTimeOffset.UtcNow.AddSeconds(-1));
        setup="expire";await Call(Page);await Call(Apply,new{confirmed=true});
        await Call(Preview);
        DirectoryChoice("other");await Call(Page);await Call(Apply,new{confirmed=true});DirectoryChoice("original");await Call(Page);
        dirty=true;cityDraft.SetValue(app,app.Settings.Cities.Copy());await Call(Page);await Call(Apply,new{confirmed=true});await Call(Preview);await Call(Export,pick:true);
        dirty=false;cityDraft.SetValue(app,null);await Call(Page);
        app.Settings.Cities.TitleColumn="Autre";setup="change";await Call(Page);await Call(Apply,new{confirmed=true});
        app.Settings.Cities.TitleColumn="Titre";setup="restore";await Call(Page);
        Publish("changed",Replace("00990","00880"));await Call(Apply,new{confirmed=true});await Call(Page);
        Publish("tampered",Replace("00990","00770"),manifest);await Call(Apply,new{confirmed=true});await Call(Page);
        Publish("valid",original);await Call(Apply,new{confirmed=true});await Call(Page);await Call(Apply,new{confirmed=true});
        if(Count()!=1||app.Settings.SitePatchAppliedHash!=Hash(original))throw new IOException("Missing verified write");
        await Call(Export,pick:true);await Call(Preview);await Call(Apply,new{confirmed=true});
        await Call(Preview);
        Publish("wrong",original,"??\n");await Call(Preview);await Call(Page);
        Publish("valid",original);
        Profile("tech");await Call(Preview);await Call(Page);await Call(Apply,new{confirmed=true});
        Profile("admin");await Call(Preview);
        historical=true;
        var data=SessionFixture.Data();
        app.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=SessionFixture.MappingA(),Cities=new(),Queries=new()});
        await Call(Preview);await Call(Page);await Call(Apply,new{confirmed=true});await Call(Export,pick:true);
        await using var destination=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(destination,new{initial,states,payloads,calls},Json);
    }
}
