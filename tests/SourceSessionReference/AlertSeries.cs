using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Isolated calculation using just the synthetic table. No app, profile,
// clock, browser, event source, notification or connection is opened.
internal static class AlertSeries
{
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        DateTimeOffset clock=new(2026,1,18,12,30,0,TimeSpan.FromHours(1));
        string[] fields=["id","status","reportedAge","reportedGroupCount","reportedAuthorCount","priority","assignee","created","updated","due","group"];
        var source=SessionFixture.Data();
        source.Provenance.RunId=new string('a',32);
        source.Headers=fields.Select(k=>"Col "+k).ToList();
        source.Rows=[
            ["alias"," libre ","12,5","1","8","haut","Personne A","ouverture","2026-01-08","hier","Equipe A"],
            ["62","Suspendu","1 234,50","2.5","2","4","","","2026-01-18 07:30","2026-01-16","A;B"],
            ["61","Clos","-1","-3","1,5","1","Indéfini","","","",""],
            ["64","En cours (planifié)","0","2 147 483 647","3","4","A;A","","","2026-01-17",""],
            ["65","Nouveau","INDISPONIBLE","2 147 483 648","1e3","6","A | B","","","","G"],
            ["66","Inconnu",".5","2e0","-0.1","","","","","","G"],
            ["67","Inconnu","2.0e2","0","0","","","","","","G"],
            ["68","Résolu","1e309","abs","1 2","","","","","","G"]];
        source.ExpectedTotal=source.Rows.Count;
        var dashboard=new DashboardSettings{
            ColumnMappings=fields.ToDictionary(k=>k,k=>"Col "+k),
            ValueDictionaries=new(){
                ["id"]=new(){["ALIAS"]="61"},
                ["status"]=new(){["Libre"]="Nouveau",["suspendu"]="En attente"},
                ["priority"]=new(){["HAUT"]="Haute"},
                ["assignee"]=new(){["indéfini"]="Aucun"},
                ["created"]=new(){["OUVERTURE"]="2025-11-24"},
                ["due"]=new(){["Hier"]="2026-01-17"},
                ["reportedAge"]=new(){["indisponible"]="7"}
            }
        };
        var results=new List<object>();
        foreach(var culture in new[]{"fr-FR","invariant","de-DE"})
        {
            dashboard.NumberCulture=culture;
            var snapshot=DashboardService.Calculate(source,dashboard,referenceTime:clock);
            var metrics=snapshot.Metrics.Select(m=>new{m.Key,m.Label,m.Value,m.Unit,sample=m.Sample??snapshot.RowCount,m.Rows}).ToArray();
            if(metrics.Length!=109||metrics.Where(m=>m.Key.StartsWith("source-",StringComparison.Ordinal)).Count(m=>m.Value!=null)!=12)
                throw new InvalidDataException("Incomplete reported data");
            results.Add(new{culture,metrics});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{clock,source.Headers,source.Rows,dashboard.ColumnMappings,dashboard.ValueDictionaries,results},PilotApplication.Json);
    }
}
