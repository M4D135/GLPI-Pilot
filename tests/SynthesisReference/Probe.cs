// Differential checks for the local assistant, without a provider or key.
using System.Text.Json;
using GlpiPilot.Core;
var at=DateTimeOffset.UnixEpoch;
var dir=Directory.CreateTempSubdirectory("glpi-synthesis-");
try {
    var storage=new LanguageAssistantStore(Path.Combine(dir.FullName,"assistant.json"));
    var settings=new List<object>();
    foreach(var (n,time,provider,address,model) in new (int,int,string,string,string)[]{
        (1,10,"local","",""),(0,90,"local","",""),(201,90,"local","",""),
        (50,9,"local","",""),(50,181,"local","",""),(200,180,"local","",""),
        (2,90,"unknown","",""),(2,90,"compatible","",""),
        (2,90,"compatible","http://example.invalid/chat/completions","m"),
        (2,90,"compatible","https://example.invalid/chat/completions","m"),
        (2,90,"compatible","http://127.0.0.1:8888/chat/completions","m"),
        (2,90,"compatible","https://example.invalid/?extra=1","m"),
        (2,90,"compatible","https://example.invalid/#hash","m"),
        (2,90,"compatible","https://example.invalid/chat/completions",""),
        (50,90,"local","","")}){
        var input=new LanguageAssistantSettings{MaximumTickets=n,TimeoutSeconds=time,Provider=provider,Endpoint=address,Model=model};
        bool valid=true;
        try{storage.Save(input);}catch(InvalidDataException){valid=false;}
        var current=storage.Load();
        settings.Add(new{input,valid,current});
    }
    var data=new ExtractionResult{Headers=["ID","Titre","Statut","Priorité","Catégorie"],Rows=[
         ["001","Écran","En attente","Haute","Poste"],
         ["2","Clavier","Clos","Basse","Poste"],
         ["3","Disque","Nouveau","Haute","Poste"],
         ["03","Impression","Nouveau","Basse","Impression"],
         ["A","Erreur","En cours","",""],
         ["4","Test","Clos","Haute",""],
         ["5",new string('a',999)+"🚲x","En attente","Haute","Équipement"],
         ["6","Dépannage","Nouveau","Haute","Équipement"]
    ],ExtractedAt=at,Complete=false};
    var rows=Enumerable.Range(0,data.Rows.Count).ToArray();
    object Run(string prompt,string role,int n=50,int[]? selected=null,string[]? requested=null){
        var spec=new{prompt,role,n,selected=selected??rows,requested};
        try {
            var c=LanguageAssistantService.BuildContext(data,new(),"summary",spec.selected,"Sélection",new[]{role},n,requested);
            var outcome=LanguageAssistantLocalEngine.Summarize(prompt,c);
            return new{spec,ok=true,c.Tickets,outcome};
        }catch(InvalidDataException){return new{spec,ok=false};}
    }
    var cases=new[]{
        Run("synthèse","status"),Run("Résumé par état ?","status",2),
        Run("synthèse des tickets par priorité","priority",3),
        Run("synthèse par catégorie","category"),
        Run("synthèse par titre","title"),
        Run("résumé par statut","status",50,[1,2,5,6,6]),
        Run("synthèse","status",50,[2]),
        Run("résumé","status",2,null,["5","003","10"]),
        Run("synthèse","status",2,null,["x"]),
        Run("synthèse par technicien","assignee"),
        Run("synthèse avec réponse","status"),
        Run("synthèse","status",50,[10])
    };
    object Translate(string prompt){
        try {
            var c=LanguageAssistantService.BuildContext(data,new(),"query",rows,"Liste",[],50);
            var q=LanguageAssistantLocalEngine.Translate(prompt,c).Query;
            return new{prompt,ok=true,q.BaseProbe,q.Aggregate,q.AggregateField,q.GroupBy,q.GroupBySecondary,q.GroupByTertiary,filters=q.Conditions.Select(x=>new{x.Field,x.Operator,x.Value}).ToArray()};
        }catch(InvalidDataException){return new{prompt,ok=false};}
    }
    var drafts=new[]{"tickets","tickets actifs par statut","tickets en attente par catégorie puis priorité","tickets clos avec le titre contient « Atlas »","tickets dont le titre est vide","tickets résolus avec priorité = « Haute » par statut","nombre distinct de « Titre » des tickets","nombre distinct de «Titre» des tickets","tickets dont la priorité est renseignée","tickets par origine","tickets sans clause connue"}.Select(Translate).ToArray();
    Console.WriteLine($"{drafts.Length} query drafts.");
    File.WriteAllText(args[0],JsonSerializer.Serialize(new{data.Headers,data.Rows,cases,settings,drafts},new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Console.WriteLine($"{settings.Count} settings and {cases.Length} summaries.");
}finally{dir.Delete(true);}
