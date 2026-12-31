using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class FieldDesk
{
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
        var calls=new List<object>();var json=PilotApplication.Json;
        var ids=new Dictionary<string,string>();
        void Stable(JsonNode? n){
            if(n is JsonArray list)foreach(var row in list) Stable(row);
            else if(n is JsonObject obj)foreach(var pair in obj.ToArray()){
                if(pair.Key is "observedAtUtc" or "updatedAt" && pair.Value is not null){
                    if(!DateTimeOffset.TryParse(pair.Value.ToString(),out var stamp)||stamp==default)throw new IOException("Invalid timestamp");
                    obj[pair.Key]="<time>";
                }else if(pair.Key=="token" && pair.Value!=null){
                    var key=pair.Value.ToString();
                    if(!Guid.TryParseExact(key,"N",out _))throw new IOException("Invalid key");
                    if(!ids.ContainsKey(key))ids[key]="draft-"+ids.Count;
                    obj[pair.Key]=ids[key];
                }else Stable(pair.Value);
            }
        }
        async Task<JsonNode?> Step(string command,object? raw=null,string role="tech"){
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(input["token"] is JsonNode label&&ids.ContainsValue(label.ToString()))sent["token"]=ids.Single(k=>k.Value==label.ToString()).Key;
            JsonNode? result=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{
                var x=await f.Call("field."+command,sent);
                result=JsonSerializer.SerializeToNode(x,json);
                if(command=="open"&&result!=null){
                    if(!JsonNode.DeepEquals(result["catalogue"],JsonSerializer.SerializeToNode(FieldMaterialDefaults.Create(),json)))throw new IOException("Unexpected catalogue");
                    result.AsObject().Remove("catalogue");
                }
                if(command=="versions"&&result?["current"] is JsonNode item){
                    result["current"]=JsonSerializer.SerializeToNode(new{id=item["id"],revision=item["revision"],kind=item["kind"],pending=item["pending"],conflicts=item["conflicts"]},json);
                }
                Stable(result);
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            calls.Add(new{command,input,role,result,error});
            return result;
        }
        object Open(int i)=>new{revision=rev,ticketKey=keys[i],from="2026-03-24",to="2026-03-29"};
        foreach(var cmd in new[]{"get","options","open","close","save","versions","kits","printed","report","export"})
            await Step(cmd,role:"user");
        await Step("get");await Step("options");await Step("get",new{scope="wrong"});
        await Step("open",new{revision=rev-1});await Step("open",new{revision=rev,from="2026-03-24",to="2026-03-29"});
        await Step("open",new{revision=rev,ticketKey="absent",from="2026-03-24",to="2026-03-29"});
        await Step("save",new{token="absent"});await Step("printed",new{token="absent"});
        var first=await Step("open",Open(0))??throw new IOException("Expected an open plan");
        var second=await Step("open",Open(0),"admin");
        var token=first["token"]!.ToString();
        var plan=first["document"]!["plan"]!.DeepClone();var id=plan["id"]!.ToString();
        await Step("kits",new{token});
        await Step("save",new{token});
        var bad=plan.DeepClone();bad["id"]=new string('a',32);
        await Step("save",new{token,plan=bad});
        plan["preparationNote"]="Prendre une rallonge.";
        plan["noMaterialsRequired"]=true;
        plan["title"]="Titre forgé";
        await Step("save",new{token,plan},"user");
        await Step("save",new{token,plan});
        await Step("save",new{token,plan});
        await Step("save",new{token=second!["token"],plan},"admin");
        await Step("close",new{token=second["token"]});
        await Step("versions",new{id});
        await Step("open",new{id});
        await Step("get",new{selectAll=true});await Step("get",new{scope="mine"});
        await Step("get",new{search="école"});await Step("get",new{search="zzz"});
        await Step("get",new{readiness="wrong"});await Step("get",new{includeUnscheduled=false});
        await Step("get",new{technicianKey="LUC BRUN"});await Step("get",new{siteId="absent"});
        await Step("get",new{offset=1,limit=1});await Step("get",new{from="2026-03-24",to="2026-03-29"});
        var done=await Step("open",Open(1));
        await Step("save",new{token=done!["token"],plan=done["document"]!["plan"]});
        var third=await Step("open",Open(2));
        var last=third!["document"]!["plan"]!.DeepClone();
        var reference=FieldMaterialDefaults.Create().References[0];
        var category=FieldMaterialDefaults.Create().Categories.Single(c=>c.Id==reference.CategoryId);
        last["lines"]=JsonSerializer.SerializeToNode(new[]{new FieldMaterialLine{Id=new string('c',32),ReferenceId=reference.Id,
            Code=reference.Code,Label=reference.Label,Category=category.Name,Unit=reference.Unit,Quantity=3,PreparedQuantity=1,Reusable=true}},json);
        await Step("save",new{token=third["token"],plan=last});
        await Step("get",new{selectAll=true});
        await Step("get",new{includeClosed=true,search=reference.Label});
        await Step("close",new{token=done["token"]});await Step("close",new{token=done["token"]});
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{portal,rev,d.Headers,d.Rows,d.ExtractedAt,catalog,calls},json));
    }
}
