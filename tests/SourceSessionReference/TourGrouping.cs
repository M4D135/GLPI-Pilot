using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TourGrouping
{
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string C="cccccccccccccccccccccccccccccccc",S="dddddddddddddddddddddddddddddddd";
    const string Home="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var file=Path.Combine(root,"tour-order.json");
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)||File.Exists(file))
            throw new InvalidOperationException("Tour register requires a disposable profile");
        var calls=new List<object>();var sources=new List<object>();var json=PilotApplication.Json;
        var cities=f.App.Settings.Cities;
        cities.Enabled=true;cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=A,Name="Aubier",PostalCode="00001",Latitude=45,Longitude=3},
            new CityDefinition{Id=B,Name="Bronze",Latitude=44,Longitude=4},
            new CityDefinition{Id=C,Name="Corail",Latitude=44,Longitude=4.25}];
        cities.Sites=[new SiteDefinition{Id=S,CityId=A,Name="Atelier Ouest",Address="1 rue des tests"}];
        void Load(bool reduced=false)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Home;
            data.Headers=["ID","Titre","Statut","Technicien","Priorité","Échéance"];
            data.Rows=[["41","Aubier","Nouveau","Test Un","Basse","2099-12-01"],
                       ["42","Bronze","Clos","Test Un","Haute","2020-03-26"],
                       ["43","Zone sans repère","Nouveau","Test Deux","Moyenne",""],
                       ["44","Bronze et Aubier","Nouveau","","",""],
                       ["45","Atelier Ouest","En attente","Test Un","Très haute",""],
                       ["46","Corail","En cours","Test Deux","Moyenne","2020-03-27"],
                       ["47","Bronze","Nouveau","Test Un","Haute","2020-04-04"],
                       ["48","Corail","Non codé","Test Deux","",""]];
            if(reduced)data.Rows.RemoveRange(5,3);
            data.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            f.App.LoadSessionFixture(data,null);
            sources.Add(new{data.Headers,data.Rows,data.ExtractedAt,url=Home});
        }
        async Task Step(string name="projection",object? raw=null,string role="tech",string? save=null)
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            if(!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
            var revision=f.App.Revision;f.App.UseOperatorFixture(role);f.Events.Clear();
            f.Host.SaveRequests.Clear();
            var dest=save==null?null:Path.Combine(root,save);
            f.Host.SavePath=dest;
            JsonObject? result=null;string error="";string? csv=null;
            var before=File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>();
            try{result=JsonSerializer.SerializeToNode(await f.Call("terrain.tours."+name,input),json)!.AsObject();}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.Host.SavePath=null;f.App.UseOperatorFixture("tech");}
            var changed=!(File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>()).SequenceEqual(before);
            if(changed&&(error!=""||name!="projectionSave"))throw new InvalidDataException("Unexpected change at "+name);
            if(result?["path"] is JsonNode output)
            {
                if(dest==null||output.GetValue<string>()!=dest)throw new InvalidDataException("Unexpected export path");
                result["path"]=save;
                csv=Convert.ToBase64String(await File.ReadAllBytesAsync(dest));
            } else if(File.Exists(dest)) throw new InvalidDataException("Unexpected file");
            var orders=TourOrderPreferences.Load(file).Profiles.ToDictionary(k=>k.Key,v=>v.Value.CityIds);
            calls.Add(new{name,source=sources.Count-1,revision,next=f.App.Revision,role,input,result,error,orders,save,dialogs=f.Host.SaveRequests.Count,csv});
        }
        await Step();Load();
        foreach(var name in new[]{"projection","projectionMove","projectionSave","projectionExport"})await Step(name,role:"user");
        await Step("projectionSave");await Step("projectionMove");await Step("projectionExport");
        await Step(raw:new{order="current"});await Step(raw:new{revision=-1});
        await Step();await Step(raw:new{order="current",limit=1,offset=1});
        await Step(raw:new{order="priority"});await Step(raw:new{order="due"});
        await Step(raw:new{order="proximity",firstCity=C});
        await Step(raw:new{order="proximity",firstCity="absente"});
        await Step(raw:new{order="alphabetical",allStatuses=true});
        await Step("projectionMove",new{cityId=B,delta=2});
        await Step("projectionMove",new{cityId=A,delta=-1});
        await Step("projectionMove",new{cityId="inconnu",delta=1});
        await Step("projectionMove",new{cityId=A,delta=1});
        await Step("projectionSave");await Step("projectionExport");
        await Step("projectionExport",save:"villes.bad");await Step("projectionExport",save:"villes.csv");
        await Step();await Step(raw:new{allStatuses=true});await Step(raw:new{technician="Test Un"});
        await Step("projectionMove",new{cityId=B,delta=-1});
        await Step("projectionSave");await Step(raw:new{technician="TEST UN"});
        await Step(raw:new{technician="Test Deux",order="current"});
        await Step(raw:new{technician="Inexistant"});await Step(raw:new{technician="Test Deux",order="due"});
        await Step(raw:new{limit=0});await Step(raw:new{order="inconnu"});
        await Step("projectionSave",new{revision=-1});
        Load(true);await Step("projectionSave");await Step(raw:new{order="current"});await Step(raw:new{allStatuses=true});
        await Step("projectionMove",new{cityId=A,delta=-1},role:"admin");
        await Step("projectionSave",role:"admin");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
    }
}
