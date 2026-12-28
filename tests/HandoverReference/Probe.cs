using System.Text.Json;
using GlpiPilot.Core;
var tickets=new[]{
    new PersonalTicket{Id="42",Title="Réseau",Url="https://glpi.example/front/ticket.form.php?id=42"},
    new PersonalTicket{Id="43",Title="Matériel",Url="https://glpi.example/front/ticket.form.php?id=43",Notes="Intervention le matin\r\nTester sur place",FollowupDraft="Exclure ce brouillon"},
    new PersonalTicket{Id="44",Title="Prêt",Url="https://glpi.example/front/ticket.form.php?id=44",ReminderAt=new DateTime(2026,10,26,10,30,0,DateTimeKind.Local)}
};
var rows=tickets.Select(t=>new{t.Id,t.Title,t.Url,t.Notes,t.FollowupDraft,expected=TicketReadingService.Handover(t)});
var samples=new[]{"", "  \t\r\n ", " Ligne 1\r\nLigne 2\tfin ", "Non\u0001admis", "Essai\rseul", "Équipe 😀"};
var drafts=Enumerable.Range(0,samples.Length+4).Select(i=>{
    var text=i<samples.Length?samples[i]:i switch{6=>new string('x',20000),7=>new string('x',20001),8=>string.Concat(Enumerable.Repeat("😀",10000)),_=>string.Concat(Enumerable.Repeat("😀",10001))};
    var p=tickets[0].Copy();
    p.Key=WorkplaceStore.TicketKey(new(p.Id,p.Url));p.FollowupDraft=text;
    bool accepted=false;string? output=null;
    try{output=WorkplaceStore.Validate(new(){Tickets=[p]}).Tickets.Single().FollowupDraft;accepted=true;}catch(InvalidDataException){}
    return new{i,accepted,size=output?.Length,content=i<samples.Length?output:null};
}).ToList();
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{rows,samples,drafts},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
