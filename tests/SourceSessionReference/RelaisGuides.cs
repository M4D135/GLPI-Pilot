// Real 6.4 handlers in the disposable integration fixture. Native dialogs
// are exclusively SessionHost and cannot open a desktop or a network source.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisGuides
{
    const BindingFlags Instance=BindingFlags.Instance|BindingFlags.NonPublic;
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected private fixture");
        typeof(PilotApplication).GetField("_assignment",Instance)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        string role="tech";
        void Profile(string r){
            role=r;f.App.UseOperatorFixture(role);
            if(typeof(PilotApplication).GetProperty("CurrentAudience",Instance)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        Profile("tech");
        var calls=new List<object>();
        // Fail closed at both model boundaries so a provisioned workstation
        // cannot analyze the synthetic documents in a user's real environment.
        Func<string,CancellationToken,Task<string>> unavailable=(_,_)=>throw new InvalidDataException("Analyse indisponible dans cet essai.");
        typeof(PilotApplication).GetProperty("RelaisDocumentTestAnalysis",Instance)!.SetValue(f.App,unavailable);
        f.App.ScriptRelaisVectorsFixture((_,_)=>Task.FromResult<byte[][]?>(null));
        var job=typeof(PilotApplication).GetField("_relaisDocumentsJob",Instance)!;
        var store=typeof(PilotApplication).GetField("_relaisDocuments",Instance)!;
        async Task Complete(){
            if(job.GetValue(f.App) is {} current)
                await ((Task)current.GetType().GetField("Completion",Instance)!.GetValue(current)!).WaitAsync(TimeSpan.FromSeconds(60));
        }
        var files=new Dictionary<string,string>{
            ["Guide A.md"]="# Accès distant\n\nInstaller le client Atlas. Vérifier la connexion VPN.\n\nLa procédure locale a été publiée.\n",
            ["Guide B.md"]="# Accès distant\n\nInstaller le client Atlas. Vérifier la connexion VPN.\n\nUtiliser le certificat Boréal.\n",
            ["Bureau.txt"]="Régler le scanner Optique. Vérifier le bac papier.\r\n\r\nChoisir le format portrait.",
            ["déjà.md"]="# Accès distant\n\nInstaller le client Atlas. Vérifier la connexion VPN.\n\nLa procédure locale a été publiée.\n",
            ["vide.txt"]="",
            ["refus.csv"]="Libellé;Valeur\nEssai;1",
            ["édition.txt"]="Avant relecture."
        };
        foreach(var pair in files)await File.WriteAllTextAsync(Path.Combine(root,pair.Key),pair.Value,new UTF8Encoding(false));
        var ids=new Dictionary<string,string>();
        var previews=new Dictionary<string,string>();
        var dates=new Dictionary<string,DateTimeOffset>();
        var earliest=DateTimeOffset.UtcNow.AddSeconds(-1);
        string Name(Dictionary<string,string> map,string id,string prefix)
        {
            if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid document handle");
            if(!map.TryGetValue(id,out var alias))map[id]=alias=prefix+(map.Count+1);
            return alias;
        }
        string Rewrite(string value,bool outgoing){
            foreach(var pair in ids.Concat(previews)){
                var from=outgoing?pair.Value:pair.Key;
                var to=outgoing?pair.Key:pair.Value;
                if(value==from||value.StartsWith(from+":",StringComparison.Ordinal)
                    ||value.StartsWith("document:"+from+":",StringComparison.Ordinal))
                    return value.Replace(from,to,StringComparison.Ordinal);
            }
            return value;
        }
        void Project(JsonNode? n,bool outgoing)
        {
            if(n is JsonArray a){foreach(var v in a)Project(v,outgoing);return;}
            if(n is not JsonObject row)return;
            if(!outgoing&&row["importedAt"] is JsonValue imported){
                var id=row["id"]!.ToString();
                if(!DateTimeOffset.TryParse(imported.ToString(),out var when)||when<earliest||when>DateTimeOffset.UtcNow.AddSeconds(1)
                    ||dates.TryGetValue(id,out var previous)&&previous!=when)throw new InvalidDataException("Invalid document time");
                dates[id]=when;row["importedAt"]=true;Name(ids,id,"d");
            }
            if(!outgoing&&row["selection"] is JsonValue handle)Name(previews,handle.ToString(),"s");
            foreach(var item in row.ToArray()){
                if(item.Value is JsonValue v&&v.TryGetValue<string>(out var text)
                    &&item.Key is "id" or "documentId" or "previous" or "supersededBy" or "passageId" or "key" or "selection")
                    row[item.Key]=Rewrite(text,outgoing);
                else Project(item.Value,outgoing);
            }
        }
        async Task<JsonNode?> Step(string command,object? args=null,string pick="")
        {
            var revision=f.App.Revision;
            f.Host.OpenPath=pick.Length==0?null:Path.Combine(root,pick);
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!;
            var sent=input.DeepClone();Project(sent,true);
            JsonNode? answer=null;
            string error="";
            if(command=="@reopen"){
                await Complete();
                job.SetValue(f.App,null);
                store.SetValue(f.App,null);
            }else if(command=="@rewrite"){
                await File.WriteAllTextAsync(Path.Combine(root,pick),sent["text"]!.ToString(),new UTF8Encoding(false));
            }else{
                try{answer=JsonNode.Parse((await f.Call("relais.documents."+command,sent)).GetRawText());}
                catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
                if(answer?["started"]?.GetValue<bool>()==true)await Complete();
            }
            if(revision!=f.App.Revision||f.Host.Clipboard!=""||f.Host.SaveRequests.Count!=0
                 ||error.Contains(root,StringComparison.OrdinalIgnoreCase)||answer?.ToJsonString().Contains("GLPI-Pilot-Checks-Session-")==true)
                throw new InvalidDataException("Unexpected side effect");
            Project(answer,false);
            calls.Add(new{role,command,args=input,pick,answer,error});
            return answer;
        }
        async Task<string> Preview(string file)=>(await Step("import",new{path="non-choisi.txt"},file))?["selection"]?.ToString()??throw new InvalidDataException("No selection");
        Task<JsonNode?> Commit(string selection,bool confirmed=true)=>Step("commit",new{selection,confirmed});
        Task<JsonNode?> Status()=>Step("status");
        Task<JsonNode?> Read(string id)=>Step("read",new{id});
        Task<JsonNode?> Enable(string id,bool enabled)=>Step("enable",new{id,enabled});
        Task<JsonNode?> Ask(string question)=>Step("query",new{question});
        async Task<string> Add(string file){
            await Commit(await Preview(file));
            var status=await Status();
            return status!["documents"]!.AsArray().Single(x=>x!["name"]!.ToString()==file)!["id"]!.ToString();
        }
        Profile("user");
        foreach(var command in new[]{"status","import","commit","priority","describe","versions","process","cancel","enable","remove","query","read","ocr.select","ocr.preview","ocr.import"})
            await Step(command);
        Profile("tech");
        await Status();await Step("import");await Step("ocr.select");
        await Step("ocr.preview");await Step("ocr.import");await Step("cancel");await Step("process");
        await Step("commit");await Step("priority");await Step("remove",new{id="incorrect"});
        await Read("incorrect");await Ask("  ");await Ask(new string('a',1999)+"📄");
        string absent=new('4',32);
        await Read(absent);await Step("remove",new{id=absent});await Step("process",new{id=absent});
        await Enable(absent,true);
        await Step("describe",new{id=absent,authority="Externe"});
        await Step("describe",new{id=absent,reviewed="2026-02-29"});
        await Step("describe",new{id=absent,owner=new string('x',79)+"🎯"});
        await Step("describe",new{id=absent,edition="1"});
        await Step("versions",new{previous=absent,id=absent});
        await Step("versions",new{previous=absent,id=absent,confirmed=true});
        await Preview("vide.txt");await Preview("refus.csv");
        var cancel=await Preview("Bureau.txt");
        await Commit("inconnu");await Commit(cancel,false);await Commit(cancel);await Status();
        var changed=await Preview("édition.txt");
        await Step("@rewrite",new{text="Version modifiée."},"édition.txt");
        await Commit(changed);await Status();
        var a=await Add("Guide A.md");
        await Read(a);
        await Step("read",new{id=a,offset=-1});await Step("read",new{id=a,offset=10001});await Step("read",new{id=a,offset=20});
        await Step("read",new{id=a,passageId=a+":00001"});
        await Step("read",new{id=a,passageId=a+":99999"});
        await Step("priority",new{id=a});
        await Commit(await Preview("déjà.md"),false);
        await Step("describe",new{id=a,authority="Procédure officielle",owner="Service fictif",edition="1.0",reviewed="2024-02-29"});
        await Ask("Atlas");await Ask("VPN");await Ask("toner");await Status();
        await Step("@reopen");await Status();
        var b=await Add("Guide B.md");
        await Step("versions",new{previous=a,id=b});
        await Step("versions",new{previous=a,id=b,confirmed=true});await Status();
        await Step("versions",new{previous=a,id=b,confirmed=true});
        await Read(a);await Ask("Boréal");await Ask("Atlas");
        await Enable(b,false);await Ask("Atlas");await Step("process",new{id=b});
        await Enable(a,true);await Status();
        Profile("admin");await Read(a);await Ask("Atlas");await Status();
        await Step("describe",new{id=a,authority="Pratique locale",edition="2"});
        var c=await Add("Bureau.txt");
        await Ask("scanner");await Ask("papier");await Ask("Outlook");await Status();
        await Step("remove",new{id=c});await Read(c);await Step("remove",new{id=c});await Ask("scanner");await Status();
        Profile("tech");
        await Step("remove",new{id=a});await Step("remove",new{id=b});await Step("@reopen");await Status();
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{files,calls},Json));
    }
}
