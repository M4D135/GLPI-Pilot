using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CompareReceipts
{
    const string Url="https://recurrence.invalid/glpi/front/ticket.php";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected new output");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("Comparison requires a disposable profile");
        var settings=f.App.Settings;
        settings.History.RetentionDays=3650;
        settings.PortalUrl=Url;
        settings.Dashboard.ColumnMappings["assignee"]="Technicien";
        settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
        f.App.UseOperatorFixture("tech");
        var store=new SnapshotStore(Path.Combine(root,"history"));
        var ids=new List<string>();
        var sources=new List<object>();
        ExtractionResult Source(int i)
        {
            var v=SessionFixture.Data();
            v.SourceUrl=v.Provenance.RequestedUrl=Url;
            v.Provenance.RunId=(200+i).ToString("x32");
            v.Provenance.SourceKind="browser";
            v.ExtractedAt=new DateTimeOffset(2026,1,i,15,0,0,TimeSpan.FromHours(1));
            v.Headers=["ID","Titre","Statut","Technicien"];
            v.Rows=i==1 ? [
                ["42","Réseau","En cours","A"],["75","Impression","Nouveau","B"],["23","Courrier","Clos","C"],
                ["9","Portable","Résolu","D"],["8","Vidéo","Inconnu","E"],["11","Accueil","Nouveau","F"]
            ]:[
                ["23","Courrier","Nouveau","C"],["42","Réseau résolu","Résolu","B"],["100","Portable","Nouveau","B"],
                ["8","Vidéo","Inconnu","E"],["11","Accueil","Nouveau","F"]
            ];
            if(i==3)v.Complete=false;
            if(i==4)v.Rows.Add(["0042","Collision","Clos","C"]);
            if(i==5)v.Headers[3]="Sans lien";
            if(i==6)v.Provenance.ScopeFingerprint="other-unit";
            if(i==7)v.Rows[0][1]=new string('a',3999)+"💡OK";
            v.ExpectedTotal=v.Rows.Count;
            return v;
        }
        for(var i=1;i<=7;i++){
            var v=Source(i);
            ids.Add(store.Save(v,settings).Id);
            sources.Add(new{v.Headers,v.Rows,v.SourceUrl,v.Provenance.RequestedUrl,v.Provenance.ScopeFingerprint,v.Provenance.RunId,
                v.Provenance.Method,v.Provenance.ScopeVerified,v.ExtractedAt,v.Complete,v.ExpectedTotal});
        }
        if(store.List().Count!=7)throw new InvalidDataException("Archive lost");
        f.App.LoadSessionFixture(Source(2));
        long revision=f.App.Revision;
        var calls=new List<object>();
        var active="";
        var pairs=new Dictionary<string,string>();
        JsonNode? Clean(object value)
        {
            var root=JsonSerializer.SerializeToNode(value,Json);
            if(root is not JsonObject node)return root;
            foreach(var k in new[]{"beforeId","afterId"})if(node[k] is JsonValue field && ids.IndexOf(field.ToString()) is int index && index>=0)
                node[k]=(index+1).ToString("x32");
            if(node["comparisonId"] is JsonValue key&&pairs.TryGetValue(key.ToString(),out var alias))node["comparisonId"]=alias;
            foreach(var name in new[]{"before","after"})if(node[name] is JsonObject meta){
                var pos=ids.IndexOf(meta["id"]!.ToString());
                if(pos<0||meta["compressedBytes"]!.GetValue<long>()<=0||meta["rulesFingerprint"]!.ToString().Length!=64)
                    throw new InvalidDataException("Metadata missing");
                meta.Remove("compressedBytes");meta.Remove("rulesFingerprint");meta["id"]=(pos+1).ToString("x32");
            }
            return node;
        }
        async Task Step(string name,object input,string role="tech")
        {
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;string error="";
            JsonElement response=default;
            try{response=await f.Call("history."+name,input);}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
            if(error.Length==0){
                if(name=="compare"){
                    active=response.GetProperty("comparisonId").GetString()!;
                    if(!Guid.TryParseExact(active,"N",out _))throw new InvalidDataException("Missing comparison id");
                    pairs.Add(active,(100+pairs.Count).ToString("x32"));
                }
                result=Clean(response);
            }
            if(f.App.Revision!=revision||store.List().Count!=7)throw new InvalidDataException("Unexpected history mutation");
            calls.Add(new{role,name,input=Clean(input),result,error});
        }
        Task Compare(int before,int after,string role="tech")=>Step("compare",new{beforeId=ids[before-1],afterId=ids[after-1]},role);
        await Step("changes",new{comparisonId="unknown"});
        await Step("absent.references",new{revision,comparisonId="unknown"});
        await Compare(1,2,"user");await Compare(2,2);await Compare(2,1);
        await Step("compare",new{beforeId="../other",afterId=ids[1]});
        await Step("compare",new{beforeId=new string('b',32),afterId=ids[1]});
        await Compare(1,2);
        var first=active;
        await Step("changes",new{comparisonId=active},"user");
        await Step("changes",new{comparisonId=active});
        await Step("changes",new{comparisonId=active,limit=1,offset=1});
        await Step("changes",new{comparisonId=active,search="RÉSEAU"},"admin");
        await Step("changes",new{comparisonId=active,kind="Modifié"});
        await Step("changes",new{comparisonId=active,kind="Absent du relevé"});
        await Step("changes",new{comparisonId=active,kind="??"});
        await Step("changes",new{comparisonId=active,limit=0});
        await Step("changes",new{comparisonId=active,search=new string('t',301)});
        await Step("absent.references",new{revision,comparisonId=active});
        await Step("absent.references",new{revision,comparisonId=active},"user");
        await Step("absent.references",new{revision=revision+1,comparisonId=active});
        await Compare(2,1);
        await Step("changes",new{comparisonId=active});
        for(int i=3;i<=7;i++){
            await Compare(1,i);
            await Step("changes",new{comparisonId=active});
            await Step("absent.references",new{revision,comparisonId=active});
        }
        await Step("changes",new{comparisonId=first});
        if(pairs.Count!=6)throw new InvalidDataException("Unexpected number of comparisons");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,sources,revision,settings.Dashboard.ColumnMappings},Json));
    }
}
