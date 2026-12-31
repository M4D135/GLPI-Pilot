using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class MapDesk
{
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc",T="dddddddddddddddddddddddddddddddd";
    const string Day="2026-03-26",Home="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        // Set only the disposable application's ceiling. A preferred role alone
        // is capped by the profile that happened to start this test process.
        typeof(PilotApplication).GetField("_assignment",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var root=Path.GetFullPath(f.Root);
        var file=Path.Combine(root,"scheduled-tours.json");
        var temp=Path.Combine(root,"tour-drafts.json");
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)||File.Exists(file)||File.Exists(temp))
            throw new InvalidOperationException("Tour register requires a disposable profile");
        var calls=new List<object>();var sources=new List<object>();var json=PilotApplication.Json;
        var cities=f.App.Settings.Cities;
        cities.Enabled=true;cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=A,Name="Alpha"},new CityDefinition{Id=B,Name="Beta"}];
        cities.Sites=[new SiteDefinition{Id=S,CityId=A,Name="Atelier Ouest",Address="1 rue des tests"},
            new SiteDefinition{Id=T,CityId=B,Name="Bureau Sud",Address="2 rue des tests"}];
        void Load(bool duplicate=false,bool typed=false)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Home;
            data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
            data.Rows=[["41","Alpha","Nouveau","","Test Un"],["42","Beta","Clos","","Test Un"],
                       ["43","Zone sans repère","Nouveau","","Test Deux"],["44","Beta et Alpha","Nouveau","",""],
                       [duplicate?"41":"45","Atelier Ouest","En attente","","Test Un"]];
            if(typed){
                data.Headers.Add("Type");
                var kinds=new[]{"Incident","Demande","Demande","","Incident"};
                data.Rows=data.Rows.Select((r,i)=>r.Append(kinds[i]).ToArray()).ToList();
                f.App.Settings.Dashboard.ColumnMappings["type"]="Type";
                f.App.Settings.Dashboard.PersonalTechnician="Test Un";
            }
            data.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            f.App.LoadSessionFixture(data,null);
            sources.Add(new{data.Headers,data.Rows,data.ExtractedAt,url=Home,personal=f.App.Settings.Dashboard.PersonalTechnician});
        }
        Load();
        var aliases=new Dictionary<string,string>();
        string view="",preview="",first="";
        const string sentinel="presse-papier de test privé";
        string Label(string token){
            if(!Guid.TryParseExact(token,"N",out var guid)||guid==Guid.Empty)throw new IOException("Unexpected identifier");
            if(!aliases.TryGetValue(token,out var alias)){
                alias="f"+(aliases.Count+1).ToString("D31");
                aliases.Add(token,alias);
            }
            return alias;
        }
        async Task Step(string name,object? raw=null,string role="tech"){
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            if(name=="workspace.get"){
                if(!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
                if(!input.ContainsKey("visitDate"))input["visitDate"]=Day;
            }
            else if(name.StartsWith("workspace.")&&!input.ContainsKey("token"))input["token"]=view;
            var sent=input.DeepClone().AsObject();
            foreach(var key in new[]{"token","previewToken"})
                if(input[key] is JsonValue leaf&&aliases.ContainsValue(leaf.ToString()))
                    sent[key]=aliases.Single(p=>p.Value==leaf.ToString()).Key;
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            await f.Host.SetClipboardAsync(sentinel);
            JsonObject? result=null;string error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call("maps."+name,sent),json)!.AsObject();}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(result?["token"] is JsonValue current){
                var id=Label(current.ToString());result["token"]=id;
                if(name=="workspace.get"){view=id;if(first=="")first=id;}
                if(name=="workspace.tour.preview")preview=id;
            }
            if(result?["tourId"] is JsonValue tour)result["tourId"]=Label(tour.ToString());
            var copied=f.Host.Clipboard==sentinel?"":f.Host.Clipboard;
            if(copied!=""&&(name!="workspace.copyIds"||error!=""))throw new IOException("Unexpected clipboard change");
            if(File.Exists(file))throw new IOException("Preview must not commit a tour");
            calls.Add(new{name,role,revision,input,result,error,copied,hasDraft=File.Exists(temp)});
        }
        foreach(var n in new[]{"preview","tiles","workspace.get","workspace.rows","workspace.select","workspace.search","workspace.tour.preview","workspace.tour.apply","workspace.copyIds"})
            await Step(n,role:"user");
        await Step("preview",new{kind="city",id=A});
        await Step("preview",new{kind="site",id=S});
        await Step("preview",new{kind="site",id="absent"});
        await Step("preview",new{kind="bad"});
        await Step("preview",new{kind="sites"});
        await Step("preview",new{kind="sites",ids=new[]{"site:"+S,T,S}});
        await Step("preview",new{kind="sites",ids=Array.Empty<string>()});
        await Step("preview",new{kind="sites",ids=new[]{"absent"}});
        await Step("preview",new{kind="sites",ids=new[]{""}});
        await Step("preview",new{kind="sites",ids="invalid"});
        await Step("preview",new{kind="city",id="absent"});
        await Step("preview",new{kind="projection",revision=f.App.Revision});
        await Step("preview",new{kind="tour",revision=f.App.Revision,draftVersion=0});
        await Step("preview",new{kind="site",referenceDraft=true,draftVersion=0,id=S});
        await Step("preview",new{kind="site",referenceDraft=true,draftVersion=1,id=S});
        await Step("tiles",new{token="absent",enabled=false});
        await Step("tiles",new{token="absent",enabled=true});
        await Step("workspace.get",new{revision=0});
        await Step("workspace.get",new{type="bad"});
        await Step("workspace.get",new{type="incident"});
        await Step("workspace.get",new{statusCodes=Array.Empty<int>()});
        await Step("workspace.get",new{statusCodes=new[]{1,5}});
        await Step("workspace.get",new{mine=true});
        await Step("workspace.get",new{technicianKeys=new[]{"inconnu"}});
        await Step("workspace.get",new{includeEmptySites=true});
        if(view=="")throw new IOException("No map");
        const string city="city:"+A,site="site:"+S;
        await Step("workspace.rows",new{token="absent"});
        await Step("workspace.rows");
        await Step("workspace.rows",new{placeKey="absent"});
        await Step("workspace.rows",new{placeKey=city});
        await Step("workspace.rows",new{search="atelier"});
        await Step("workspace.rows",new{offset=1,limit=1});
        await Step("workspace.search",new{placeKeys=new[]{city},rowIndex=0});
        await Step("workspace.search",new{placeKeys=new[]{site,city,site},rowIndex=1});
        await Step("workspace.search",new{placeKeys=new[]{"absent"}});
        await Step("workspace.search");
        await Step("workspace.copyIds");
        await Step("workspace.copyIds",new{placeKey=city});
        await Step("workspace.copyIds",new{placeKey="absent"});
        await Step("workspace.tour.preview",new{date=Day});
        await Step("workspace.select",new{rows=new[]{0,2,0}});
        await Step("workspace.select",new{placeKeys=new[]{"absent"}});
        await Step("workspace.select",new{rows=new[]{1}});
        await Step("workspace.select",new{placeKeys=new[]{site}});
        await Step("workspace.rows");
        await Step("workspace.tour.preview",new{date=Day,technicianKey="absent"});
        await Step("workspace.tour.preview",new{date=Day,name="Essai"});
        await Step("workspace.select",new{selected=false,rows=new[]{2}});
        await Step("workspace.tour.apply",new{previewToken=preview});
        await Step("workspace.tour.preview",new{date=Day,name="Visites"});
        await Step("workspace.tour.apply",new{previewToken="absent"});
        await Step("workspace.tour.apply",new{previewToken=preview});
        await Step("workspace.tour.apply",new{previewToken=preview});
        await Step("preview",new{kind="tour",revision=f.App.Revision,draftVersion=1});
        await Step("preview",new{kind="tour",revision=0,draftVersion=1});
        await Step("workspace.select",new{all=true});
        await Step("workspace.tour.preview",new{date=Day,name="Secteur",technicianKey="TEST UN"});
        await Step("workspace.tour.apply",new{previewToken=preview});
        await Step("workspace.tour.apply",new{previewToken=preview,discardDraft=true});
        await Step("preview",new{kind="tour",revision=f.App.Revision,draftVersion=1});
        await Step("preview",new{kind="tour",revision=f.App.Revision,draftVersion=2});
        await Step("workspace.select",new{clear=true});
        await Step("workspace.rows");
        await Step("workspace.get",new{statusCodes=new[]{1}});
        await Step("workspace.get",new{technicianKeys=new[]{"TEST UN"}});
        await Step("workspace.get",new{statusCodes=new[]{3,4}});
        await Step("workspace.get",new{statusCodes=new[]{2}});
        await Step("workspace.get");
        await Step("workspace.get",new{includeEmptySites=true},"admin");
        await Step("workspace.get");
        await Step("workspace.get");
        await Step("workspace.rows",new{token=first});
        Load(duplicate:true);
        await Step("workspace.rows");
        await Step("workspace.get");
        await Step("workspace.rows");
        Load(typed:true);
        await Step("workspace.rows");
        await Step("workspace.get",new{mine=true});
        await Step("workspace.rows");
        await Step("workspace.get",new{type="incident"});
        await Step("workspace.rows");
        await Step("workspace.get",new{type="request"});
        await Step("workspace.rows");
        await Step("workspace.get",new{type="unknown"});
        await Step("workspace.rows");
        await Step("workspace.get",new{technicianKeys=new[]{"@unassigned"}});
        await Step("workspace.rows");
        await Step("workspace.get",new{type="request",technicianKeys=new[]{"TEST UN"}});
        await Step("workspace.copyIds");
        await Step("workspace.get",new{statusCodes=new[]{1,1,1}});
        await Step("workspace.select",new{all=true});
        await Step("workspace.rows",new{offset=1,limit=2});
        await Step("workspace.search",new{rowIndex=99});
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{cities,sources,calls},json));
    }
}
