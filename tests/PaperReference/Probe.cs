using System.Text.Json;
using GlpiPilot.Core;
var tickets = new[]{ ("1","Ticket #19 : Atlas\t bloqué","Applications"),("4","Incident n° 4, Omega…","Courriel"),("11"," --#99-- ","Autre"),("039"," Soleil   au matin... ","Accès"),("8","Motif court","Applications"),("2"," Deuxième alerte","Courriel"),("12","Poste instable","Applications"),("9","Mémoire épuisée","Courriel"),("1234567890123","Identifiant trop long","C"),("1","Doublon","Nouvelle"),("99",string.Join(" ",Enumerable.Repeat("Longueur",25)),"") }
    .Select((v,i)=>new RelaisBenchHistoryTicket(v.Item1,v.Item2,v.Item3,i%4==0?null:DateTimeOffset.UnixEpoch.AddDays(i%3))).ToArray();
var sets=new[]{0,1,3,5,7,200}.Select(limit=>new{limit,rows=RelaisBench.HistoryQuestions(tickets,limit).Select(x=>new{x.Id,x.Question,x.Category,x.Confidential,x.SameConversation,source=x.Expected!.CitedTickets.Single()})});
var problems=new[]{"Bonjour à tous, le service Atlas reste inaccessible.\nCordialement,\nUsager","Écran noir","Bonjour,\r\nLe module Polaris affiche erreur azur, merci d’avance !","Merci","Lien https://example.invalid/support usager@example.invalid 192.0.2.1 reste inutilisable.","Bonjour, problème Ticket #554 : serveur Atlas bloqué. Bonne journée.","Position impossible\n--\nOpérateur",string.Concat(Enumerable.Repeat("Atlas refuse toute connexion. ",22))};
var cleaned=problems.Select(p=>new{problem=p,question=RelaisExam.Ask("Accès portail Atlas",p)});
var data=new[]{
  ("1","Atlas réseau","A","Atlas fenêtre azur bloquée","purge nacre quartz opale"),
  ("3","Module Orion","B","Orion échoue durant la sauvegarde","profil orange filtre delta"),
  ("55","Atlas bureau","A","Atlas impossible accès bureau","purge nacre quartz opale"),
  ("56","Atlas application","A","Bonjour, Atlas indique panne permanente.","purge nacre quartz opale"),
  ("95","Panne Orion","B","Orion au démarrage écran vide","profil orange filtre delta"),
  ("102","Polaris distant","C","Accès Polaris distant bloqué","certificat cuivre passerelle verte"),
  ("200","Atlas accès local","A","Connexion Atlas refusée au bureau","purge nacre quartz opale")};
var rows=data.Select(t=>new RelaisExamRow(t.Item1,t.Item1,t.Item2,t.Item3));
var library=new RelaisExamLibrary(rows,data.Select(t=>(t.Item1,TicketLibraryResolutionService.RelaisContentWords(t.Item5))));
var exams=new List<object>();
foreach(var (count,number) in new[]{(1,1),(3,2),(4,1),(5,47),(20,1)}){
    var cases=await RelaisExam.PaperAsync(library,count,number,(k,_)=>{var t=data.Single(t=>t.Item1==k);return Task.FromResult((t.Item4,t.Item5));},_=>true,default);
    exams.Add(new{count,number,items=cases.Select(x=>new{x.Id,x.Question,source=x.Ticket.Id,copies=x.Copies.Order(),precedents=x.Precedents.Order()})});
}
var example=RelaisExam.Case(library,3,data[3].Item4,data[3].Item5)!;
var traces=new RelaisExamTrace[]{
    new(data[3].Item5,["1"],["1"],["1"],true),new("nacre",["1"],["1"],[],true),
    new("autre",["3","1"],[],[],true),new("aucun",[],[],[],false),
    new("autre",["1"],["1"],[],false){Refused=true},new("",[],[],[],false){TimedOut=true},
    new("",[],[],[],false),new("autre",["1"],["1"],["1"],true),new("copie",["55"],[],[],true),
    new("fuite",[],["56"],[],true),new("fuite",[],[],["200"],false),new("fuite",["invalide"],[],[],false)};
var marks=traces.Select(t=>RelaisExam.Row(example,RelaisExam.Mark(example,t),0)).ToList();
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{tickets,sets,cleaned,rows=data.Select(t=>new{id=t.Item1,title=t.Item2,category=t.Item3,problem=t.Item4,solution=t.Item5}),exams,traces=traces.Select(t=>new{t.Answer,t.Candidates,t.Read,t.Cited,t.Claims,t.TimedOut,t.Failed,t.Refused}),marks,totals=RelaisExam.Totals(marks)}));
