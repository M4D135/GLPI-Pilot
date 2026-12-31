using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class PopulationBook
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string C="cccccccccccccccccccccccccccccccc", D="dddddddddddddddddddddddddddddddd";
    const string Home="https://pop.invalid/glpi/front/ticket.php?b=3&start=15&a=2";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Populations require a disposable profile");
        var book=Path.Combine(root,"site-populations.json");
        if(File.Exists(book))throw new InvalidDataException("A fresh fixture is required");
        f.App.Settings.Cities.Sites=[new SiteDefinition{Id=A,Name="École A",CityId=C},new SiteDefinition{Id=B,Name="Atelier B"}];
        var sites=f.App.Settings.Cities.Sites.Select(s=>new{s.Id,s.Name,s.CityId}).ToArray();
        var calls=new List<object>();var sources=new List<object>();
        var tokens=new Dictionary<string,string>();string preview="";
        var files=new Dictionary<string,JsonNode>();
        string Load(string scope,bool search=true,bool verified=true,string? archive=null)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Home;
            data.Provenance.SearchVerified=search;data.Provenance.ScopeVerified=verified;
            data.Provenance.ScopeFingerprint=scope;data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExtractedAt=new DateTimeOffset(2026,10,22,0,5,0,TimeSpan.FromHours(2));
            f.App.LoadSessionFixture(data,archive is null?null:new SnapshotDocument{Data=data,
                Dashboard=SessionFixture.MappingA(),Cities=new(),Queries=new(),Metadata=new SnapshotMetadata{SourceKey=archive}});
            sources.Add(new{source=Home,sourceKind="browser",date=data.ExtractedAt,historical=archive!=null,archive,
                provenance=new{data.Provenance.RequestedUrl,data.Provenance.ScopeFingerprint,data.Provenance.SearchVerified,data.Provenance.ScopeVerified}});
            return archive??SnapshotStore.SourceKey(data);
        }
        IReadOnlyList<SitePopulationEntry> Read()=>new AnalyticsPopulationStore(book).Load();
        async Task Step(string name,object? raw=null,string role="tech",string file="")
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if(name=="upsert"&&!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
            if(name=="import.commit"&&!input.ContainsKey("previewId"))input["previewId"]=preview;
            var actual=input.DeepClone().AsObject();
            if(input["previewId"] is JsonNode label&&tokens.TryGetValue(label.GetValue<string>(),out var token))actual["previewId"]=token;
            var before=JsonSerializer.Serialize(Read(),Json);var revision=f.App.Revision;
            f.Events.Clear();f.App.UseOperatorFixture(role);
            string? selected=file.Length==0?null:Path.Combine(root,file);
            f.Host.OpenPath=name=="import.preview"?selected:null;f.Host.SavePath=name=="export"?selected:null;
            JsonObject? result=null;string error="";JsonNode? exported=null;
            try{result=JsonSerializer.SerializeToNode(await f.Call("populations."+name,actual),Json)!.AsObject();}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.Host.OpenPath=f.Host.SavePath=null;f.App.UseOperatorFixture("tech");}
            if(result?["previewId"] is JsonNode id)
            {
                var value=id.GetValue<string>();
                if(!Guid.TryParseExact(value,"N",out var g)||g==Guid.Empty||tokens.ContainsValue(value))
                    throw new InvalidDataException("Expected a new preview identity");
                preview="e"+(tokens.Count+1).ToString("D31");tokens.Add(preview,value);result["previewId"]=preview;
            }
            if(result?["path"] is JsonNode output)
            {
                if(selected is null||output.GetValue<string>()!=selected||JsonSerializer.Serialize(AnalyticsPopulationStore.Read(selected),Json)!=before)
                    throw new InvalidDataException("Invalid exported inventory");
                result["path"]=file;exported=JsonNode.Parse(File.ReadAllBytes(selected));
            }
            var changed=error==""&&(name is "upsert" or "delete" or "import.commit");
            var saved=Read();
            var events=f.Events.Where(e=>e.Name=="populations.changed").Select(e=>e.Data).ToArray();
            if(f.App.Revision!=revision||events.Length!=(changed?1:0)||(!changed&&JsonSerializer.Serialize(saved,Json)!=before))
                throw new InvalidDataException("Unexpected inventory effect at "+name);
            calls.Add(new{op="populations."+name,role,input,revision,source=sources.Count-1,file,result,error,events,
                saved=changed?saved:null,exported});
        }
        foreach(var name in new[]{"list","upsert","delete","import.preview","import.commit","export"})
            await Step(name,role:"user");
        await Step("list");await Step("list",role:"admin");await Step("upsert");await Step("delete");
        await Step("export");await Step("export",file:"empty.json");await Step("import.preview");await Step("import.commit");
        await Step("list",new{offset=-1});await Step("list",new{limit=0});await Step("list",new{limit=201});
        await Step("list",new{sourceKey=new string('x',199)+"🌍"});
        Load("synthetic-A",search:false);await Step("list");await Step("upsert");
        Load("synthetic-A",verified:false);await Step("list");await Step("upsert");
        var key=Load("synthetic-A");
        SitePopulationEntry Row(string site=A,int n=30,string unit="people",string from="2024-02-29",string until="2026-10-22")
            =>new(){SiteId=site,SiteLabel=site==A?"École A":"Atelier B",SourceKey=key,Count=n,Unit=unit,
                FromDate=from,UntilDate=until,Reference="Recensement synthétique"};
        var first=Row();var seats=Row(unit:"workstations");var next=Row(n:41,from:"2026-10-23",until:"2029-01-01");
        var other=Row(B);other.SourceKey="autre-source";
        await Step("list");await Step("upsert",new{revision=-1,entry=first});await Step("upsert");
        await Step("upsert",new{entry=(object?)null});await Step("upsert",new{entry=other});
        await Step("upsert",new{entry=Row(D)});
        foreach(var entry in new[]{Row(n:0),Row(n:1000000001),Row(unit:"users"),Row(from:"2023-02-29"),Row(from:"2024-2-29"),
                Row(from:"2027-01-01"),Row(from:"0000-01-01")})await Step("upsert",new{entry});
        var invalid=Row();invalid.SiteLabel=new string('x',299)+"🌍";await Step("upsert",new{entry=invalid});
        invalid=Row();invalid.Reference=new string('a',999)+"🌍";await Step("upsert",new{entry=invalid});
        await Step("upsert",new{entry=first,previous=(object?)null});
        await Step("upsert",new{entry=first});await Step("upsert",new{entry=Row(from:"2026-10-22",until:"2026-12-01")});
        await Step("upsert",new{entry=next});await Step("upsert",new{entry=seats},role:"admin");
        await Step("list",new{offset=1,limit=1});await Step("list",new{offset=999999,limit=200});
        var revised=Row(n:1000000000);await Step("upsert",new{entry=revised,previous=Row(n:99)});
        await Step("upsert",new{entry=revised,previous=first});await Step("delete",new{entry=first});
        await Step("delete",new{entry=Row(B)});await Step("list");await Step("export",file:"before.json");
        void Input(string name,object data)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(data);File.WriteAllBytes(Path.Combine(root,name),bytes);
            files.Add(name,JsonNode.Parse(bytes)!);
        }
        Input("version.json",new{Version=2,Entries=new[]{first}});
        Input("bad.json",new{Version=1,Entries=new[]{Row(n:0)}});
        Input("old.json",new{Version=1,Entries=new[]{Row(from:"2025-01-01")}});
        Input("delta.json",new{Version=1,Entries=new[]{seats,first,other,Row(B)}});
        Input("lower.json",new{version=1,entries=new[]{new{sourceKey=key,siteId=B,siteLabel="Atelier B",count=2,
            fromDate="2030-01-01",untilDate="2030-01-01",unitLabel="inconnu",ignored=true}}});
        foreach(var file in files.Keys)await Step("import.preview",file:file);
        var old=preview;await Step("import.preview",file:"delta.json");
        await Step("import.commit",new{previewId=old});await Step("delete",new{entry=next,revision=-2});
        await Step("import.commit");await Step("import.preview",file:"delta.json");
        await Step("import.preview");await Step("import.commit",new{previewId="missing"});
        await Step("import.commit");await Step("import.commit");
        await Step("list");await Step("list",new{sourceKey=""});await Step("list",new{sourceKey=other.SourceKey});
        await Step("export",file:"after.json");await Step("import.preview",file:"lower.json");await Step("import.commit");
        var second=Load("synthetic-B");await Step("list");await Step("list",new{sourceKey=key});
        await Step("upsert",new{entry=first});var another=Row();another.SourceKey=second;await Step("upsert",new{entry=another});
        await Step("delete",new{entry=other});await Step("list",new{sourceKey=""});
        Load("synthetic-B",archive:key);await Step("list");await Step("upsert",new{entry=next});
        Load("synthetic-B",archive:"");await Step("list");await Step("upsert",new{entry=first});
        if(tokens.Count!=5||Read().Count==0)throw new InvalidDataException("Expected five successful previews and persisted rows");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,sites,sources,files},Json));
    }
}
