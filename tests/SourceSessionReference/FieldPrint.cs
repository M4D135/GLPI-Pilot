using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class FieldPrint
{
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var directory=Path.GetFullPath(f.Root);
        if(!string.Equals(directory,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(new LibraryPreferences().DatabasePath).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The shared workspace must be disposable");
        const string portal="https://calendar.invalid/glpi/front/ticket.php";
        f.App.Settings.PortalUrl=portal;
        var d=SessionFixture.Data();
        d.Provenance.SourceKind="browser";
        d.Provenance.RunId=new string('5',32);
        d.Provenance.ScopeFingerprint="scope-fictif";
        d.Provenance.RequestedUrl=d.SourceUrl=portal;
        d.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
        d.Headers=["ID","Titre","Statut","Attribution","Équipes","Type","Lieu","Échéance","Description","Demandeur"];
        d.Rows=[["41","École","Nouveau","Éloïse Martin;Luc Brun","Nord","Incident","Salle A","2026-10-25","Vérifier le câble bleu.","Essai A"],
             ["42","Réseau","Résolu","Ana Test","Sud","Demande","Salle B","","Poste mobile","Essai B"],
             ["43","Courriel","En attente","Luc Brun","Nord;Sud","","","","","Essai C"]];
        d.ExpectedTotal=d.Rows.Count;
        var mapping=SessionFixture.MappingA();
        foreach(var (role,header) in new[]{("assignee","Attribution"),("group","Équipes"),("type","Type"),("location","Lieu"),("due","Échéance"),("description","Description"),("requester","Demandeur")})
            mapping.ColumnMappings[role]=header;
        f.App.Settings.Dashboard=mapping;
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        f.App.LoadSessionFixture(d);
        f.App.UseOperatorFixture("tech");
        var rev=f.App.Revision;
        var catalog=(await f.Call("calendar.tickets",new{revision=rev})).GetProperty("rows");
        var keys=catalog.EnumerateArray().OrderBy(r=>r.GetProperty("rowIndex").GetInt32()).Select(r=>r.GetProperty("key").GetString()!).ToArray();
        if(keys.Length!=3)throw new IOException("Expected three ticket keys");
        if(!string.Equals(directory,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected private fixture");
        typeof(PilotApplication).GetField("_assignment",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(
            f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var json=PilotApplication.Json;
        var calls=new List<object>();var stages=new List<object>();var tokens=new Dictionary<string,string>();
        var pages=new List<string>();
        var timestamps=new HashSet<DateTimeOffset>();
        var reference=FieldMaterialDefaults.Create().References[0];
        var category=FieldMaterialDefaults.Create().Categories.Single(c=>c.Id==reference.CategoryId);
        async Task<(string Id,long Rev)> Write(int index,string note,bool line,int quantity=3){
            var open=await f.Call("field.open",new{revision=f.App.Revision,ticketKey=keys[index],from="2026-03-24",to="2026-03-29"});
            var plan=JsonNode.Parse(open.GetProperty("document").GetProperty("plan").GetRawText())!;
            plan["preparationNote"]=note;plan["noMaterialsRequired"]=index==0&&!line;
            if(line)plan["lines"]=JsonSerializer.SerializeToNode(new[]{new FieldMaterialLine{Id=new string('c',32),
                ReferenceId=reference.Id,Code=reference.Code,Label=reference.Label,Category=category.Name,Unit=reference.Unit,
                Quantity=quantity,PreparedQuantity=1,Reusable=true,Note="Essai & <svg> 'côté' 😊"}},json);
            var saved=await f.Call("field.save",new{token=open.GetProperty("token").GetString(),plan});
            return(saved.GetProperty("id").GetString()!,saved.GetProperty("revision").GetInt64());
        }
        var a=await Write(0,"Vérifier <écran> & câble\r\nA > B",false);
        var b=await Write(2,"Partir à 8 h.",true);
        async Task Stage(){
            var plans=new List<object>();
            foreach(var pair in new[]{a,b}){
                var item=await f.Call("field.open",new{id=pair.Id});
                var document=JsonNode.Parse(item.GetProperty("document").GetRawText())!;
                if(!DateTimeOffset.TryParse(document["observedAtUtc"]?.ToString(),out _))throw new InvalidDataException("Invalid observation");
                document["observedAtUtc"]="2026-03-25T10:45:00+00:00";
                plans.Add(new{id=pair.Id,revision=pair.Rev,conflicts=item.GetProperty("conflicts").GetInt32(),document,
                    verified=!item.GetProperty("snapshotOnly").GetBoolean(),message=item.GetProperty("message").GetString()});
                await f.Call("field.close",new{token=item.GetProperty("token").GetString()});
            }
            stages.Add(plans);
        }
        await Stage();
        int Capture(string html){
            var generated=Regex.Match(html,@"(?<=GLPI Pilot · préparé le )\d{2}/\d{2}/\d{4} \d{2}:\d{2}");
            if(!generated.Success||!DateTime.TryParseExact(generated.Value,"dd/MM/yyyy HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)
                ||html.Contains("<svg>",StringComparison.Ordinal)||html.Contains("GLPI-Pilot-Checks-Session-",StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected report");
            var page=html.Remove(generated.Index,generated.Length).Insert(generated.Index,"@minute");
            var n=pages.IndexOf(page);
            if(n>=0)return n;
            pages.Add(page);return pages.Count-1;
        }
        Dictionary<string,string> Markers()=>Directory.EnumerateFiles(directory,"field-briefing-*.json")
            .ToDictionary(file=>file,file=>File.ReadAllText(file));
        async Task<string> Call(string command,object? raw=null,string role="tech",string save=""){
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(input["token"] is JsonNode label&&tokens.TryGetValue(label.ToString(),out var actual))sent["token"]=actual;
            f.Host.SavePath=save.Length>0?Path.Combine(directory,save):null;f.Host.SaveRequests.Clear();
            if(File.Exists(f.Host.SavePath))throw new IOException("Target must be new");
            var before=Markers();var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);string error="",token="";
            JsonNode? result=null;int? page=null;
            try{
                result=JsonNode.Parse((await f.Call("field."+command,sent)).GetRawText())!;
                if(command=="report"){
                    page=Capture(result["html"]!.GetValue<string>());result.AsObject().Remove("html");
                    var value=result["token"]!.GetValue<string>();
                    if(!Guid.TryParseExact(value,"N",out _)||tokens.ContainsValue(value))throw new IOException("Repeated print handle");
                    token="print"+(tokens.Count+1);tokens.Add(token,value);result["token"]=token;
                    if(result["previous"] is JsonNode previous){
                        if(!timestamps.Contains(previous.GetValue<DateTimeOffset>()))throw new IOException("Unexpected previous date");
                        result["previous"]="@saved";
                    }
                }
                if(command=="export"&&result["cancelled"]!.GetValue<bool>()==false){
                    if(result["path"]!.GetValue<string>()!=f.Host.SavePath)throw new IOException("Unexpected export path");
                    var bytes=File.ReadAllBytes(f.Host.SavePath!);
                    if(bytes.Length==0||bytes[0]!='<')throw new IOException("Unexpected export encoding");
                    page=Capture(new UTF8Encoding(false,true).GetString(bytes));result["path"]=save;
                }
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){
                if(result!=null)throw;
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            var after=Markers();
            var writes=after.Where(row=>row.Value!=before.GetValueOrDefault(row.Key)).Select(row=>{
                var value=JsonNode.Parse(row.Value)!;
                timestamps.Add(value["Created"]!.GetValue<DateTimeOffset>());
                value.AsObject().Remove("Created");
                return value;
            }).ToArray();
            if(after.Count<before.Count||writes.Length>1||f.Host.SaveRequests.Count>1||revision!=f.App.Revision
                ||error.Contains(directory,StringComparison.OrdinalIgnoreCase)||error!=""&&File.Exists(f.Host.SavePath))
                throw new IOException("Unexpected side effect");
            calls.Add(new{stage=stages.Count-1,command,input,role,save,result,error,page,dialogs=f.Host.SaveRequests.Count,writes,markers=after.Count});
            return token;
        }
        object Select((string Id,long Rev) x)=>new{id=x.Id,expectedRevision=x.Rev};
        object Both()=>new{selections=new[]{Select(b),Select(a)},timeZoneId="UTC",title="Chantier <fermé> \"test\" & 📷"};
        object One()=>new{selections=new[]{Select(a)},timeZoneId="UTC"};
        Task<string> Print(string token)=>Call("printed",new{token});
        foreach(var cmd in new[]{"report","printed","export"})await Call(cmd,Both(),"user");
        await Print("absent");await Print(new string('f',33));
        await Call("report");await Call("report",new{selections=Array.Empty<object>()});
        await Call("report",new{selections=Enumerable.Repeat(Select(a),201).ToArray()});
        await Call("report",new{tourId="missing"});
        await Call("report",new{selections=new[]{new{id=new string('d',32),expectedRevision=1}}});
        await Call("report",new{selections=new[]{new{id=a.Id}}});
        await Call("report",new{selections=new[]{new{id=a.Id,expectedRevision=0}}});
        await Call("report",new{selections=new[]{Select(a),Select(a)}});
        await Call("report",new{selections=new[]{Select(a)},title=" "});
        await Call("report",new{selections=new[]{Select(a)},title=new string('x',301)});
        await Call("report",new{selections=new[]{Select(a)},timeZoneId="Missing/Zone"});
        await Call("export");
        var first=await Call("report",One());
        await Call("report");await Print(first);await Print(first);
        var pair=await Call("report",Both());
        await Print(first);await Call("export",Both());await Call("export",Both(),save:"fiches.txt");
        await Print(pair);await Call("report",Both());
        await Call("export",One(),save:"test.HTML");await Call("report",One());
        b=await Write(2,"Ajouter une batterie.",true,4);
        await Stage();
        var diff=await Call("report",Both());await Print(diff);await Call("report",Both());
        await Call("export",Both(),save:"nouveau.html");
        d.Rows.RemoveAt(2);d.ExpectedTotal=d.Rows.Count;f.App.LoadSessionFixture(d);
        await Stage();
        await Call("report",Both());
        var archives=new{selections=new[]{Select(a),Select(b)},timeZoneId="UTC",archive=true};
        await Call("report",archives);
        await Call("export",archives,save:"archives.html");
        await Call("report",archives);
        await Call("report",One(),"admin");
        if(stages.Count!=3||pages.Count<4||tokens.Count<4||timestamps.Count==0)throw new IOException("Printing not exercised");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{source=d.ExtractedAt,reference,category,stages,calls,pages},json));
    }
}
