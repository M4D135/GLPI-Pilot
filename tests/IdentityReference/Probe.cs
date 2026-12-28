using System.Text.Json;
using GlpiPilot.Core;
var labels=new[]{" Éloïse   Dupré ","E\u0301loïse Dupré","Éloïse Dupré ; ELOISE DUPRE","A <br/> B","A | B","Nord-Sud","Nord Sud","Jean D.","aucune","0","N/A","","Julie & Louis","Opérateur  A;Opérateur B;opérateur a","Léa\r\nPierre","Groupe : Site Est","L'Atelier","L’Atelier"};
var queries=new[]{"eloise","dupré","nord-","atelier","é","opérateur"," E ","jean d."};
var samples=labels.Select(label=>new{
    label,key=TechnicianDashboardService.IdentityKey(label),
    values=TechnicianDashboardService.SplitTechnicians(label).Select(name=>new[]{TechnicianDashboardService.IdentityKey(name),name}),
    matches=queries.Select(q=>TicketReadingService.Contains(label,q.Trim()))
});
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{queries,samples}));
