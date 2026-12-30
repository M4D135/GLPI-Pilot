using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using GlpiPilot.Core;

// Isolated temporary file dialogues. Exercise exactly the published host
// including confirmations, cancellation, stale reads and duplicate IDs.
internal static class Packs {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var d=SessionFixture.Data();
        d.Headers=["ID","Titre","Statut","Technicien","Unité"];
        d.Rows=[
            ["001","Visite ; \"test\"","Nouveau","A | B","01"],
            ["2","Masqué","Nouveau","A","03"],
            ["3","=1+1","Clos","C","02"],
            ["4","Supprimé","Clos","C","01"]
        ];
        f.App.LoadSessionFixture(d);
        var q=new SavedQuery{Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Name="Essai",Category="HP test",GroupBy="role:status",GroupBySecondary="role:assignee",Aggregate="percent"};
        q.Conditions.Add(new(){Field="role:title",Operator="not-equals",Value="Masqué"});
        var outputs=new List<object>();
        var revision=f.App.Revision;
        var run=await f.Call("queries.preview",new{query=q,revision});
        var runId=run.GetProperty("runId").GetString();
        var groups=await f.Call("queries.results",new{revision,runId,hierarchy=true});
        foreach(var format in new[]{"csv","xlsx"}){
            for(var i=0;i<5;i++){
                var a=new{format,hierarchy=i%2==1,revision=i==4?revision-1:revision};
                f.Host.SavePath=i==2?null:Path.Combine(f.Root,$"résultats-{i}.{format}");
                try{
                    var response=await f.Call("queries.results.export",new{a.format,a.hierarchy,a.revision,runId=i==3?"périmé":runId});
                    if(f.Host.SavePath==null){outputs.Add(new{a,cancelled=response.GetProperty("cancelled").GetBoolean()});continue;}
                    var count=response.GetProperty("rows").GetInt32();
                    if(format=="csv"){
                        outputs.Add(new{a,count,csv=Encoding.UTF8.GetString(File.ReadAllBytes(f.Host.SavePath))});
                        continue;
                    }
                    using var zip=ZipFile.OpenRead(f.Host.SavePath);
                    XDocument Read(string entry){
                        using var reader=new StreamReader(zip.GetEntry(entry)!.Open());
                        return XDocument.Parse(reader.ReadToEnd(),LoadOptions.PreserveWhitespace);
                    }
                    var sheet=Read("xl/worksheets/sheet1.xml");
                    XNamespace ns=sheet.Root!.Name.Namespace;
                    var cells=sheet.Descendants(ns+"c").Select(c=>new{address=c.Attribute("r")!.Value,
                        style=c.Attribute("s")!.Value,value=c.Value}).ToArray();
                    var filter=sheet.Descendants(ns+"autoFilter").Single().Attribute("ref")!.Value;
                    var info=Read("xl/worksheets/sheet2.xml");
                    var labels=info.Descendants(ns+"row").Select(row=>row.Elements(ns+"c").First().Value).ToArray();
                    outputs.Add(new{a,count,cells,filter,labels});
                }catch(Exception e)when(e is InvalidDataException or InvalidOperationException){outputs.Add(new{a,error=e.Message});}
            }
        }
        var exported=new List<object>();
        foreach(var category in new[]{"Villes","inconnue",""}){
            f.Host.SavePath=category.Length==0?null:Path.Combine(f.Root,"requetes.json");
            try{
                var result=await f.Call("queries.export",new{category});
                if(f.Host.SavePath==null){exported.Add(new{category,result});continue;}
                var pack=JsonNode.Parse(File.ReadAllBytes(f.Host.SavePath))!.AsObject();
                if(!DateTimeOffset.TryParse(pack["ExportedAt"]?.ToString(),out _))throw new Exception("Invalid date");
                pack.Remove("ExportedAt");
                exported.Add(new{category,pack});
            }catch(InvalidDataException e){exported.Add(new{category,error=e.Message});}
        }
        var calls=new List<object>();
        var incoming=q.Copy();
        incoming.Id="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var overlap=f.App.Settings.Queries.Queries[0].Copy();
        overlap.Name="Collision";
        var packIn=new QueryPack{Name="Ajouts",Description="Test local",Queries=[incoming,overlap],ExportedAt=d.ExtractedAt};
        var file=Path.Combine(f.Root,"ajouts.json");
        QueryPackService.Write(packIn,file);
        string? preview=null;
        async Task Call(string action,string key,bool stale=false){
            f.Events.Clear();
            f.Host.OpenPath=key=="file"?file:null;
            JsonNode? answer=null;
            string error="";
            try{
                var result=await f.Call("queries.import."+action,new{builtIn=key is "file" or "cancel"?"":key,previewId=stale?"autre":preview});
                answer=JsonNode.Parse(result.GetRawText());
                if(answer?["previewId"]!=null){
                    preview=answer["previewId"]!.GetValue<string>();
                    if(!Guid.TryParseExact(preview,"N",out _))throw new Exception("Invalid ID");
                    answer["previewId"]="checked";
                }
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException){error=e.Message;}
            var events=f.Events.Select(e=>e.Name).Where(s=>s=="session.changed"||s=="settings.changed").ToArray();
            calls.Add(new{action,key,stale,answer,error,delta=f.App.Revision-revision,events,
                count=f.App.Settings.Queries.Queries.Count,tail=f.App.Settings.Queries.Queries.Last().Name});
        }
        await Call("preview","cancel");
        await Call("preview","inconnu");
        await Call("preview","Villes");
        await Call("commit","Villes",true);
        await Call("commit","Villes");
        await Call("commit","Villes");
        await Call("preview","file");
        await f.Call("queries.save",new{query=q});
        await Call("commit","file");
        await Call("preview","file");
        await Call("commit","file");
        await Call("preview","file");
        var doc=new {headers=d.Headers,rows=d.Rows,revision,query=JsonSerializer.SerializeToElement(q,new JsonSerializerOptions(JsonSerializerDefaults.Web)),groups,outputs,exported,packIn,calls};
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(doc));
    }
}
