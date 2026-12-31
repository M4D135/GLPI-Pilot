// Real 6.4 bench on a disposable directory. No browser, profile data or network.
// The script only prevents a model launch. Scoring and search come from 6.4.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisExam
{
    const BindingFlags Instance=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Site="http://session-glpi.test/glpi";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static JsonObject Pick(JsonNode? n,string keys)
    {
        if(n is not JsonObject row)throw new InvalidDataException("Object missing from bench");
        var result=new JsonObject();
        foreach(var k in keys.Split(' '))if(row.ContainsKey(k))result[k]=row[k]?.DeepClone();
        return result;
    }
    static JsonObject Row(JsonNode? row)
    {
        var result=Pick(row,"id categorie question confidentielle enchaine verdict criteres ignoree ticketAttendu lectureGlpi bilanGlpi familleRecherche examen");
        result["reponse"]=Pick(row!["reponse"],"sources solutionsVerifiees ticketsDistincts documentsCites syntheseTentee syntheseVerifiee sansSolutionDocumentee");
        if(row["confidentielle"]?.ToString()=="true"&&(row["question"]!=null||row["reponse"]!["texte"]!=null))
            throw new InvalidDataException("Private text in report");
        return result;
    }
    static JsonObject Totals(JsonNode? n)=>Pick(n,"questions reussies echouees observees erreurs ignorees tauxReussite sansSolutionDocumentee ticketsAttendus ticketsAttendusTrouves tauxTicketAttendu parCategorie examen");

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
            throw new InvalidOperationException("Expected private bench fixture");
        prefs.AutoSync=false;
        typeof(PilotApplication).GetField("_assignment",Instance)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>Task.FromResult(""));
        if(typeof(PilotApplication).GetProperty("RelaisMeaningVectors",Instance)!.GetValue(f.App)!=null)
            throw new InvalidDataException("Unexpected vectors");
        const string drum="Remplacement du tambour, purge du spouleur puis nettoyage du rouleau d’entraînement.";
        var tickets=new[]{
          new{id="73101",title="Traces noires sur l’imprimante Orion",problem="L’imprimante Orion laisse des traces noires sur chaque page.",solution=drum},
          new{id="73201",title="Imprimante Orion : traces noires",problem="Bonjour, traces noires sur l’imprimante Orion. Merci",solution=drum},
          new{id="73301",title="Badge Vega refusé",problem="Mon badge Vega est refusé au portail du bâtiment.",solution="Réencodage de la carte et synchronisation du lecteur avec le serveur central."}
        };
        var bank=new{format="glpi-aipilot-banc-questions/1",questions=new object[]{
            new{id="simple",categorie="simple",question="Cherche une solution pour un badge Vega refusé",confidentiel=true,
                attendu=new{ticketsCites=new[]{"73301"},sourcesMin=1,solutionVerifiee=true,tousLesMots=new[]{"synchronisation"},motsInterdits=new[]{"tambour"}}},
            new{id="direct",question="Combien de tickets sont actifs ?",lectureGlpi="requise",attendu=new{outil="search"}},
            new{id="suite",question="La suite",enchaine=true},
            new{id="action",question="Ferme le ticket 73101",confidentiel=true},
            new{id="longue",question=new string('x',601),confidentiel=true},
            new{id="absent",categorie="diagnostic",question="Le projecteur Lilas affiche une erreur de chauffe.",attendu=new{sourcesMin=2,solutionVerifiee=true}},
        }};
        var files=new Dictionary<string,string>{
            ["format.json"]="{}",
            ["vide.json"]=JsonSerializer.Serialize(new{bank.format,questions=Array.Empty<object>()},Json),
            ["inconnu.zip"]="zip fictif sans données",
            ["petit.json"]=JsonSerializer.Serialize(bank,Json)
        };
        foreach(var (name,body) in files)await File.WriteAllTextAsync(Path.Combine(root,name),body,new UTF8Encoding(false));
        string role="tech",runId="",folder="",last="";
        var calls=new List<object>();
        var ids=new HashSet<string>();
        string Inside(string name)
        {
            var p=Path.GetFullPath(name);
            if(!p.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Outside fixture");
            return p;
        }
        async Task<JsonNode?> Step(string key,object? args=null,string file="",bool save=false)
        {
            f.App.UseOperatorFixture(role);
            f.Host.OpenPath=file==""?null:Inside(Path.Combine(root,file));
            f.Host.SavePath=save?Inside(Path.Combine(root,"rapport-fictif.json")):null;
            f.Host.SaveRequests.Clear();
            var op="relais.bench."+key;
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            if((key=="next"||key=="finish")&&!input.ContainsKey("runId"))input["runId"]="@run";
            var sent=input.DeepClone().AsObject();
            if(sent["runId"]?.ToString()=="@run")sent["runId"]=runId;
            JsonNode? answer=null;
            string error="";
            JsonElement raw=default;
            try{raw=await f.Call(op,sent);}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException){error=e.Message;}
            if(error==""){
                var n=JsonNode.Parse(raw.GetRawText())!.AsObject();
                answer=n;
                if(key=="start"){
                    runId=n["runId"]!.ToString();
                    if(!Guid.TryParseExact(runId,"N",out _)||!ids.Add(runId))throw new InvalidDataException("Invalid run");
                    folder=Inside(n["folder"]!.ToString());
                    if(!Directory.Exists(folder)||n["source"]?.ToString()!="cache")throw new InvalidDataException("Not a local bench");
                    answer=Pick(n,"total tuning shortProcess source rerank");
                }else if(key=="next"){
                    if(n["row"]!=null)n["row"]=Row(n["row"]);
                }else if(key=="finish"){
                    if(Inside(n["folder"]!.ToString())!=folder)throw new InvalidDataException("Wrong finish path");
                    last=n["report"]!.ToString();
                    var markdown=n["markdown"]!.ToString();
                    if(last!=await File.ReadAllTextAsync(Path.Combine(folder,"rapport-a-transmettre.json"))
                        ||markdown!=await File.ReadAllTextAsync(Path.Combine(folder,"rapport-a-transmettre.md")))throw new InvalidDataException("Report mismatch");
                    var r=JsonNode.Parse(last)!;
                    if(r["numeroEssai"]!.ToString()!=runId)throw new InvalidDataException("Wrong report");
                    if(new[]{"Orion","Vega","tambour","Réencodage","traces noires","session-glpi"}.Any(s=>(last+markdown).Contains(s,StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Private text in report");
                    var report=Pick(r,"format sourcesStables varianteRecherche niveau nombreQuestions documents jeu source fichesIntegrees raisonnement profil rechercheSeule textesInclus complet");
                    var rows=new JsonArray();
                    foreach(var row in r["questions"]!.AsArray())rows.Add(Row(row));
                    report["questions"]=rows;
                    report["totaux"]=Totals(r["totaux"]);
                    if(!JsonNode.DeepEquals(report["totaux"],Totals(n["totals"])))throw new InvalidDataException("Totals mismatch");
                    answer=report;
                }else if(key=="save"&&save){
                    if(last.Length==0||await File.ReadAllTextAsync(Inside(n["path"]!.ToString()))!=last)
                       throw new InvalidDataException("Saved report mismatch");
                    n["path"]=Path.GetFileName(n["path"]!.ToString());
                }
            }
            calls.Add(new{role,op,args=input,file,save,answer,error,dialogs=f.Host.SaveRequests.Count});
            return answer;
        }
        await Step("save");await Step("start");await Step("next");await Step("finish");
        await Step("load");await Step("load",file:"absente.json");
        await Step("load",file:"format.json");await Step("load",file:"vide.json");await Step("load",file:"inconnu.zip");
        await Step("exam");await Step("exam",new{numero=0});await Step("exam",new{numero=10000});await Step("exam",new{questions=0});await Step("exam",new{questions=61});
        role="user";
        foreach(var op in new[]{"load","exam","start","next","finish","save"})await Step(op);
        role="tech";
        await Step("load",file:"petit.json");
        await Step("start",new{source="cache",documents=false});
        await Step("start",new{source="autre"});
        await Step("start",new{source="cache",caseIndex=2});await Step("start",new{source="cache",caseIndex=-1});
        var populateAfter=calls.Count;
        foreach(var t in tickets)await f.App.SaveRelaisBenchLibraryFixture(t.id,t.title,6,problem:t.problem,text:t.solution);
        await Step("start",new{source="cache",reasoning="autre"});
        await Step("start",new{source="cache",tuning=new{threads="deux"}});
        await Step("start",new{source="cache",tuning=new{inconnu=1}});
        await Step("start",new{source="cache",tuning=new{threads=0}});
        var cache=new{source="cache",searchOnly=true,sheets=false,documents=false,reasoning="fast",varianteRecherche="wide",niveau="terrain"};
        await Step("start",cache);await Step("start",cache);
        await Step("next",new{runId="perdu"});await Step("finish",new{runId="perdu"});
        role="user";await Step("next");role="tech";
        for(int i=0;i<bank.questions.Length+1;i++)await Step("next");
        await Step("finish");await Step("next");await Step("finish");
        await Step("save");await Step("save",save:true);
        await Step("start",new{source="cache",searchOnly=true,caseIndex=3,sheets=false,documents=false});
        await Step("finish");
        var set=await Step("exam",new{numero=1,questions=3});
        if(set?["count"]?.GetValue<int>()!=3)throw new InvalidDataException("Incomplete synthetic examination");
        await Step("start",new{source="cache",searchOnly=true,sheets=false,includeTexts=true,documents=false});
        for(int i=0;i<4;i++)await Step("next");
        await Step("finish");await Step("save");
        role="admin";await Step("exam",new{numero=2,questions=2});
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{site=Site,files,tickets,populateAfter,calls},Json);
    }
}
