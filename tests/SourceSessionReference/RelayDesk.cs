// Real 6.4 memory operations, private disposable application directory, test cipher,
// no model, browser, network, OS file dialogue or real assistant conversation.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelayDesk
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Site="https://library.invalid/support";
    const string Answer="Remplacer le rouleau du chargeur puis relancer l’impression.";
    const string Asked="Imprimante XR45 en panne ?";
    const string Chat="fiche-fictive";
    static readonly DateTimeOffset Stamp=new(2026,1,16,10,0,0,TimeSpan.Zero);
    static TicketReference Ref(string id)=>new(id,Site+"/front/ticket.form.php?id="+id);
    static string Key(string id)=>TicketLibraryRules.Key(Ref(id));

    static TicketLibrarySeed Seed(string id,string title,int status,string category)
    {
        var stamp=Stamp.AddDays(-1).AddMinutes(int.Parse(id,CultureInfo.InvariantCulture));
        var s=new TicketLibrarySeed{Ticket=Ref(id),Title=title,StatusCode=status,Category=category,ObservedAt=Stamp,
            Status=status switch{5=>"Résolu",6=>"Clos",_=>"Nouveau"},LastModifiedAt=stamp,
            LastModifiedRaw=stamp.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture),LastModifiedReliable=true,
            LastModifiedPrecision="seconds",IndexHeaders=["ID","Titre","Statut","Catégorie","Zone","Zone",""],
            IndexValues=[id,title,"donnée source",category,"Nord","Atelier","Local"]};
        if(id=="45"){s.IndexHeaders=["ID","Titre","Bureau"];s.IndexValues=[id,title,"Annexe"];}
        return s;
    }

    static TicketDetailResult Detail(TicketLibrarySeed seed,string text)
    {
        var stamp=Stamp.AddHours(1);
        return new(){Ticket=seed.Ticket,Title=seed.Title,ReadAt=stamp,Sections=[
            new(){Name="Conversation",Kind="timeline",TabKey="history",Data=new(){
                Headers=["Type","Date","Auteur","Commentaire"],
                Rows=[new[]{"Suivi","16/01/2026","Essai","Lecture du voyant orange."},
                    new[]{"Solution","16/01/2026","Essai",text}],Complete=true,ExtractedAt=stamp,
                Provenance=new(){RunId=seed.Ticket.Id.PadLeft(32,'0'),StartedAt=stamp,FinishedAt=stamp}}}]};
    }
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
        var library=new TicketLibraryStore(prefs.DatabasePath);
        var seeds=new[]{Seed("42","Imprimante XR45",5,"Matériel"),Seed("43","Imprimante XR45 annexe",6,"Matériel")};
        var facts=new List<object>();
        foreach(var seed in seeds){
            var solution=seed.Ticket.Id=="42"?Answer:"Contrôler le voyant puis refermer le capot de la machine.";
            await library.SaveDetailAsync(seed,Detail(seed,solution),new(){Complete=true},"test-reader");
            var document=await library.GetAsync(seed.Ticket)??throw new InvalidDataException("Missing synthetic case");
            if(document.Installation!=Site||document.Key!=Key(seed.Ticket.Id))
                throw new InvalidDataException("Wrong synthetic source");
            facts.Add(new{key=document.Key,id=seed.Ticket.Id,title=seed.Title,solution});
        }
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
            }else{
                try{answer=JsonNode.Parse((await f.Call(op,sent)).GetRawText());}
                catch(InvalidOperationException e){error=e.Message;}
                if(export){
                    var bytes=await File.ReadAllBytesAsync(f.Host.SavePath!);
                    if(!bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()))throw new InvalidDataException("Missing UTF-8 BOM");
                    text=Encoding.UTF8.GetString(bytes,3,bytes.Length-3);
                    var author=" par "+Environment.UserName+" · ";
                    if(!text.Contains(author,StringComparison.Ordinal))throw new InvalidDataException("Missing author");
                    text=text.Replace(author," par Auteur fictif · ",StringComparison.Ordinal);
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
        Task<JsonNode?> Show()=>Step("list");
        Task<JsonNode?> Forget(string token,bool confirmed=true)=>Step("forget",new{confirmed,token});
        Task<JsonNode?> Preview(params string[] ids)=>Step("forget.preview",new{ids});
        Task<JsonNode?> Rate(string id,bool works,string question=Asked,bool confirmed=true,string installation=Site)
            =>Step("feedback",new{confirmed,key=Key(id),source="cache",conversationId=Chat,chunkKey="",installation,works,question});
        Task<JsonNode?> Link(string id,string text,bool again=false,string installation=Site)
            =>Step("save",new{confirmed=true,kind="consigne",source="cache",conversationId=Chat,installation,key=Key(id),chunkKey="",text,again});
        await Show(); await Step("export");await Step("clear.preview");
        await Rate("42",true,confirmed:false);
        await Rate("42",true,installation:"https://autre.invalid/support");
        await Link("42","Confirmer au bureau.",installation:"https://autre.invalid/support");
        await Step("save",new{confirmed=true,kind="solution",key=Key("42"),installation=Site,source="cache",text=Asked});
        await Step("feedback",new{confirmed=true,source="cache",installation=Site,key="fiche:inconnue",works=true,question=Asked});
        var firstVote=Id(await Rate("42",true));
        await Rate("42",true);
        await Show();
        var stale=Token(await Preview(firstVote));
        var opposite=Id(await Rate("42",false));
        await Forget(stale);
        await Rate("42",false);
        var otherTicket=Id(await Rate("43",true));
        var secondQuestion=Id(await Rate("42",true,"Imprimante XR45 en bourrage papier ?"));
        await Show();
        await Step("correct",new{id=firstVote,confirmed=true,text="Ancien avis."});
        await Step("correct",new{id=opposite,works=true});
        await Step("correct",new{id=opposite,confirmed=true,works=false});
        var revised=Id(await Step("correct",new{id=opposite,confirmed=true,text="XR45 en panne dans le bureau bleu ?"}));
        var note=Id(await Link("42","Contrôler les voyants."));
        await Link("42","Contrôler les voyants.");
        await Link("43","Contrôler les voyants.");
        await Link("42",Answer);
        await Step("correct",new{id=note,text=Answer,confirmed=true});
        var edited=Id(await Step("correct",new{id=note,text="Consulter le journal.",confirmed=true}));
        await Show();await Step("export");await Step("export",export:true);
        var lost=Token(await Preview(otherTicket,secondQuestion));
        await Step("@reopen");await Show();await Forget(lost);
        Profile("admin");await Show();await Step("export",export:true);
        var removed=Token(await Preview(otherTicket,otherTicket));
        await Forget(removed,false);await Forget(removed);await Forget(removed);await Show();
        await Rate("43",true);
        await Forget(Token(await Preview(edited))); await Show();
        await Link("42","Consulter le journal.");
        await Link("42","Consulter le journal.",true);
        Profile("user","alpha");await Show();await Step("export");await Preview(revised);
        await Step("correct",new{id=revised,text="Autre compte",confirmed=true});
        await Step("clear.preview");
        Profile("tech");await Show();
        await Forget(Token(await Preview(revised,secondQuestion)));await Show();
        await Step("export",export:true);
        var all=Token(await Step("clear.preview"));
        await Forget(all);await Show();await Step("export");
        await Step("@reopen");await Show();
        await Rate("42",true);await Show();await Forget(Token(await Step("clear.preview")));await Show();
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{site=Site,facts,calls},Json);
    }
}
