// Real 6.4 handlers in the disposable integration fixture. Native dialogs
// are exclusively SessionHost and cannot open a desktop or a network source.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisPreparation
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
        // Isolated callbacks only. Fail part-way, reopen, resume, replay.
        var runs=new List<object>();
        int generation=0, attempt=0, embedding=0;
        Func<string,CancellationToken,Task<string>> write=(raw,ct)=>{
            ct.ThrowIfCancellationRequested();
            using var prompt=JsonDocument.Parse(raw);
            var paragraphs=prompt.RootElement.GetProperty("passages").EnumerateArray().ToArray();
            string key=paragraphs[0].GetProperty("id").GetString()!;
            int start=int.Parse(key.Split(':').Last(),CultureInfo.InvariantCulture);
            int size=paragraphs.Length;
            var at=++attempt;
            runs.Add(new{generation,kind="analysis",start,size});
            if(at==1)return Task.FromResult("{\"informations\":[]}");
            var quote=at==3?"Repère inventé":paragraphs[0].GetProperty("texte").GetString()!;
            var item=new{passage=key,extrait=quote,information="Consigne fictive "+start};
            return Task.FromResult(JsonSerializer.Serialize(new{informations=new[]{item,item}}));
        };
        typeof(PilotApplication).GetProperty("RelaisDocumentTestAnalysis",Instance)!.SetValue(f.App,write);
        f.App.ScriptRelaisVectorsFixture((texts,ct)=>{
            ct.ThrowIfCancellationRequested();
            int start=int.Parse(texts[0].Split(' ')[1],CultureInfo.InvariantCulture);
            int size=texts.Count;
            runs.Add(new{generation,kind="vectors",start,size});
            bool ok=++embedding!=2;
            return Task.FromResult<byte[][]?>(texts.Select((_,i)=>{
                var row=new byte[1024];
                if(ok)row[start+i]=127;
                return row;
            }).ToArray());
        });
        var job=typeof(PilotApplication).GetField("_relaisDocumentsJob",Instance)!;
        var store=typeof(PilotApplication).GetField("_relaisDocuments",Instance)!;
        async Task Complete(){
            if(job.GetValue(f.App) is {} current)
                await ((Task)current.GetType().GetField("Completion",Instance)!.GetValue(current)!).WaitAsync(TimeSpan.FromSeconds(60));
        }
        var files=new Dictionary<string,string>{
            ["Mémento.md"]=string.Join("\n\n",Enumerable.Range(1,14).Select(i=>$"Étape {i} : vérifier le papier du scanner et ranger les documents au bureau technique."))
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
        var id=await Add("Mémento.md");
        await Read(id);
        await Step("@reopen");await Status();
        generation=1;
        await Step("process",new{id});await Status();await Read(id);
        generation=2;
        await Step("process",new{id});await Status();
        await Step("@reopen");await Ask("scanner");await Read(id);
        await Enable(id,false);await Step("process",new{id});await Enable(id,true);
        await Step("remove",new{id});await Step("@reopen");await Status();
        if(attempt!=5||embedding!=3)throw new InvalidDataException($"Unexpected model calls {attempt}/{embedding}");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{files,calls,runs,parser=Parser()},Json));
    }
    static object Parser()
    {
        const BindingFlags Methods=BindingFlags.Static|BindingFlags.NonPublic;
        var assembly=typeof(PilotApplication).Assembly;
        var item=assembly.GetType("GlpiPilot.Core.RelaisDocumentPassage",true)!;
        var rag=assembly.GetType("GlpiPilot.Core.RelaisRagPreparation",true)!;
        var key=new string('a',32);
        var parts=new[]{"L’accès   VPN\nest rétabli. L'accès VPN est rétabli.",
            "Droits d’édition\u00a0  du service.","Note de fin.",new string('a',850),new string('b',900),new string('c',900)};
        var batch=Array.CreateInstance(item,parts.Length);
        string Id(int n)=>key+":"+n.ToString("D5",CultureInfo.InvariantCulture);
        for(int i=0;i<parts.Length;i++)batch.SetValue(Activator.CreateInstance(item,Id(i+1),key,i+1,"Repère "+(i+1),parts[i],new string('a',64)),i);
        var reads=new List<object>();
        void Read(string raw){
            string? answer=null;
            string error="";
            try{answer=(string?)rag.GetMethod("Read",Methods)!.Invoke(null,new object[]{raw,batch});}
            catch(TargetInvocationException ex)when(ex.InnerException is InvalidDataException failure){error=failure.Message;}
            reads.Add(new{raw,answer,error});
        }
        string Reply(int i,string excerpt,string note="Note de lecture.")=>JsonSerializer.Serialize(new{informations=new[]{new{passage=Id(i),extrait=excerpt,information=note}}});
        Read(Reply(1,"L'accès VPN est rétabli."));
        Read(Reply(1,"L’accès VPN est rétabli."));
        Read(Reply(2,"d'édition du service"));
        Read("  \u0060\u0060\u0060json\n"+Reply(3,"Note de fin.")+"\n\u0060\u0060\u0060  ");
        Read(Reply(2,"Droits d'edition"));
        Read(Reply(3,"note de fin."));
        Read(Reply(3,"fin"));
        Read(Reply(4,new string('a',601)));
        Read(Reply(2,"Droits","   "));
        Read(Reply(8,"Droits"));
        Read(Reply(2,"Droits","Rappel\0privé"));
        Read("{\"informations\":[]}");
        Read("{\"informations\":[1]}");
        Read("Texte");
        var counts=Enumerable.Range(0,parts.Length+1).Select(offset=>
            ((System.Collections.ICollection)rag.GetMethod("Next",Methods)!.Invoke(null,new object[]{batch,offset})!).Count).ToArray();
        var totals=new List<object>();
        foreach(var count in new[]{0,59989,60000}){
            object[] parameters={new string('a',count),"🌟 abcdefg",false};
            var combined=(string)rag.GetMethod("Append",Methods)!.Invoke(null,parameters)!;
            totals.Add(new{count,bounded=(bool)parameters[2],length=combined.Length,
                digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(combined)))});
        }
        return new{key,parts,reads,counts,totals};
    }
}
