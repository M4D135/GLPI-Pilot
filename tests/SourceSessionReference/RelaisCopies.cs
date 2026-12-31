// Real 6.4 handlers in the disposable integration fixture. Native dialogs
// are exclusively SessionHost and cannot open a desktop or a network source.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisCopies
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
        var ids=new Dictionary<string,string>();
        var tokens=new Dictionary<string,string>();
        string Alias(Dictionary<string,string> map,string id,string prefix)
        {
            if(!Guid.TryParseExact(id,"N",out _)||map.ContainsKey(id))throw new InvalidDataException("Unexpected handle reuse");
            return map[id]=prefix+(map.Count+1);
        }
        static string Original(Dictionary<string,string> map,string key)=>map.FirstOrDefault(e=>e.Value==key).Key??key;
        string original="Nom;Équipe;Commentaire\r\nAlice fictive;Nord;=6+1\r\nBob fictif;Sud;à revoir";
        string text="Équipe;Code;Ville\r\nBleue;123;Dijon\r\nVerte;456;Nîmes";
        var files=new Dictionary<string,string>{{"atelier.csv",original},{"vide.txt",""},{"copie.exe","Fictif"},{"occupé.csv","Témoin"}};
        foreach(var pair in files)await File.WriteAllTextAsync(Path.Combine(root,pair.Key),pair.Value,new UTF8Encoding(false));
        async Task<string> Step(string command,object? args=null,string pick="",string save="")
        {
            long revision=f.App.Revision;
            f.Host.OpenPath=pick.Length==0?null:Path.Combine(root,pick);
            f.Host.SavePath=save.Length==0?null:Path.Combine(root,save);
            f.Host.SaveRequests.Clear();
            JsonNode? answer=null;
            string error="",written="",handle="";
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["id"] is JsonValue i)sent["id"]=Original(ids,i.ToString());
            if(sent["token"] is JsonValue t)sent["token"]=Original(tokens,t.ToString());
            try{answer=JsonNode.Parse((await f.Call("relais.files."+command,sent)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
            if(answer?["id"] is JsonValue id)answer["id"]=handle=Alias(ids,id.ToString(),"s");
            if(answer?["token"] is JsonValue token)answer["token"]=handle=Alias(tokens,token.ToString(),"p");
            if(answer?["saved"]?.GetValue<bool>()==true){
                if(save==""||files.ContainsKey(save))throw new InvalidDataException("Unexpected copy");
                written=Convert.ToBase64String(await File.ReadAllBytesAsync(f.Host.SavePath!));
            }else if(save!=""&&!files.ContainsKey(save)&&File.Exists(f.Host.SavePath))throw new InvalidDataException("Unexpected file after refusal");
            if(f.Host.Clipboard!=""||revision!=f.App.Revision||error.Contains(root,StringComparison.OrdinalIgnoreCase)
                ||answer?.ToJsonString().Contains("GLPI-Pilot-Checks-Session-")==true||f.Host.SaveRequests.Count>(command=="save"?1:0))
                throw new InvalidDataException("Unexpected side effect");
            calls.Add(new{role,command,args=input,pick,save,answer,error,dialogs=f.Host.SaveRequests.Count,written});
            return handle;
        }
        Task<string> Load(string data)=>Step("load",new{source="text",text=data});
        Task<string> Pick(string name)=>Step("load",new{source="pick"},pick:name);
        Task<string> Preview(string id,string format="csv")=>Step("preview",new{id,format,columns=new[]{0},scrub=false});
        Task<string> Save(string token,string destination="",bool confirmed=true)=>Step("save",new{token,confirmed},save:destination);
        foreach(var op in new[]{"load","preview","save","clear","folder","link","browse","assist","web"}){
            Profile("user");await Step(op);
        }
        Profile("tech");
        await Step("load");await Step("load",new{source="drive"});await Load("  ");await Pick("");
        await Pick("copie.exe");await Pick("vide.txt");
        await Step("clear",new{id="absent"});await Preview("absent");await Save("absent");await Save("",confirmed:false);
        await Step("folder",new{id="absent"});await Step("link",new{url="https://fixture.invalid"});
        await Step("browse",new{question="test",confirmed=false});
        await Step("browse",new{question=" test ",confirmed=true});
        await Step("web",new{question="test",confirmed=false});
        await Step("assist",new{question=""});
        var first=await Load(text);
        if(first=="")throw new InvalidDataException("Missing first handle");
        await Step("folder",new{id=first});await Preview("absent");
        var initial=await Preview(first);
        await Step("preview",new{id=first,format="exe",columns=Array.Empty<int>(),scrub=false});
        await Save(initial);
        await Step("preview",new{id=first,format="txt",columns=Array.Empty<int>()});
        await Step("preview",new{id=first,format="txt",scrub=true});
        foreach(var bad in new[]{new[]{0,0},new[]{3},new[]{-1},new[]{0,1,2,3}})
            await Step("preview",new{id=first,format="csv",columns=bad,scrub=true});
        foreach(var format in new[]{"xlsx","docx","tsv","md","txt","csv"})await Preview(first,format);
        var p=await Step("preview",new{id=first,format="csv",columns=new[]{2,0},scrub=false});
        await Save(p,confirmed:false);await Save("unknown");await Save(p);
        await Save(p,"extension.txt");await Save(p,"occupé.csv");await Save(p,"masqué.csv");
        await Save(p,"rejeu.csv");await Preview(first);
        await Step("clear",new{id="absent"});await Step("clear",new{id=first});await Step("clear",new{id=first});
        var next=await Pick("atelier.csv");
        if(next=="")throw new InvalidDataException("No selected file");
        await Step("preview",new{id=next,format="md",columns=Array.Empty<int>(),scrub=true});
        var q=await Preview(next,"tsv");
        await Save(q,"export.tsv");
        var a=await Load("Une ligne sans tableau\nUne autre ligne");
        await Step("preview",new{id=a,format="txt",columns=Array.Empty<int>(),scrub=false});
        var b=await Load("Identité\tVille\nÉlève fictif\tLyon");
        await Preview(a);await Preview(b);
        Profile("admin");await Preview(b);
        var admin=await Load(text);var approval=await Preview(admin);
        Profile("tech");await Save(approval,"invalide.csv");
        foreach(var pair in files)if(await File.ReadAllTextAsync(Path.Combine(root,pair.Key))!=pair.Value)throw new InvalidDataException("Edited source");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{files,calls},Json));
    }
}
