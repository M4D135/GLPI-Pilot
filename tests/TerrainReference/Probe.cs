using GlpiPilot.Core;
using System.Text.Json;
const string city="11111111111111111111111111111111",site="22222222222222222222222222222222",building="33333333333333333333333333333333";
var state=new CitySettings();
var cases=new List<object>();
void Step(string input)
{
    var lines=input.Split('\n').Select(x=>x.Split(';')).ToArray();
    var csv=new ExtractionResult{Headers=lines[0].ToList(),Rows=lines.Skip(1).ToList()};
    var before=JsonSerializer.Serialize(state);
    CityReferencePreview? result=null;
    try{result=CityReferenceService.Preview(csv,state);}
    catch(InvalidDataException){}
    if (before!=JsonSerializer.Serialize(state)) throw new Exception("État modifié");
    if(result!=null)state=result.Settings;
    var export=CityReferenceService.Export(state);
    cases.Add(new{input,changes=result?.Changes.Select(c=>new[]{c.Kind,c.Type,c.Id,c.Name}),headers=export.Headers,rows=export.Rows});
}
Step($"Type;Id;Nom;VilleId;SiteId;Alias;Latitude;Longitude\nBâtiment;{building};Annexe;;Atelier;Bloc B;;\nSite;{site};Atelier;Cité;;Magasin;48,25;'-2,2\nVille;{city};Cité;;;Commune;48;2");
Step($"Type;Id;Nom;Alias;Region;Territoire;CodePostal\nVille;{city};Cité;Commune | Centre;Est;France / Est;01234");
Step($"Type;Id;Nom;Alias;Region;Fusion\nVille;{city};Autre;centre|Nord;Ouest;Compléter");
Step($"Type;Id;Nom;Alias;Region;Fusion\nVille;{city};Autre;Nord;Ouest;Compléter");
Step($"Type;Id;Nom;Adresse;Contact;Materiel;Latitude;Longitude;Fusion\nSite;{site};Divers;Rue A;Accueil;PC;45;5;Compléter");
Step($"Type;Id;Nom;Adresse;Contact;Materiel;Latitude;Longitude;Fusion\nSite;{site};Divers;Rue B;Bureau;Poste;48,25;-2,2;Compléter");
Step($"Type;Id;Nom;SiteId;Etage\nBâtiment;{building};Annexe;{site};1");
Step("Type;Nom;Adresse\nSite;Atelier;Rue Z");
Step($"Type;Id;Nom;VilleId\nSite;{site};Atelier;");
Step($"Type;Id;Nom;VilleId\nSite;{site};Atelier;{city}");
Step($"Type;Id;Nom;VilleId\nSite;{site};Atelier;Ville absente");
Step($"Type;Id;Nom;SiteId\nBâtiment;{building};Salle;Introuvable");
Step($"Type;Id;Nom;Latitude;Longitude\nVille;{city};Cité;91;0");
Step($"Type;Id;Nom;Latitude;Longitude;Fusion\nVille;{city};Cité;35;;Compléter");
Step("Type;Nom;Fusion\nVille;Cité;Effacer");
Step("Type;Nom;Nom\nVille;Cité;Ville");
Step("Type;Nom\nVille;Cité\nVille;Cité");
Step("Nom;Id\nTest;00000000000000000000000000000000");
Step("Type;Nom;Contact\nSite;Atelier");
Step($"Type;Nom;Id;Exclusions\nVille;Cité Nord;44444444444444444444444444444444;Conférence\nSite;Maison;55555555555555555555555555555555;");
state=CityDetectionReview.Promote(state,city,"Entrepôt","Informatique");
state.Cities.Single(c=>c.Id==city).Rules[0].Id="66666666666666666666666666666666";
var detection=new[]{"", "Citée", "CITE / panne", "Cité nord", "Cité Nord conférence", "Cité et Cité Nord", "Annexe", "Bloc B", "Magasin", "Maison", "Maison / Cité", "Maison atelier", "Atelier Cité Nord", "Entrepôt", "Informatique entrepôt", "autre"}.Select(title=>{
    var m=CityDetectionService.ExplainTitle(title,state);
    return new{title,expected=new[]{m.State.ToString(),m.CityId??"",m.SiteId??"",m.BuildingId??""}};
});
var promoted=CityReferenceService.Export(state).Rows;
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{cases,detection,promoted},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
