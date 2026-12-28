// Replay actual published card, storage and workstation decisions. Synthetic input only.
using GlpiPilot.Assistant;
using GlpiPilot.Core;
using System.Text.Json;
var clock=DateTimeOffset.UnixEpoch;
var dir=Directory.CreateTempSubdirectory("glpi-savoir-");
try {
    var rest = new List<string>();
    for(int mask=0;mask<32;mask++)
        foreach(var mains in new bool?[]{null,false,true})
            foreach(var seconds in new int?[]{null,179,180,181})
                rest.Add(new StudyRest((mask&1)>0,(mask&2)>0,(mask&4)>0,(mask&8)>0,(mask&16)>0,mains,seconds is int n ? TimeSpan.FromSeconds(n):null).Waits);
    const string topic="Bourrage laser";
    const string fix="Nettoyage du rouleau laser.";
    var ct=CancellationToken.None;
    var notes=new List<StudyNote>{
        new("11",clock,["Bourrage laser papier."],[],[fix],["Test impression réussi."]),
        new("12",clock.AddDays(1),["Bourrage laser papier."],["Galet usé."],[fix,"Remplacement du galet."],[])
    };
    var card=StudyCard.Assemble(topic,notes)!;
    var corrected=card.Corrected(["Signalement au démarrage."],[],[" "+fix,fix,"Remplacement du galet papier.",""],["Vérification terminée."]);
    object Change(string[] lines) {
        try { var c=card.Corrected([],[],lines,[]);return new{lines,answer=c.Serve("1",null).Answer}; }
        catch(InvalidDataException e) {return new{lines,error=e.Message};}
    }
    var changes=new[]{Change([]),Change([new string('x',501)]),Change(Enumerable.Range(0,9).Select(i=>"Geste "+i).ToArray()),
        Change([new string('x',500),fix]), Change([fix,"Fini !","Contrôle…","Doute ?","Bilan :"])};
    const string site="https://study.example/glpi/";
    StudyStore Store()=>new(new TicketLibraryStore(Path.Combine(dir.FullName,"library.db")),()=>clock);
    var store=Store();
    var t=await store.OpenAsync(site,topic,"test",StudyTopic.Person,ct);
    var steps=new List<object>();
    async Task Step(string action,bool ok=true) {
        store=Store();
        var rows=await store.CardsAsync(site,ct);
        var served=await store.ServedAsync(site,ct);
        var current=(await store.TopicsAsync(site,ct)).Single();
        steps.Add(new{action,ok,current.Refused,allowed=await store.AtRestAsync(ct),rows=rows.Select(x=>new{x.Status,x.Reason,x.Reviewed.HasValue}).ToArray(),answers=served.Select(x=>x.Card.Serve(x.Id,x.Reviewed).Answer).ToArray()});
        clock=clock.AddMinutes(1);
    }
    async Task<string> Propose(){
        await store.ProposeAsync(t,card,[],[],ct);
        var id=(await store.CardsAsync(site,ct))[0].Id;
        await Step("propose");
        return id;
    }
    async Task Decide(string id,string action){
        try {
            await store.ReviewAsync(id,action=="wrong"?"wrong":action=="never"?"withdrawn":"kept",action=="corrected"?corrected:null,action=="never",ct);
            await Step(action);
        } catch(InvalidOperationException){await Step(action,false);}
    }
    await Step("initial");
    await store.AllowAtRestAsync(true,ct);await Step("on");
    var a=await Propose();
    await Decide(a,"exact");
    await store.RefutedAsync(a,"A",ct); await Step("A");
    await store.RefutedAsync(a,"A",ct); await Step("A");
    await store.RefutedAsync(a,"B",ct); await Step("B");
    await Decide(a,"exact");
    var b=await Propose();
    await Decide(b,"corrected");
    await Decide(b,"wrong");
    await Decide(b,"exact");
    var c=await Propose();
    await Decide(c,"exact");
    var d=await Propose();
    await Decide(d,"exact");
    var e=await Propose();
    await Decide(e,"never");
    await store.AllowAtRestAsync(false,ct);await Step("off");
    File.WriteAllText(args[0],JsonSerializer.Serialize(new{rest,card,corrected,changes,steps},new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Console.WriteLine($"{rest.Count} waits, {steps.Count} reloads, {changes.Length} edits.");
}finally{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    dir.Delete(true);
}
