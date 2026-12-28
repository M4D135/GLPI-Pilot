// In an isolated build of the 6.3.1 reference, never on a real profile.
using GlpiPilot.Core;
using System.Text.Json;
var scratch = Directory.CreateTempSubdirectory("gp-rapport-");
try {
    var date=DateTimeOffset.Parse("2024-03-01T10:00:00+00:00");
    var a=new DashboardReportSection {Id="w-2",Title="Réseau <VPN> & équipe",Kind="metric",Scope="Relevé complet",Filters="Aucun", MetricValue="3",Unit="tickets"};
    var b=new DashboardReportSection {Id="w-1",Title=" \u200b=2+2",Kind="metric",Scope="Relevé complet",Filters="Aucun"};
    b.Notes.Add("Indisponible <test>\n\"détail\" · l’essai 🐈");
    var input=new DashboardMeetingReport("Pilotage & actions",date,date,
        new List<KeyValuePair<string,string>> {new("Relevé","2024-03-01"),new("Tableau","Pilotage & actions")},new[]{a,b});
    var t=ReportService.ToExport(input);
    var html=Path.Combine(scratch.FullName,"rapport.html");
    var csv=Path.Combine(scratch.FullName,"rapport.csv");
    ReportService.WriteHtml(input,html);ExportService.WriteCsv(t,csv);
    var proof=new { input, t.Headers, t.Rows, html=File.ReadAllBytes(html), csv=File.ReadAllBytes(csv) };
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(proof,TeamWorkspaceCodec.Json));
    Console.WriteLine("OK sélection • 2 blocs, ordre, contexte, note, HTML, CSV");
}finally{scratch.Delete(true);}
