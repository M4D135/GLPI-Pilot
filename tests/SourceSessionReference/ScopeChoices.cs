using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class ScopeChoices
{
    internal static async Task Run(string path)
    {
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"noSource","browser","file","noAssignment","empty"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expected a disposable profile");
            var d=SessionFixture.Data();
            var app=f.App;
            app.Settings.PortalUrl="https://scope.invalid/support/front/ticket.php";
            var dashboard=app.Settings.Dashboard;
            dashboard.PersonalTechnician=mode=="noAssignment" ? "" : "Éva   Méril";
            string[] headers=["ID","Titre","Statut","Mandataire","Groupe","Catégorie"];
            string[][] rows=[
                ["42","Clavier","Nouveau","Zoé; Éva Méril","Nord; Sud","Matériel > Saisie"],
                ["43","Écran","En attente","alix","nord","Matériel > Affichage"],
                ["44","Poste","Résolu","Aucun","Non renseigné",""],
                ["45","Bureau","Nouveau","ÉVA  MÉRIL; alix","Centre","Logiciel"]
            ];
            var mappings=new Dictionary<string,string>{{"id","ID"},{"title","Titre"},{"status","Statut"},{"group","Groupe"},{"category","Catégorie"}};
            if(mode!="noAssignment")mappings["assignee"]="Mandataire";
            dashboard.ColumnMappings=mappings;
            d.Headers.Clear();d.Headers.AddRange(headers);
            d.Rows.Clear();if(mode!="empty")d.Rows.AddRange(rows);
            d.Provenance.SourceKind=mode=="file"?"file":"browser";
            d.Provenance.RequestedUrl=d.SourceUrl=mode=="file"?"":app.Settings.PortalUrl;
            app.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(app.Settings);
            if(mode!="noSource")app.LoadSessionFixture(d);
            var calls=new List<object>();
            foreach(var role in new[]{"tech","user","tech"})
            {
                app.UseOperatorFixture(role);
                string error="";
                JsonNode? result=null;
                try {result=JsonNode.Parse((await f.Call("workplace.scope",new{})).GetRawText());}
                catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                calls.Add(new{role,error,result,revision=app.Revision});
            }
            cases.Add(new{mode,headers=d.Headers,rows=d.Rows,mappings,dashboard.PersonalTechnician,
                settings=new{dashboard=new{dashboard.Business},app.Settings.Cities},calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,cases,PilotApplication.Json);
    }
}
