using System.Text.Json;
using GlpiPilot.Core;
var at=new DateTimeOffset(2026,12,10,12,0,0,TimeSpan.Zero);
var rows=new List<string[]>{
    new[]{"Suivi","2026-12-01 08:15","Élodie","Vérifier réseau\nétage deux","","Publique"},
    new[]{"Tâche","2026-12-02 07:30","Jean","Désactiver le port","","Publique"},
    new[]{"Suivi","inconnue","Élodie","Échec du test","","Publique"},
    new[]{"Suivi","2026-12-05 13:15","ELODIE","Prêt","","Publique"},
    new[]{"Solution","2026-12-06 17:20","René","Câble remplacé","","Publique"}};
var detail=new TicketDetailResult{Ticket=new("42","https://fixture.example/glpi/front/ticket.form.php?id=42"),ReadAt=at,
Sections=[new(){Name="Chronologie",Kind="timeline",Data=new(){Headers=["Type","Date","Auteur","Contenu","Informations","Visibilité"],Rows=rows}},
new(){Name="Détails",Kind="fields",Data=new(){Headers=["Nom","Valeur"],Rows=[["Objet","RÉSEAU"],["Demandeur","Élodie"]]}}]};
var sections=detail.Sections.Select(section=>new{name=section.Name,kind=section.Kind,key=TicketReadingService.SectionKey(section),headers=section.Data.Headers,rows=section.Data.Rows});
var queries=new[]{"","  reseau ","Chronologie","details","elodie","RÉSEAU","RE\u0301SEAU","vérifier","prêt","introuvable","Publique","étage deux"}.Select(q=>new{q,hits=TicketReadingService.Search(detail,q).Select(h=>new{section=h.SectionIndex,row=h.RowIndex,text=h.Text})});
var filters=new List<object>();
foreach(var kind in new[]{"","suivi","Tâche"})foreach(var author in new[]{"","elodie"})foreach(var dated in new[]{false,true}){
    var a=dated?new DateTime(2026,12,1):(DateTime?)null;
    var b=dated?new DateTime(2026,12,5):(DateTime?)null;
    var f=TicketReadingService.Filter(rows,new(kind,author,a,b));
    filters.Add(new{kind,author,dated,unreadable=f.UnreadableDates,indices=f.Rows.Select(row=>rows.IndexOf(row))});
}
var items=new List<TicketObservedItem>();
void TaskRow(string status,string due,string planned="",string finished="")=>items.Add(new(){Kind="task",Identity=items.Count.ToString(),Title="Exercice",Status=status,Due=due,PlannedEnd=planned,CompletedAt=finished});
TaskRow("à faire","2026-12-05 12:00");TaskRow("Terminée","2026-12-05 12:00");TaskRow("En cours","illisible","2026-12-05 12:00");TaskRow("1","","2026-12-05 12:00");TaskRow("?","2026-12-05 12:00");TaskRow("1","2026-12-05 12:00","","2026-12-04 12:00");TaskRow("À faire","2026-12-28 12:00");
foreach(var st in new[]{"En attente","acceptée","inconnue","demandée","2","4"})items.Add(new(){Kind="validation",Identity=items.Count.ToString(),Status=st});
var insights=TicketInsightService.Analyze(new(){Ticket=detail.Ticket,ReadAt=at,ObservedItems=items},at);
var links=new[]{"document.send.php?docid=8&tickets_id=42","document.send.php?docid=8&tickets_id=12","computer.form.php?id=8","computer.form.php?id=9","computer.form.php?id=8&id=8","computer.form.php?id=8#note"}
.Select(path=>{var doc=path.StartsWith("document");var item=new TicketObservedItem{Kind=doc?"document":"relation",RelatedType=doc?"":"computer",Identity="8",Url="https://fixture.example/glpi/front/"+path};var allowed=true;try{TicketLinkPolicy.Validate(detail.Ticket,item);}catch(InvalidDataException){allowed=false;} return new{item,allowed};});
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{sections,queries,filters,items,tasks=insights.Tasks.Select(t=>new{t.Completed,t.Overdue}),pending=insights.Validations.Select(v=>v.Pending),links}));
