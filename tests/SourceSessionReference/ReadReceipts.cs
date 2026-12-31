using System.IO.Compression;
using System.Xml.Linq;
using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class ReadReceipts
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string Url="https://recurrence.invalid/glpi/front/ticket.php";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("ReadReceipts requires disposable storage");
        var settings=f.App.Settings;
        settings.History.RetentionDays=3650;
        settings.PortalUrl=Url;
        settings.Dashboard.ColumnMappings["assignee"]="Technicien";
        settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
        var calls=new List<object>();var sources=new List<object>();
        var ids=new Dictionary<string,string>();
        var store=new SnapshotStore(Path.Combine(root,"history"));
        string Mask(string id)
        {
            if(!Guid.TryParseExact(id,"N",out var guid)||guid==Guid.Empty)throw new InvalidDataException("Invalid snapshot ID");
            if(!ids.TryGetValue(id,out var alias)) ids[id]=alias=(ids.Count+1).ToString("x32");
            return alias;
        }
        JsonNode? Clean(object? value)
        {
            var node=JsonSerializer.SerializeToNode(value,Json);
            void Visit(JsonNode? n){
                if(n is JsonArray a)foreach(var entry in a)Visit(entry);
                if(n is not JsonObject row)return;
                foreach(var k in new[]{"id","snapshotId"})
                    if(row[k] is JsonValue field && !field.ToString().Contains("..") && field.ToString().Length==32 && !field.ToString().All(v=>v=='0'))
                        row[k]=Mask(field.ToString());
                if(row.ContainsKey("compressedBytes")){
                    if(row["compressedBytes"]!.GetValue<long>()<=0||row["rulesFingerprint"]!.ToString().Length!=64)
                        throw new InvalidDataException("Missing receipt");
                    row.Remove("compressedBytes");row.Remove("rulesFingerprint");
                }
                foreach(var e in row)Visit(e.Value);
            }
            Visit(node);return node;
        }
        var snapshots=new List<string>();
        for(int i=1;i<=2;i++){
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Url;
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(301+i).ToString("x32");
            data.ExtractedAt=new DateTimeOffset(2026,1,i,15,0,0,TimeSpan.FromHours(1));
            data.Headers=["ID","Titre","Statut","Technicien","Autre"];
            data.Rows=[["42","Réseau ; École","En cours","A","=1+1"],["75","Zone \"A\"","Nouveau","B","+test"]];
            if(i==2){data.Rows.Add(["97","A\nB","Résolu","C","00123"]);data.Complete=false;}
            data.ExpectedTotal=i==1?data.Rows.Count:5;
            snapshots.Add(store.Save(data,settings).Id);
            Mask(snapshots[^1]);
            sources.Add(new{data.Headers,data.Rows,data.SourceUrl,data.Provenance.RequestedUrl,data.Provenance.ScopeFingerprint,
                data.Provenance.RunId,data.Provenance.Method,data.Provenance.ScopeVerified,data.ExtractedAt,data.Complete,data.ExpectedTotal});
        }
        var revision=f.App.Revision;
        async Task Step(string name,object input,string role="tech",string? file=null)
        {
            f.App.UseOperatorFixture(role);f.Events.Clear();
            f.Host.SavePath=file is null?null:Path.Combine(root,file);
            var prior=f.App.Revision;
            JsonNode? result=null;string error="";
            object? exported=null;
            try{result=Clean(await f.Call("history."+name,input));}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
            if(file!=null&&File.Exists(f.Host.SavePath)){
                if(error!=""||result!["path"]!.ToString()!=f.Host.SavePath)throw new InvalidDataException("Unexpected file");
                result["path"]=file;
                if(file.EndsWith(".csv"))exported=new{csv=Encoding.UTF8.GetString(File.ReadAllBytes(f.Host.SavePath))};
                else{
                    using var zip=ZipFile.OpenRead(f.Host.SavePath);
                    using var reader=new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
                    var sheet=XDocument.Load(reader,LoadOptions.PreserveWhitespace);
                    XNamespace ns=sheet.Root!.Name.Namespace;
                    exported=new{cells=sheet.Descendants(ns+"c").Select(c=>new{address=c.Attribute("r")!.Value,
                        style=c.Attribute("s")!.Value,value=c.Value}).ToArray(),
                        filter=sheet.Descendants(ns+"autoFilter").Single().Attribute("ref")!.Value};
                }
            }
            if(store.List().Count!=2)throw new InvalidDataException("Archives changed");
            var events=f.Events.Where(e=>e.Name is "session.changed" or "history.changed").Select(e=>e.Name).ToArray();
            calls.Add(new{role,name,prior,revision=f.App.Revision,input=Clean(input),result,error,events,file,exported});
        }
        var a=snapshots[0];var b=snapshots[1];
        await Step("open",new{id=a},"user");
        await Step("export",new{id=a},"user","denied.csv");
        await Step("open",new{id="unknown"});
        await Step("open",new{id=new string('0',32)});
        await Step("export",new{id="missing"});
        await Step("export",new{id=b,format="csv"});
        await Step("export",new{id=a,format="csv"},"tech","first.csv");
        await Step("open",new{id=b});
        await Step("export",new{id=b},"admin","second.xlsx");
        await Step("export",new{id=b,format="csv"},"tech","second.csv");
        await Step("export",new{id=a,format="other"},"tech","other.xlsx");
        await Step("export",new{id=a,format=new string('x',11)});
        await Step("open",new{id=a},"admin");
        await Step("open",new{id=a});
        await Step("open",new{id="absent"});
        await Step("export",new{id=a,format="xlsx"});
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{revision,sources,calls,columnMappings=settings.Dashboard.ColumnMappings},Json));
    }
}
