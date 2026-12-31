using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TerrainDecisions
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc",T="dddddddddddddddddddddddddddddddd";
    const string Home="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
    static void Stable(JsonNode? n)
    {
        if(n is JsonArray arr)foreach(var v in arr)Stable(v);
        if(n is not JsonObject obj)return;
        if(obj["updatedUtc"] is JsonValue clock){
            if(!DateTimeOffset.TryParse(clock.ToString(),out var t)||t.Offset!=TimeSpan.Zero||t==default)
                throw new InvalidDataException("A saved correction must carry an instant");
            obj["updatedUtc"]="<utc>";
        }
        const string prefix="Correction locale explicite du ticket, enregistrée le ";
        if(obj["explanation"] is JsonValue desc&&desc.ToString().StartsWith(prefix,StringComparison.Ordinal)){
            var text=desc.ToString();
            if(!DateTime.TryParseExact(text.Substring(prefix.Length,16),"dd/MM/yyyy HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                throw new InvalidDataException("Invalid display time");
            obj["explanation"]=prefix+"<local>"+text[(prefix.Length+16)..];
        }
        foreach(var pair in obj)Stable(pair.Value);
    }
    public static async Task Run(string path,bool withTour=false)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var book=Path.Combine(root,"city-overrides.json");
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)||File.Exists(book))
            throw new InvalidOperationException("The city corrections require a disposable profile");
        var cities=f.App.Settings.Cities;
        cities.Enabled=true;cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=A,Name="Alpha",Aliases=["Alphaville"]},new CityDefinition{Id=B,Name="Beta"}];
        cities.Sites=[new SiteDefinition{Id=S,CityId=A,Name="Atelier Ouest",Address="1 rue des tests",Aliases=["Entrepôt"]},
            new SiteDefinition{Id=T,CityId=B,Name="Bureau Sud",Address="2 rue des tests"}];
        var calls=new List<object>();var sources=new List<object>();
        var tokens=new Dictionary<string,string>();string preview="";
        Action checkCells=()=>{};
        void Load(bool duplicate=false,bool historical=false,string url=Home)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=url;
            data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
            data.Rows=[["41","Alpha","Nouveau","","Test Un"],["42","Beta","Clos","","Test Un"],
                       ["43","Zone sans repère","Nouveau","","Test Deux"],["44","Beta et Alpha","Nouveau","",""],
                       [duplicate?"41":"45","Atelier Ouest","En cours","","Test Un"]];
            var original=JsonSerializer.Serialize(new{data.Headers,data.Rows},Json);
            checkCells=()=>{if(original!=JsonSerializer.Serialize(new{data.Headers,data.Rows},Json))
                throw new InvalidDataException("Source cells changed");};
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            f.App.LoadSessionFixture(data,historical?new SnapshotDocument{Data=data,Dashboard=SessionFixture.MappingA(),
                Cities=cities.Copy(),Queries=new()}:null);
            sources.Add(new{data.Headers,data.Rows,historical,url});
        }
        async Task Step(string name,object? raw=null,string role="tech")
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if(name is "correction.sites" or "correction.apply"){
                if(!input.ContainsKey("token"))input["token"]=preview;
            }else if(!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
            var actual=input.DeepClone().AsObject();
            if(input["token"] is JsonNode label&&tokens.TryGetValue(label.GetValue<string>(),out var token))actual["token"]=token;
            var before=File.Exists(book)?File.ReadAllBytes(book):Array.Empty<byte>();
            var revision=f.App.Revision; f.Events.Clear();f.App.UseOperatorFixture(role);
            JsonObject? result=null;string error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call("terrain."+name,actual),Json)!.AsObject();}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            checkCells();
            if(result?["token"] is JsonNode t){
                var value=t.GetValue<string>();
                if(!Guid.TryParseExact(value,"N",out var g)||g==Guid.Empty||tokens.ContainsValue(value))
                    throw new InvalidDataException("Invalid correction preview");
                preview="d"+(tokens.Count+1).ToString("D31");tokens.Add(preview,value);
                result["token"]=preview;
            }
            var applied=error==""&&(name=="review.correct"||(name=="correction.apply"&&input["preview"]?.GetValue<bool>()!=true));
            if(!applied&&(revision!=f.App.Revision||!before.SequenceEqual(File.Exists(book)?File.ReadAllBytes(book):Array.Empty<byte>())))
                throw new InvalidDataException("Unexpected change at "+name);
            if(applied&&(!File.Exists(book)||revision==f.App.Revision))throw new InvalidDataException("No durable change at "+name);
            var store=CityOverrideStore.Load(book);
            var saved=JsonSerializer.SerializeToNode(new{store.Overrides,store.RemovedCorrections},Json);
            Stable(saved);Stable(result);
            calls.Add(new{name,source=sources.Count-1,revision,next=f.App.Revision,role,input,result,error,saved});
        }
        Load();
        if(withTour){
            var schedule=Path.Combine(root,"scheduled-tours.json");
            if(File.Exists(schedule))throw new InvalidOperationException("Expected a new tour register");
            await f.Call("terrain.tours.select",new{revision=f.App.Revision,rows=new[]{0,1,4}});
            await f.Call("terrain.tours.create",new{revision=f.App.Revision,date="2026-03-26",name="Interventions",technician="Test Un"});
            await f.Call("terrain.tours.save",new{revision=f.App.Revision,draftVersion=1});
            var original=File.ReadAllBytes(schedule);
            await Step("correction.prepare",new{rows=new[]{2}});
            await Step("correction.apply",new{preview=true,siteId=S,reason="Hors tournée"});
            await Step("correction.prepare",new{rows=new[]{0}});
            await Step("correction.apply",new{preview=true,siteId=T,reason="Nouveau lieu"});
            await Step("correction.apply",new{preview=true,siteId=S,reason="Regrouper deux visites"});
            await Step("correction.apply",new{preview=true,siteId=S,reason="Regrouper deux visites"},"user");
            await Step("correction.apply",new{siteId=S,reason="Regrouper deux visites"});
            await Step("correction.prepare",new{rows=new[]{0}});
            await Step("correction.apply",new{preview=true,remove=true});
            await Step("correction.apply",new{remove=true});
            await Step("review.list",new{filter="manual"});
            if(!original.SequenceEqual(File.ReadAllBytes(schedule)))throw new InvalidDataException("A city correction changed a saved tour");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},Json));
            return;
        }
        foreach(var name in new[]{"review.list","review.detail","review.correct","correction.prepare","correction.sites","correction.apply"})
            await Step(name,role:"user");
        await Step("review.list",new { revision=-1 });
        await Step("review.list",new { filter="invalid" });
        await Step("review.list",new { limit=0 });
        await Step("review.list");
        foreach(var filter in new[]{"all","matched","unmatched","ambiguous","manual"})
            await Step("review.list",new{filter});
        await Step("review.list",new{filter="all",offset=1,limit=2});
        await Step("review.list",new{filter="all",search=" alpha "});
        foreach(var row in new[]{-1,0,2,3,4,5})await Step("review.detail",new{row});
        await Step("correction.apply",new{siteId=S,reason="absent"});
        await Step("correction.sites");
        foreach(var rows in new[]{Array.Empty<int>(),new[]{0,0},new[]{-1},new[]{5}})await Step("correction.prepare",new{rows});
        await Step("correction.prepare",new{rows=new[]{2,0}});
        await Step("correction.sites",new{token="périmé"});
        await Step("correction.sites");
        await Step("correction.sites",new{search="entrep",limit=1});
        await Step("correction.sites",new{search="beta"});
        await Step("correction.apply",new{siteId="absent",reason="test"});
        await Step("correction.apply",new{siteId=T,reason="  "});
        await Step("correction.apply",new{siteId=T,reason="ligne\nligne"});
        await Step("correction.apply",new{siteId=T,reason="Contrôle",preview=true});
        await Step("correction.apply",new{siteId=T,reason="  Contrôle  "});
        await Step("correction.apply",new{siteId=T,reason="rejeu"});
        await Step("review.list",new{filter="manual"});await Step("review.detail",new{row=2});
        Load();
        await Step("review.detail",new{row=0});await Step("review.detail",new{row=2});
        await Step("correction.prepare",new{rows=new[]{2,0}});
        await Step("correction.apply",new{remove=true,preview=true});
        await Step("correction.apply",new{remove=true},"admin");
        await Step("review.list",new{filter="manual"});
        await Step("review.correct",new{row=3,cityId="absente",reason="Test"});
        await Step("review.correct",new{row=2,siteId="absent",reason="Test"});
        await Step("review.correct",new{row=3,cityId=A,reason="test ville"});
        await Step("review.detail",new{row=3});
        await Step("review.correct",new{row=3,cityId=A,siteId=T,reason="test site"});
        await Step("review.detail",new{row=3});
        await Step("review.correct",new{row=3});
        await Step("review.detail",new{row=3});
        await Step("correction.prepare",new{rows=new[]{0}});
        Load(duplicate:true);
        await Step("correction.apply",new{siteId=S,reason="relevé remplacé"});
        await Step("correction.prepare",new{rows=new[]{0}});
        await Step("review.correct",new{row=4,cityId=A,reason="doublon"});
        Load(historical:true);
        await Step("correction.prepare",new{rows=new[]{1}});
        await Step("correction.apply",new{siteId=T,reason="archive"});
        await Step("review.correct",new{row=3,reason="archive"});
        await Step("review.list",new{filter="all"});
        Load(url:"https://other.invalid/glpi/front/ticket.php");
        await Step("review.detail",new{row=3});
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},Json));
    }
}
