// Real 6.4 memory operations, private disposable application directory, test cipher,
// no model, browser, network, OS file dialogue or real assistant conversation.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisMemoryBook
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Site="http://session-glpi.test/glpi";
    const string Desk="poste-local";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",Instance)!.GetValue(f.App)!;
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(prefs.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected private memory fixture");
        prefs.AutoSync=false;
        // Set only the in-memory assignment of this disposable fixture. Never write a deployment policy.
        typeof(PilotApplication).GetField("_assignment",Instance)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        if(typeof(PilotApplication).GetProperty("RelaisMeaningVectors",Instance)!.GetValue(f.App)!=null)
            throw new InvalidDataException("Unexpected vectors");
        var calls=new List<object>();
        var ids=new Dictionary<string,string>();
        var tokens=new Dictionary<string,string>();
        var dates=new Dictionary<string,DateTimeOffset>();
        var first=DateTimeOffset.UtcNow;
        string role="tech",owner="";
        void Profile(string r,string who=""){
            role=r;owner=who;
            f.App.UseOperatorFixture(role);
            f.App.UseRelaisIdentityFixture(who);
            if(typeof(PilotApplication).GetProperty("CurrentAudience",Instance)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        Profile("tech");
        string Alias(Dictionary<string,string> map,string value,string prefix)
        {
            if(value.Length==0)return "";
            if(!Guid.TryParseExact(value,"N",out _))throw new InvalidDataException("Bad memory handle");
            if(!map.TryGetValue(value,out var key)) map.Add(value,key=prefix+(map.Count+1));
            return key;
        }
        void Stable(JsonNode? n)
        {
            if(n is JsonArray array){foreach(var x in array)Stable(x);return;}
            if(n is not JsonObject row)return;
            foreach(var pair in row.ToArray())Stable(pair.Value);
            if(row["author"] is JsonValue author&&author.ToString()!=""){
                if(author.ToString()!=Environment.UserName&&author.ToString()!="Auteur fictif")throw new InvalidDataException("Unexpected author");
                row["author"]="Auteur fictif";
            }
            if(row["date"] is JsonValue d){
                var key=row["id"]!.ToString();
                if(!DateTimeOffset.TryParse(d.ToString(),out var stamp)||stamp<first||stamp>DateTimeOffset.UtcNow
                    ||key!=""&&dates.TryGetValue(key,out var old)&&old!=stamp)throw new InvalidDataException("Inconsistent memory date");
                if(key!="")dates[key]=stamp;
                row["date"]=true;
            }
            if(row["expiresAt"] is JsonValue expiry){
                int lifetime=row["action"]?.ToString()=="keep"?43200:600;
                if(!DateTimeOffset.TryParse(expiry.ToString(),out var end)||end<first.AddSeconds(lifetime-1)||end>DateTimeOffset.UtcNow.AddSeconds(lifetime+1))
                    throw new InvalidDataException("Invalid expiry");
                row["expiresAt"]=lifetime;
            }
            if(row["id"] is JsonValue item)row["id"]=Alias(ids,item.ToString(),"m");
            if(row["token"] is JsonValue preview)row["token"]=Alias(tokens,preview.ToString(),"p");
        }
        static string Original(Dictionary<string,string> aliases,string name)=>aliases.FirstOrDefault(e=>e.Value==name).Key??name;
        static string Id(JsonNode? r)=>r?["item"]?["id"]?.ToString()??throw new InvalidDataException("No memory added");
        static string Token(JsonNode? r)=>r?["token"]?.ToString()??throw new InvalidDataException("No preview");
        async Task<JsonNode?> Step(string name,object? args=null,bool export=false)
        {
            var revision=f.App.Revision;
            f.Events.Clear();f.Host.SaveRequests.Clear();
            f.Host.SavePath=export?Path.Combine(root,"souvenirs.txt"):null;
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["id"] is JsonValue i)sent["id"]=Original(ids,i.ToString());
            if(sent["ids"] is JsonArray list)for(int j=0;j<list.Count;j++)
                if(list[j] is JsonValue v&&v.TryGetValue<string>(out var s))list[j]=Original(ids,s);
            if(sent["token"] is JsonValue t)sent["token"]=Original(tokens,t.ToString());
            JsonNode? answer=null;
            string error="",text="";
            var op=name.StartsWith('@')?name:"relais.memory."+name;
            if(op=="@reopen"){
                var field=typeof(PilotApplication).GetField("_relaisMemory",Instance)!;
                var store=field.GetValue(f.App)!;
                store.GetType().GetMethod("Close",Instance)!.Invoke(store,null);
                field.SetValue(f.App,null);
                foreach(var fieldName in new[]{"_relaisErasures","_relaisProposals"}){
                    var dict=typeof(PilotApplication).GetField(fieldName,Instance)!.GetValue(f.App)!;
                    dict.GetType().GetMethod("Clear")!.Invoke(dict,null);
                }
            }else if(op=="@proposal"){
                // Only trusted synthetic input, directly into 6.4's transient sealed queue.
                var itemType=typeof(PilotApplication).Assembly.GetType("GlpiPilot.Core.RelaisMemoryItem")!;
                var item=JsonSerializer.Deserialize(sent.ToJsonString(),itemType,Json)!;
                var proposal=typeof(PilotApplication).GetMethod("Propose",Instance)!.Invoke(f.App,[item,false]);
                var shown=typeof(PilotApplication).GetMethod("ProposalView",Instance)!.Invoke(f.App,[proposal]);
                answer=JsonSerializer.SerializeToNode(shown,Json);
            }else{
                try{answer=JsonNode.Parse((await f.Call(op,sent)).GetRawText());}
                catch(InvalidOperationException e){error=e.Message;}
                if(export){
                    var bytes=await File.ReadAllBytesAsync(f.Host.SavePath!);
                    if(!bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()))throw new InvalidDataException("Missing UTF-8 BOM");
                    text=Encoding.UTF8.GetString(bytes,3,bytes.Length-3);
                    if(!text.Contains(" par Auteur fictif · "))throw new InvalidDataException("Wrong synthetic author");
                    foreach(var day in new[]{first.ToLocalTime(),DateTimeOffset.Now})
                        text=text.Replace(day.ToString("d MMMM yyyy",CultureInfo.CurrentCulture),"@jour");
                }
            }
            Stable(answer);
            if(f.App.Revision!=revision||f.Host.Clipboard!=""||f.Host.SaveRequests.Count>(name=="export"?1:0))
                throw new InvalidDataException("Unexpected fixture side effect");
            calls.Add(new{role,owner,op,args=input,answer,error,dialogs=f.Host.SaveRequests.Count,text});
            return answer;
        }
        Task<JsonNode?> Offer(string term,string meaning)=>Step("@proposal",new{kind="vocabulaire",term,meaning,text=$"« {term} » veut dire « {meaning} »",installation=Desk,author="Auteur fictif"});
        Task<JsonNode?> Show()=>Step("list");
        Task<JsonNode?> Forget(string token,bool confirmed=true)=>Step("forget",new{confirmed,token});
        Task<JsonNode?> Preview(params string[] ids)=>Step("forget.preview",new{ids});
        Task<JsonNode?> Note(string text,bool again=false)=>Step("save",new{confirmed=true,kind="consigne",text,again});
        Task<JsonNode?> Correction(string context,string text)=>Step("save",new{confirmed=true,kind="correction",context,text});
        Task<JsonNode?> Rate(bool works)=>Step("feedback",new{confirmed=true,key="fiche:1",question="Vérifier le poste fictif ?",works});

        await Show(); await Step("export");await Step("clear.preview");await Preview();
        await Step("dismiss",new{token="inconnu"});
        var one=Token(await Offer("BPN","bureau pédagogique numérique"));
        await Show();await Step("dismiss",new{token=one});await Step("dismiss",new{token=one});
        await Step("save",new{token=one,kind="vocabulaire",term="BPN",meaning="bureau pédagogique numérique",confirmed=true});
        var two=Token(await Offer("BPN","bureau pédagogique numérique"));
        await Step("save",new{token=two,kind="vocabulaire",term="BPN",meaning="bureau pédagogique numérique"});
        await Show();
        var word=Id(await Step("save",new{token=two,kind="vocabulaire",term=" BPN ",meaning="« bureau pédagogique   numérique »",confirmed=true}));
        await Step("export");await Step("export",export:true);
        await Step("dismiss",new{token=two});await Show();
        await Step("save",new{kind="vocabulaire",term="bpn",meaning="Bureau pedagogique numerique",confirmed=true});
        await Step("correct",new{id=word,meaning="atelier numérique"});
        await Step("correct",new{id=word,confirmed=true});
        var newWord=Id(await Step("correct",new{id=word,meaning="atelier numérique",confirmed=true}));
        await Step("correct",new{id=word,meaning="atelier",confirmed=true});
        await Step("correct",new{id="absent",text="Modifié",confirmed=true});
        await Step("save",new{confirmed=true,kind="solution"});
        await Step("save",new{confirmed=true,kind="inconnu"});
        await Step("save",new{confirmed=true,kind="vocabulaire",term="BPN"});
        await Step("save",new{confirmed=true,kind="vocabulaire",term="École",meaning="ecole."});
        await Step("save",new{confirmed=true,kind="vocabulaire",term="bureau",meaning=new string('x',81)});
        await Note("...");await Note(new string('x',601));
        await Step("save",new{confirmed=true,kind="consigne",text="Source fictive",key="inconnue"});
        await Step("save",new{confirmed=true,kind="consigne",text="Autre site",source="live",installation="https://ailleurs.invalid/glpi"});
        await Step("save",new{confirmed=true,kind="consigne",text="Autre base",installation="https://absente.invalid/glpi"});
        const string copy="Demander le journal complet du poste avant chaque nouvelle intervention";
        await Step("save",new{confirmed=true,kind="consigne",text=copy,answer=copy});
        var note=Id(await Note("  Consulter   le journal bleu. "));
        await Note("CONSULTER le journal bleu!");
        await Correction("seul","Texte court");
        await Correction(new string('x',181),"Texte long");
        var fix=Id(await Correction("imprimante violette","Contrôler le papier."));
        var fresh=Id(await Correction("Imprimante  violette","Contrôler le rouleau."));
        await Step("correct",new{id=note,text="Consulter le journal bleu.",confirmed=true});
        await Step("correct",new{id=note,text=copy,answer=copy,confirmed=true});
        await Step("correct",new{id=note,text="Contrôler le rouleau.",confirmed=true});
        await Step("feedback",new{key="fiche:1"});await Step("feedback",new{confirmed=true,key="aucune"});
        await Rate(true);await Rate(true);await Rate(false);
        Profile("admin");await Show();await Step("export");
        await Preview("absent");await Preview();
        var stale=Token(await Preview(newWord,newWord));
        await Note("Vérifier le voyant vert.");await Forget(stale);await Forget(stale);
        var before=Token(await Preview(fix));
        await Forget(before,false);await Forget(before);await Forget(before);
        await Preview(fix);await Preview(fresh);
        var plan=Token(await Preview(newWord));
        await Step("@reopen");await Show();await Forget(plan);
        await Forget(Token(await Preview(newWord)));await Show();
        await Step("save",new{confirmed=true,kind="vocabulaire",term="BPN",meaning="atelier numérique"});
        await Step("save",new{confirmed=true,again=true,kind="vocabulaire",term="BPN",meaning="atelier numérique"});
        Profile("user","alpha");await Show();await Step("export");
        await Step("correct",new{id=fresh,text="Autre compte",confirmed=true});await Preview(fresh);
        var mine=Id(await Note("Appeler le bureau intérieur."));
        await Show();var privatePlan=Token(await Preview(mine));
        Profile("user","beta");await Show();await Preview(mine);await Forget(privatePlan);
        await Note("Message du second bureau.");await Step("clear.preview");
        Profile("user","alpha");await Forget(privatePlan);await Show();
        Profile("tech");await Show();await Forget(Token(await Step("clear.preview")));await Show();
        Profile("user","alpha");await Show();await Forget(Token(await Step("clear.preview")));await Show();
        Profile("user","beta");await Show();await Forget(Token(await Step("clear.preview")));
        Profile("tech");
        var current=Id(await Note("Version initiale"));
        for(int v=1;v<=12;v++)current=Id(await Step("correct",new{id=current,confirmed=true,text="Version de test "+v}));
        await Step("@reopen");await Show();await Preview(current);
        await Offer("RDV","rendez-vous");await Show();
        await Forget(Token(await Step("clear.preview")));await Show();
        await Note("Version initiale");await Step("@reopen");await Show();
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{site=Site,calls},Json);
    }
}
