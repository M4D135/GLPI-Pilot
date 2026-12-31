using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RecordsDesk
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc",T="dddddddddddddddddddddddddddddddd";
    const string Home="https://records.invalid/glpi/front/ticket.php?query=test";
    const string Other="https://records.invalid/other/front/ticket.php?query=test";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var book=Path.Combine(root,"city-overrides.json");
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||File.Exists(book))
            throw new InvalidDataException("A fresh isolated session is required");
        // Only the disposable app gets this ceiling. Do not modify the Windows policy.
        var app=typeof(PilotApplication);
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        void Profile(string role)
        {
            f.App.UseOperatorFixture(role);
            if(app.GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        var cities=f.App.Settings.Cities;
        cities.Enabled=true; cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=A,Name="Alpha",Aliases=["Alphaville"]},new CityDefinition{Id=B,Name="Beta"}];
        cities.Sites=[new SiteDefinition{Id=S,CityId=A,Name="Atelier Ouest",Address="1 rue des tests",Aliases=["Entrepôt"]},
            new SiteDefinition{Id=T,CityId=B,Name="Bureau Sud",Address="2 rue des tests"}];
        var ledger=new CityOverrideStore{Overrides=[new CityTicketOverride{
            SourceKey=CityOverrideStore.SourceKey(Home),TicketId="43",CityId=B,SiteId=T,Reason="Affectation de démonstration",
            UpdatedUtc=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero),Explicit=true}]};
        ledger.Save(book);
        var bytes=File.ReadAllBytes(book);
        var calls=new List<object>(); var sources=new List<object>();
        var previews=new HashSet<string>();
        var rows=new[]{
            new[]{"41","Alphaville","Nouveau","","Test Un"},new[]{"42","Beta","Clos","","Test Un"},
            new[]{"43","Zone sans repère","Nouveau","","Test Deux"},new[]{"44","Beta et Alpha","Nouveau","",""},
            new[]{"45","Atelier Ouest","En cours","","Test Un"},new[]{"46","Réseau isolé","Résolu","",""}};
        Action unchanged=()=>{};
        void Load(int[] order,bool historical=false,string url=Home,bool swap=false,bool enabled=true)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=url;
            data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
            data.Rows=order.Select(i=>rows[i].ToArray()).ToList();
            if(swap)
            {
                data.Headers=["Titre","ID","Statut","Lieu","Technicien"];
                foreach(var row in data.Rows)(row[0],row[1])=(row[1],row[0]);
            }
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            cities.Enabled=enabled;
            f.App.LoadSessionFixture(data,historical?new SnapshotDocument{Data=data,Dashboard=SessionFixture.MappingA(),
                Cities=cities.Copy(),Queries=new()}:null);
            sources.Add(new{data.Headers,data.Rows,historical,url,enabled});
            string State()=>JsonSerializer.Serialize(new{data.Headers,data.Rows,cities=f.App.Settings.Cities},Json);
            var original=State();
            unchanged=()=>{if(original!=State()||!bytes.SequenceEqual(File.ReadAllBytes(book)))
                throw new InvalidDataException("Read altered data");};
        }
        async Task Read(object? args=null,string role="tech",bool prepare=false)
        {
            Profile(role);
            f.Events.Clear();
            var op=prepare?"terrain.correction.prepare":"records.list";
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var revision=f.App.Revision;
            if(!input.ContainsKey("revision"))input["revision"]=revision;
            JsonObject? result=null;var error="";
            try
            {
                result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json)!.AsObject();
                if(prepare)
                {
                    var token=result["token"]!.GetValue<string>();
                    if(!Guid.TryParseExact(token,"N",out var id)||id==Guid.Empty||!previews.Add(token))
                        throw new Exception("Invalid or reused correction preview");
                    result["token"]="p"+previews.Count.ToString("D31");
                }
                else
                {
                    // Views, cache status, basket key and session envelope have dedicated witnesses.
                    foreach(var name in new[]{"columns","session"})result.Remove(name);
                    foreach(var r in result["rows"]!.AsArray())
                    {
                        r!.AsObject().Remove("cache");r.AsObject().Remove("key");
                    }
                }
            }
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {if(result!=null)throw;error=e.Message;}
            finally{Profile("tech");}
            unchanged();
            if(revision!=f.App.Revision||f.Events.Any(e=>e.Name is "settings.changed" or "session.changed" or "terrain.reference.changed"))
                throw new InvalidDataException("Read emitted a change");
            calls.Add(new{op,role,source=sources.Count-1,revision,input,result,error});
        }
        var wanted=new[]{"41","43","45","46","999","41","00042"};
        Load([0,1,2,3,4,5]);
        await Read();
        foreach(var role in new[]{"user","tech","admin"})
        {
            await Read(new{includeLocations=true,numbers=wanted},role);
            await Read(new{rows=new[]{2,0}},role,true);
        }
        await Read(new{numbers=Array.Empty<string>(),includeLocations=false,limit=1,offset=1});
        await Read(new{locateRow=2,includeLocations=true,limit=2,offset=2});
        await Read(new{locateRow=2,includeLocations=true,search="Beta",numbers=wanted});
        await Read(new{locateRow=2,includeLocations=true,statusScope="active",limit=2});
        await Read(new{locateRow=1,includeLocations=true,statusScope="completed"});
        await Read(new{locateRow=2,includeLocations=true,indices=new[]{4,1,2},limit=2});
        await Read(new{locateRow=2,includeLocations=true,transform=new{sorts=new[]{new{column=0,type="number",descending=true}}},limit=2,offset=2});
        await Read(new{includeLocations=true,indices=Array.Empty<int>()});
        await Read(new{includeLocations=true,indices=new[]{6}});
        await Read(new{includeLocations=true,locateRow=6});
        await Read(new{includeLocations=true,locateRow=-1});
        await Read(new{includeLocations=true,limit=0});
        await Read(new{includeLocations=true,offset=7});
        await Read(new{includeLocations=true,limit=501});
        await Read(new{includeLocations=true,locateRow=2,revision=0});
        var old=f.App.Revision;
        Load([4,3,0,5,2],swap:true);
        await Read(new{includeLocations=true,numbers=wanted,limit=1});
        await Read(new{includeLocations=true,locateRow=4,limit=2,offset=4});
        await Read(new{includeLocations=true,locateRow=2,revision=old});
        await Read(new{rows=new[]{2},revision=old},prepare:true);
        await Read(new{rows=new[]{4,2}},prepare:true);
        Load([2,4,3,0,2]);
        await Read(new{includeLocations=true,numbers=wanted});
        await Read(new{rows=new[]{0}},prepare:true);
        await Read(new{rows=new[]{1}},prepare:true);
        Load([0,1,3,4,5]);
        await Read(new{includeLocations=true,numbers=wanted});
        Load([0,1,2,3,4,5],historical:true);
        await Read(new{includeLocations=true,numbers=wanted});
        await Read(new{rows=new[]{1}},prepare:true);
        Load([0,1,2,3,4,5],url:Other);
        await Read(new{includeLocations=true,numbers=wanted});
        await Read(new{rows=new[]{2}},prepare:true);
        Load([0,1,2,3,4,5],url:Other,enabled:false);
        await Read(new{includeLocations=true,numbers=wanted});
        Load([0,1,2,3,4,5],enabled:false);
        await Read(new{includeLocations=true,numbers=wanted});
        if(previews.Count==0||!calls.Any())throw new InvalidDataException("Incomplete witness");
        cities.Enabled=true;
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,ledger,sources,calls},Json));
    }
}
