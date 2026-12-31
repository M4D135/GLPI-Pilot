// Real 6.4 library handlers over a disposable SQLite database, with a host
// which unconditionally refuses external navigation. No real URLs are opened.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class LibraryShelf
{
    const string Site="https://library.invalid/support";
    static JsonSerializerOptions Json=>PilotApplication.Json;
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

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected an isolated library");
        prefs.AutoSync=false;
        var library=new TicketLibraryStore(db);
        var calls=new List<object>();
        var documents=new List<JsonNode>();
        var conflicts=new List<JsonNode>();
        var known=new Dictionary<string,string>();

        // Verify well-formed proof IDs before substituting deterministic IDs.
        void Stable(JsonNode? n)
        {
            if(n is JsonArray list)foreach(var x in list)Stable(x);
            if(n is not JsonObject row)return;
            if(row["confirmationId"] is JsonValue value&&value.ToString().Length>0){
                var raw=value.ToString();
                if(!Guid.TryParseExact(raw,"N",out var guid)||guid==Guid.Empty)
                    throw new InvalidDataException("Invalid body confirmation");
                if(!known.TryGetValue(raw,out var alias)){
                    alias=(known.Count+1).ToString("x32",CultureInfo.InvariantCulture);
                    known.Add(raw,alias);
                }
                row["confirmationId"]=alias;
            }
            if(row["recordedAt"] is JsonValue at&&row["current"]!=null&&row["incoming"]!=null){
                if(!DateTimeOffset.TryParse(at.ToString(),out _)||string.IsNullOrEmpty(row["id"]?.ToString()))
                    throw new InvalidDataException("Invalid conflict metadata");
                row["id"]="conflict-1";row["recordedAt"]="2026-01-16T14:00:00+00:00";
            }
            foreach(var pair in row)Stable(pair.Value);
        }
        async Task Step(string command,object args,string role="tech")
        {
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? answer=null;string error="";
            try{
                var raw=await f.Call("library."+command,args);
                if(command=="get"){
                    answer=JsonSerializer.SerializeToNode(new{stats=raw.GetProperty("stats"),sources=raw.GetProperty("sources"),
                        team=raw.GetProperty("team"),administration=raw.GetProperty("administration")},Json);
                }else if(command=="loadRecords"){
                    var d=f.App.Result??throw new InvalidDataException("No loaded rows");
                    answer=JsonSerializer.SerializeToNode(new{rows=raw.GetProperty("rows"),d.Title,d.Scope,d.Headers,values=d.Rows,
                        d.Complete,d.ExpectedTotal,d.SourceUrl,d.Status,d.Warnings,d.Provenance.SourceKind,d.Provenance.Method},Json);
                }else answer=JsonNode.Parse(raw.GetRawText());
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            Stable(answer);
            var events=f.Events.Where(e=>e.Name is "library.changed" or "session.changed" or "workplace.changed").Select(e=>e.Name).ToArray();
            if((command!="loadRecords"||error!="")&&f.App.Revision!=revision)throw new InvalidDataException("Unexpected source change");
            calls.Add(new{command,args,role,answer,error,events,count=documents.Count,conflictCount=conflicts.Count,delta=f.App.Revision-revision});
        }
        foreach(var name in new[]{"get","search","ticket","reference","open","conflicts","loadRecords","resolution","capture.latest","capture.entries"})
            await Step(name,new{},"user");
        await Step("get",new{});
        await Step("search",new{});
        await Step("ticket",new{key=Key("42")});
        await Step("reference",Ref("42"));
        await Step("conflicts",new{});
        await Step("capture.latest",new{});
        await Step("capture.entries",new{runId=new string('a',32)});
        await Step("capture.entries",new{runId="missing"});
        await Step("capture.entries",new{limit=0});
        var seeds=new[]{Seed("41","Panne imprimante XR45",1,"Matériel"),Seed("42","Imprimante XR45",5,"Matériel"),
            Seed("43","Accès réseau",6,"Réseau"),Seed("44","École 📎",1,"Bureau"),Seed("45","Zèbre",1,"Autre")};
        foreach(var seed in seeds){
            if(seed.Ticket.Id=="42")
                await library.SaveDetailAsync(seed,Detail(seed,"Remplacer le rouleau du chargeur puis relancer l’impression."),new(){Complete=true},"test-reader");
            else await library.ObserveSeedAsync(seed);
            var saved=await library.GetAsync(seed.Ticket)??throw new InvalidDataException("Missing fixture ticket");
            var doc=JsonSerializer.SerializeToNode(saved,Json)!;Stable(doc);documents.Add(doc);
        }
        await Step("get",new{});
        await Step("get",new{},"admin");
        await Step("ticket",new{key=Key("42")});
        await Step("ticket",new{key=Key("43")},"admin");
        await Step("ticket",new{key=Key("41").Replace("library.invalid","other.invalid")});
        await Step("ticket",new{key=new string('x',201)});
        await Step("reference",Ref("42"));
        await Step("reference",new{id="00042",url=Ref("42").Url});
        await Step("reference",Ref("98"));
        await Step("reference",new{id="42",url=Ref("41").Url});
        await Step("reference",new{id="42",url=Ref("42").Url+"&id=42"});
        await Step("reference",new{id="42",url=Site+"/front/ticket.php?id=42"});
        await Step("reference",new{id="x",url=Ref("42").Url});
        await Step("reference",new{id=42,url=Ref("42").Url});
        await Step("reference",new{id=new string('0',21),url=Ref("42").Url});
        await Step("open",new{key=Key("99")});
        await Step("open",new{key=Key("42")});
        await Step("conflicts",new{key=Key("42")});
        await Step("conflicts",new{key=Key("99")});
        await Step("search",new{});
        await Step("search",new{offset=1,limit=2},"admin");
        await Step("search",new{offset=900,limit=5});
        await Step("search",new{installation=Site,resolvedOnly=true});
        await Step("search",new{installation="https://other.invalid/support"});
        foreach(var text in new[]{"#42","00041","imprimante","réseau","ecole","rouleau","voyant orange","XR45","introuvable","!!!"})
            await Step("search",new{text});
        await Step("search",new{limit=0});
        await Step("search",new{limit=101});
        await Step("search",new{offset=-1});
        await Step("search",new{resolvedOnly="oui"});
        await Step("search",new{text=new string('x',1999)+"📎"});
        await Step("resolution",new{});
        await Step("resolution",new{key=Key("99")});
        await Step("resolution",new{key=Key("41"),text=new string('x',301)});
        await Step("resolution",new{key=Key("45")});
        await Step("resolution",new{key=Key("41"),text=""});
        await Step("resolution",new{key=Key("41"),text="introuvable"});
        await Step("resolution",new{key=Key("41")});
        await Step("resolution",new{key=Key("41"),text="imprimante XR45"},"admin");
        var second=seeds[1];
        await library.SaveDetailAsync(second,Detail(second,"Vérifier le câble et redémarrer le boîtier."),new(){Complete=true},"test-reader");
        foreach(var row in await library.GetConflictsAsync(Key("42"))){
            var conflict=JsonSerializer.SerializeToNode(row,Json)!;Stable(conflict);conflicts.Add(conflict);
        }
        if(conflicts.Count!=1)throw new InvalidDataException("Expected one synthetic competing body");
        await Step("conflicts",new{key=Key("42")});
        await Step("conflicts",new{});
        await Step("get",new{});
        await Step("ticket",new{key=Key("42")});
        await Step("search",new{resolvedOnly=true});
        await Step("loadRecords",new{installation=Site});
        await Step("loadRecords",new{installation="https://other.invalid/support"});
        await Step("loadRecords",new{},"admin");
        await using var stream=new FileStream(path,FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(stream,new{site=Site,documents,conflicts,calls},Json);
    }
}
