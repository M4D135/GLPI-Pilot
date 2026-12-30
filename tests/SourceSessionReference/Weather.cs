using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Compare the two public readers and actual settings changes. No real site,
// person, browser or user settings participate in this session.
internal static class Weather {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        var scenarios=new List<object>();
        foreach(var mode in new[]{"empty","observed","legacy"}){
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            d.Headers.AddRange(["Attribué à - Groupe","Catégorie"]);
            d.Rows.Clear();
            d.Rows.AddRange([
                ["42","Clavier","Nouveau","","","Nord; Sud","Matériel > Saisie"],
                ["43","Écran","En attente","","","nord","Matériel > Affichage"],
                ["44","Poste","Résolu","","","Aucun","Non renseigné"],
                ["45","Bureau","Nouveau","","","Centre","Logiciel"]
            ]);
            if(mode!="empty") f.App.LoadSessionFixture(d);
            var s=f.App.Settings;
            if(mode=="legacy"){
                var board=new DashboardBoardSettings{Id="legacy",Name="Carte météo",FreshnessWarningHours=19};
                board.Widgets.Add(new(){Id="stock",Kind="metric",SourceKey="active",Title="Tous",Presentation="weather-volume",WarningValue=0});
                board.Widgets.Add(new(){Id="group",Kind="metric",SourceKey="active",Title="Secteur",Hidden=true,Presentation="weather-volume",
                   Filters=[new(){Kind="matrix-row",SourceKey="group-status",Values=["Nord","Sud"]}]});
                board.Widgets.Add(new(){Id="info",Kind="note",SourceKey="",Note="Texte hérité"});
                s.Dashboard.Layout=new(){ActiveBoardId="legacy",Boards=[board]};
            }
            var options=PilotApplication.Json;
            var settings=JsonSerializer.SerializeToNode(new {dashboard=new { s.Dashboard.Business, layout=mode=="legacy"?s.Dashboard.Layout:null },s.Cities},options);
            var events=new List<object>();
            string fingerprint="";
            JsonNode? original=null;
            async Task Step(string action,string kind=""){
                var rev=f.App.Revision;
                var args=new JsonObject();
                if(action=="settings.save"){
                    var business=original!.DeepClone();
                    var rules=business["weatherRules"]!.AsArray();
                    business["notes"]="Réunion & astreinte";
                    business["freshnessWarningHours"]=24;
                    rules[0]!["orangeAbove"]=0;
                    rules[0]!["redAbove"]=null;
                    if(kind=="duplicate")rules.Add(rules[0]!.DeepClone());
                    if(kind=="invalid")business["siteInterventionThreshold"]=0;
                    args["business"]=business;
                    args["baseFingerprint"]=kind=="stale"?"bad":fingerprint;
                }
                if(action=="reset")args["businessView"]=kind;
                string error="";
                JsonNode? answer=null;
                f.Events.Clear();
                try{
                    answer=JsonNode.Parse((await f.Call("dashboard.business."+action,args)).GetRawText());
                    if(action=="settings.get"||action=="bootstrap"){
                        fingerprint=answer!["fingerprint"]!.GetValue<string>();
                        original=answer["business"]!.DeepClone();
                    }
                    if(action=="settings.save"&&!answer!.AsObject().Remove("settings"))throw new Exception("No settings");
                }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                events.Add(new{action,kind,rev,args,error,answer,delta=f.App.Revision-rev,changes=f.Events.Select(x=>x.Name).ToArray()});
            }
            await Step("bootstrap");
            await Step("settings.get");
            await Step("settings.save","stale");
            await Step("settings.save","invalid");
            await Step("settings.save","duplicate");
            await Step("settings.save");
            await Step("settings.save","replay");
            await Step("bootstrap");
            await Step("settings.get");
            await Step("reset","");
            await Step("reset","unknown");
            await Step("reset","weather");
            scenarios.Add(new{mode,settings,headers=d.Headers,rows=d.Rows,events});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(scenarios));
    }
}
