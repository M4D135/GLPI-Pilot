using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class IndicatorCatalog {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        var cases=new List<object>();
        foreach(var mode in new[]{"basic","rich","noStatus","unreadable","partial","empty"}){
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            if(mode is "rich" or "unreadable" or "partial"){
                d.Headers.AddRange(["Attribué à - Groupe","Catégorie","Priorité","Type","Date d'ouverture","Dernière modification","Date de résolution","Date de clôture","Échéance","Attribué à - Technicien","Auteur du suivi","Auteur de la tâche","Lieu"]);
                d.Rows.Clear();
                d.Rows.AddRange([
                    ["42","Clavier","Nouveau","","","Nord; Sud","Matériel > Saisie","Haute","Incident","2026-10-01","2026-10-13","","","2026-10-20","A Test","B Test","","Ouest"],
                    ["43","Écran","En attente","","","Nord","Matériel > Affichage","Moyenne","Demande","2026-10-10","2026-10-16","","","2026-10-25","B Test","","A Test","Est"],
                    ["44","Poste","Résolu","","","Centre","","Haute","Incident","2026-10-16","2026-10-20","2026-10-20","","","","","","Centre"],
                    ["45","Installation","Clos","","","","Service","Basse","Demande","2026-10-03","2026-10-18","2026-10-15","2026-10-18","","","","",""]
                ]);
                if(mode=="unreadable"){
                    foreach(var row in d.Rows){row[2]="à trier";row[9]="faux";row[10]="";row[13]="faux";}
                }
                if(mode=="partial"){d.Rows[0][9]="";d.Rows[1][10]="";d.Rows[0][13]="format inconnu";}
            }
            if(mode=="empty")d.Rows.Clear();
            if(mode=="noStatus")d.Headers[2]="Autre";
            f.App.LoadSessionFixture(d);
            var board=new DashboardBoardSettings{Id="board",Name="Indicateurs"};
            board.Widgets.Add(new(){Id="open",Kind="metric",SourceKey="total",ShowMiniHistory=false});
            var layout=new DashboardLayoutSettings{ActiveBoardId="board",Boards=[board]};
            await f.Call("dashboard.layout.save",new{layout});
            var calls=new List<object>();
            var revision=f.App.Revision;
            string runId="";
            async Task Read(string fault){
                string error="";
                JsonNode? answer=null;
                try{
                    answer=JsonNode.Parse((await f.Call("dashboard.catalog",new{revision=revision-(fault=="revision"?1:0),runId=fault=="run"?"absent":runId})).GetRawText());
                }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                calls.Add(new{fault,answer,error,delta=f.App.Revision-revision});
            }
            await Read("before");
            var run=await f.Call("dashboard.get",new{boardId="board"});
            runId=run.GetProperty("runId").GetString()!;
            await Read("revision");
            await Read("run");
            await Read("");
            if(mode=="rich"){
                var scoped=await f.Call("dashboard.get",new{boardId="board",crossFilters=new[]{new{kind="metric",sourceKey="active"}}});
                runId=scoped.GetProperty("runId").GetString()!;
                await Read("filtered");
            }
            cases.Add(new{mode,headers=d.Headers,rows=d.Rows,initial=run.GetProperty("catalog"),calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases));
    }
}
