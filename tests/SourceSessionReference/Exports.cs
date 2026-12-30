using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

// The actual runtime chooses the view and writes both formats. Keep only the
// synthetic projection, layout and scalar values. No paths or dates of execution.
internal static class Exports {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var d=SessionFixture.Data();
        d.Title="Tickets de test";d.Scope="Tous les statuts";
        d.Headers=["ID","Titre","Statut","Date","Quantité","Référence"];
        d.Rows=[
            ["0042","Écran ; \"en panne\"","En cours","30/12/2026","12,25","00989"],
            ["75","=1+1","Résolu","31/01/2026","1 222","00120"],
            ["3","  @TEST","En cours","2026-03-20","0","00888"],
            ["4","Plusieurs\r\nlignes","En cours","24/12/2026 10:30","-7","00333"],
        ];
        f.App.LoadSessionFixture(d);
        var revision=f.App.Revision;
        var columns=new[]{3,1,0,4,5,2}.Select((i,pos)=>new{sourceIndex=i,displayIndex=pos,visible=i!=2}).ToArray();
        await f.Call("records.columns",new {revision,columns});
        var calls=new List<object>();
        var parts=new SortedDictionary<string,string>(StringComparer.Ordinal);
        await f.Call("records.basket",new{revision,rows=new[]{0,2,3}});
        foreach(var format in new[]{"csv","xlsx"}){
            for(var i=0;i<5;i++){
                var a=new{format,view=i!=0,revision=i==4?revision-1:revision,basketOnly=i==1,
                    transform=new{sorts=new[]{new{column=0,descending=true,type="number"}}},
                    search=i==2?"Sans correspondance":""};
                f.Host.SavePath=i==3?null:Path.Combine(f.Root,$"exemple-{i}.{format}");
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
                    if(i==0)foreach(var entry in new[]{"[Content_Types].xml","_rels/.rels","xl/workbook.xml","xl/_rels/workbook.xml.rels","xl/styles.xml","docProps/app.xml"})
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
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new {headers=d.Headers,rows=d.Rows,revision,columns,calls,parts},
            new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
    }
}
