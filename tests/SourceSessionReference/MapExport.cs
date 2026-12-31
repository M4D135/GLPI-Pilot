using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class MapExport
{
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc",T="dddddddddddddddddddddddddddddddd";
    const string Home="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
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
        var revision=f.App.Revision;
        const string city="city:"+A,site="site:"+S;
        var parts=new SortedDictionary<string,string>(StringComparer.Ordinal);
        var map=await f.Call("maps.workspace.get",new{includeEmptySites=true});
        var token=map.GetProperty("token").GetString();
        if(!Guid.TryParseExact(token,"N",out _))throw new InvalidDataException("Map expected");
        var selections=new List<object>();
        await f.Call("records.basket",new{revision,rows=new[]{0,2,4}});
        var i=0;
        foreach(var keys in new[]{new[]{city},new[]{site},new[]{city,site,site},Array.Empty<string>()}){
            object search=keys.Length==0?new{token}:new{token,placeKeys=keys};
            var scoped=await f.Call("maps.workspace.search",search);
            var indices=scoped.GetProperty("indices").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
            selections.Add(new{keys,indices});
            foreach(var format in new[]{"csv","xlsx"}){
              foreach(var option in new[]{"all","basket","text","stale","invalid"}){
                i++;
                var a=new{format,view=true,revision=option=="stale"?revision-1:revision,basketOnly=option=="basket",
                    transform=new{sorts=new[]{new{column=0,descending=true,type="number"}}},
                    indices=option=="invalid"?indices.Append(1000).ToArray():indices,search=option=="text"?"Atelier":""};
                f.Host.SavePath=Path.Combine(root,$"carte-{i}.{format}");
                try{
                    var response=await f.Call("records.export",a);
                    if(f.Host.SavePath==null){calls.Add(new{a,cancelled=response.GetProperty("cancelled").GetBoolean()});continue;}
                    var count=response.GetProperty("truncatedCells").GetInt32();
                    if(format=="csv"){
                        calls.Add(new{a,count,csv=Encoding.UTF8.GetString(File.ReadAllBytes(f.Host.SavePath))});
                        continue;
                    }
                    using var zip=ZipFile.OpenRead(f.Host.SavePath);
                    string Read(string entry){
                        using var reader=new StreamReader(zip.GetEntry(entry)!.Open());
                        return reader.ReadToEnd();
                    }
                    if(parts.Count==0)foreach(var entry in new[]{"[Content_Types].xml","_rels/.rels","xl/workbook.xml","xl/_rels/workbook.xml.rels","xl/styles.xml","docProps/app.xml"})
                        parts.Add(entry,Read(entry));
                    var sheet=XDocument.Parse(Read("xl/worksheets/sheet1.xml"),LoadOptions.PreserveWhitespace);
                    XNamespace ns=sheet.Root!.Name.Namespace;
                    var cells=sheet.Descendants(ns+"c").Select(c=>new{address=c.Attribute("r")!.Value,
                        style=c.Attribute("s")!.Value,value=c.Value}).ToArray();
                    var filter=sheet.Descendants(ns+"autoFilter").Single().Attribute("ref")!.Value;
                    var info=XDocument.Parse(Read("xl/worksheets/sheet2.xml"));
                    var labels=info.Descendants(ns+"row").Select(row=>row.Elements(ns+"c").First().Value).ToArray();
                    calls.Add(new{a,count,cells,filter,labels});
                }catch(Exception e) when (e is InvalidDataException or InvalidOperationException){calls.Add(new{a,error=e.Message});}
            }
        }
        }
        if(calls.Count!=40)throw new InvalidDataException("Missing export");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{revision,cities,source=sources[0],selections,calls,parts},json);
    }
}
