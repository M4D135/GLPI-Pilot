using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
var events=new List<string>();
void Emit(object data)=>events.Add(JsonSerializer.Serialize(data));
Emit(new{type="debut",format=RelaisJournalReview.JournalFormat,nom="Ne pas exporter",debut="2026-10-26T08:00:00Z"});
int n=0;
foreach(var s in new[]{" VPN lent ","Mot de passe oublié","Impression impossible","Écran noir"})Emit(new{type="question",n=++n,question=s,reponse=new{mode="fiche"}});
var results=new List<object>();
void Measure(){
    var review=RelaisJournalReview.Read(events);
    var report=RelaisJournalReview.Report(review,texts:false);
    var all=report["totaux"]!;
    var replay=RelaisJournalReview.Questions(review);
    var parsed=RelaisBench.ParseQuestions(replay);
    results.Add(new{report= new{questions=all["questions"],jugees=all["jugees"],bonnes=all["bonnes"],incompletes=all["incompletes"],fausses=all["fausses"],textesInclus=report["textesInclus"],complet=report["complet"]},replay=JsonNode.Parse(replay)});
}
Measure();
Emit(new{type="avis",n=1,avis="fausse",attendu="42"});
Emit(new{type="avis",n=2,avis="bonne",attendu=""});
Emit(new{type="avis",n=3,avis="incomplete",attendu="75"});
Measure();
Emit(new{type="avis",n=1,avis="bonne",attendu="88"});
Emit(new{type="fin",fin="2026-10-26T08:03:00Z"});
Measure();
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(results,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
