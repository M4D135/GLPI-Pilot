using GlpiPilot.Core;
using System.Text.Json;
var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var samples=new List<object>();
try{
 foreach(var name in new[]{"correctif.zip","vide.zip","archive.zip.001","archive.ZIP.123","absent.zip"}){
    string path=Path.Combine(folder,name);
    if(name!="absent.zip")File.WriteAllBytes(path,name=="vide.zip"?Array.Empty<byte>():new byte[]{42});
    bool ok=true;
    try{UpdateService.EnsureUpdateArchive(path);}catch(InvalidDataException){ok=false;}
    samples.Add(new{name,ok});
 }
}finally{foreach(var p in Directory.EnumerateFiles(folder))File.Delete(p); Directory.Delete(folder);}
var policies=new List<object>();
foreach (var sign in new[]{true,false}){
 foreach (var value in new[]{"",new string('a',64),new string('a',63),new string('g',64)}){
  bool ok=true;
  try{new UpdatePolicy{RequireSignature=sign,TrustedPublisherSha256=value}.Validate();}catch(InvalidDataException){ok=false;}
  policies.Add(new{sign,value,ok});
 }
}
var labels=new[]{"Équipe et partage","Tickets GLPI","Réglages de l’assistant","Planning","Réglages de l’écran","Lieux et équipements"};
var questions=new[]{"où est l'équipe ?","RÉGLAGES DE L’ÉCRAN","Voir mes tickets","planning","réglages","x","lieux et équipements","matériel inconnu"};
var rank=questions.Select(question=>new{question,scores=labels.Select(label=>DashboardService.Normalize(question).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t=>t.Length>2).Count(t=>DashboardService.Normalize(label).Contains(t,StringComparison.Ordinal)))});
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{samples,policies,limit=UpdateService.MaximumArchiveBytes,labels,rank}));
