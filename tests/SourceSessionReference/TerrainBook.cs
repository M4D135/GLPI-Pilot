using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TerrainBook
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc", D="dddddddddddddddddddddddddddddddd";
    const string H="11111111111111111111111111111111", W="22222222222222222222222222222222";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(AppPaths.SettingsFile).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The city dictionary requires a disposable profile");
        var calls=new List<object>();var sources=new List<object>();
        var tokens=new Dictionary<string,string>();int version=0;string preview="",import="";
        const string filename="exemple.csv";
        const string csv="Type;Id;Nom;CodePostal\r\nVille;"+B+";Beta;00200\r\nVille;"+W+";Delta;00400\r\n";
        var file=Path.Combine(root,filename);
        File.WriteAllText(file,csv,new UTF8Encoding(true));
        var initial=f.App.Settings.Cities.Copy();
        string Saved()=>JsonSerializer.Serialize(f.App.Settings.Cities,Json);
        void Load(bool historical)
        {
            var data=SessionFixture.Data();
            data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
            data.Rows=[["41","Alpha et Wapiti","Nouveau","","Test Un"],["42","Beta","Clos","","Test Un"],
                       ["43","Zone sans repère","Nouveau","","Test Deux"],["44","Delta","Nouveau","",""]];
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            f.App.LoadSessionFixture(data,historical?new SnapshotDocument{Data=data,Dashboard=SessionFixture.MappingA(),
                Cities=new(),Queries=new()}:null);
            sources.Add(new{data.Headers,data.Rows,historical});
        }
        async Task Step(string name,object? raw=null,string role="tech",bool withFile=false)
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if(name is "configure" or "delete" or "reset" or "upsert" or "simulate" or "promote" or "preview" or "import" or "export")
                if(!input.ContainsKey("draftVersion"))input["draftVersion"]=version;
            if(name=="preview"&&!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
            if(name is "previewPage" or "apply" or "importPage" or "importApply")
                if(!input.ContainsKey("token"))input["token"]=name.StartsWith("import",StringComparison.Ordinal)?import:preview;
            var actual=input.DeepClone().AsObject();
            if(input["token"] is JsonNode label&&tokens.TryGetValue(label.GetValue<string>(),out var token))actual["token"]=token;
            var before=Saved();var revision=f.App.Revision;
            f.Events.Clear();f.App.UseOperatorFixture(role);f.Host.OpenPath=withFile?file:null;
            JsonObject? result=null;string error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call("terrain.reference."+name,actual),Json)!.AsObject();}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.Host.OpenPath=null;f.App.UseOperatorFixture("tech");}
            if(result?["draftVersion"] is JsonNode v)version=v.GetValue<int>();
            if(result?["token"] is JsonNode t)
            {
                var value=t.GetValue<string>();
                if(!Guid.TryParseExact(value,"N",out var g)||g==Guid.Empty)throw new InvalidDataException("Invalid preview identity");
                if(name is "preview" or "import")
                {
                    if(tokens.ContainsValue(value))throw new InvalidDataException("Preview reused");
                    var key="e"+(tokens.Count+1).ToString("D31");tokens.Add(key,value);
                    if(name=="preview")preview=key;else import=key;
                }
                result["token"]=tokens.Single(pair=>pair.Value==value).Key;
            }
            var applied=name=="apply"&&error=="";
            if(!applied&&(before!=Saved()||f.App.Revision!=revision))throw new InvalidDataException("Unexpected change at "+name);
            if(applied&&(!File.Exists(AppPaths.SettingsFile)||Saved()!=JsonSerializer.Serialize(AppSettings.Load().Cities,Json)))
                throw new InvalidDataException("Settings mismatch after reopening");
            var events=f.Events.Where(e=>e.Name is "settings.changed" or "session.changed" or "terrain.reference.changed")
                .Select(e=>e.Name).ToArray();
            if(!applied&&events.Length!=0)throw new InvalidDataException("Unexpected event at "+name);
            calls.Add(new{op="terrain.reference."+name,role,input,revision,next=f.App.Revision,source=sources.Count-1,
                withFile,result,error,events,saved=applied?f.App.Settings.Cities:null});
        }
        foreach(var name in new[]{"state","list","detail","lookup","upsert","delete","configure","reset","simulate","promote",
                 "preview","previewPage","apply","import","importPage","importApply","export"})
            await Step(name,role:"user");
        await Step("state");await Step("list");await Step("lookup",new{kind="header"});
        await Step("lookup",new{kind="technician"});await Step("detail",new{kind="city",id=A});
        await Step("list",new{kind="other"});await Step("lookup",new{kind="building"});
        await Step("list",new{offset=-1});await Step("list",new{limit=201});
        await Step("list",new{search=new string('x',119)+"🌍"});
        await Step("previewPage");await Step("apply");await Step("importPage");await Step("importApply");
        await Step("configure",new{draftVersion=0});await Step("configure");
        await Step("configure",new{sourcePriority=new[]{"title","title"}});
        await Step("preview",new{revision=f.App.Revision+1});
        await Step("upsert",new{kind="city"});await Step("upsert",new{kind="street",entry=new{}});
        await Step("upsert",new{kind="city",entry=new{id="invalid",name="Alpha"}});
        await Step("upsert",new{kind="city",entry=new{id=A,name="!!"}});
        await Step("upsert",new{kind="city",entry=new{id=A,name="Alpha",latitude=43}});
        await Step("upsert",new{kind="city",entry=new{id=A,name="Alpha",aliases=Enumerable.Repeat("X",13)}});
        await Step("upsert",new{kind="building",entry=new{id=H,siteId=S,name="Hall"}});
        await Step("upsert",new{kind="site",entry=new{id=S,cityId=A,name="Atelier"}});
        await Step("upsert",new{kind="city",entry=new{id=A,name=" Alpha ",aliases=new[]{"Alphé","ALPHE","A-ville"},
            postalCode=" 00100 ",region="Nord",sector="Un",latitude=43.25,longitude=1.5}});
        await Step("upsert",new{kind="city",entry=new{id=B,name="Beta",territoryPath="Est / Local"}});
        await Step("upsert",new{kind="site",entry=new{id=S,cityId=A,name="Atelier",openings=new[]{new{day=1,from="18:00",until="12:00"}}}});
        await Step("upsert",new{kind="site",entry=new{id=S,cityId=A,name="Atelier",address="Cour",aliases=new[]{"Wapiti"},
            openings=new[]{new{day=1,from="08:30",until="12:00"}},closedDates=new[]{"2026-03-16"}}});
        await Step("upsert",new{kind="site",entry=new{id=D,name="Dépôt"}});
        await Step("upsert",new{kind="building",entry=new{id=H,siteId=S,name="Hall",floor="RDC"}});
        foreach(var x in new[]{(kind:"city",id:A),(kind:"site",id:S),(kind:"building",id:H)})
        {await Step("detail",new{x.kind,x.id});await Step("list",new{x.kind});}
        await Step("list",new{offset=1,limit=1});await Step("list",new{kind="city",search=" nORd "});
        await Step("list",new{kind="site",search="Wapiti"});await Step("lookup",new{kind="site",parent=A});
        await Step("lookup",new{kind="place"});await Step("lookup",new{saved=true});
        await Step("delete",new{kind="city",id=A});await Step("delete",new{kind="site",id=S});
        await Step("delete",new{kind="site",id=H});await Step("delete",new{kind="site",id=D});
        await Step("simulate",new{title="🌍 Réseau Alpha"});
        await Step("simulate",new{title="Autre bâtiment"});await Step("simulate",new{title=""});
        await Step("simulate",new{title="Titre",context=new Dictionary<string,string>{{"", "vide"}}});
        await Step("promote",new{cityId=S,term="Salle"});
        await Step("promote",new{cityId=A,term="   "});
        await Step("promote",new{cityId=A,term="Salle",contextColumn="Site",requiredContext="Relais"});
        await Step("list",new{kind="city"});await Step("reset");await Step("state");
        await Step("upsert",new{kind="city",entry=new{id=A,name="Alpha"}});
        await Step("upsert",new{kind="city",entry=new{id=B,name="Beta"}});
        await Step("configure",new{sourcePriority=new[]{"manual","combined"},titleColumn="Titre",locationColumn="Lieu"});
        await Step("import");await Step("export");await Step("import",withFile:true);
        await Step("importPage",new{offset=1,limit=1});await Step("importPage",new{token="old"});
        await Step("importApply");await Step("importApply",new{confirmed=true});await Step("importPage");await Step("list");
        await Step("preview");await Step("previewPage",new{limit=0});await Step("previewPage",new{token="old"});
        await Step("apply");await Step("apply",new{confirmed=true},"admin");await Step("apply",new{confirmed=true});
        await Step("lookup",new{kind="place",saved=true});await Step("state");
        Load(false);
        await Step("state");await Step("lookup",new{kind="header"});await Step("lookup",new{kind="technician"});
        await Step("delete",new{kind="city",id=B});await Step("preview");await Step("previewPage",new{offset=1,limit=1});
        await Step("upsert",new{kind="city",entry=new{id=A,name="Alpha",aliases=new[]{"Wapiti"}}});
        await Step("apply",new{confirmed=true});await Step("preview");await Step("apply",new{confirmed=true});
        await Step("lookup",new{kind="header"});await Step("state");
        Load(true);await Step("state");await Step("lookup",new{saved=true});
        await Step("delete",new{kind="city",id=A});await Step("preview");await Step("apply",new{confirmed=true});
        await Step("state");await Step("lookup",new{saved=true});await Step("list");
        if(tokens.Count<4||calls.Count<95||!File.Exists(AppPaths.SettingsFile))
            throw new InvalidDataException("Incomplete reference exercise");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,initial,sources,csv,filename},Json));
    }
}
