using System.Text.Json;
using System.Security.Cryptography;
using GlpiPilot.Core;
var starter=RelaisBench.StarterQuestions;
var json=new JsonSerializerOptions{WriteIndented=true,NewLine="\n"};
var choices=new List<object>();
void Try(string questions){
    var file="{\"format\":\"glpi-aipilot-banc-questions/1\",\"questions\":"+questions+"}";
    bool ok;
    try{RelaisBench.ParseQuestions(file);ok=true;}catch(InvalidDataException){ok=false;}
    choices.Add(new{file,ok});
}
Try("[]");
Try("[{\"id\":\"a\",\"question\":\"A\"},{\"id\":\"a\",\"question\":\"B\"}]");
foreach(var suffix in new[]{"","\"categorie\":\"x\"","\"attendu\":{\"outil\":\"read\"}","\"attendu\":{\"outil\":\"X\"}","\"enchaine\":true","\"confidentiel\":3","\"autre\":true","\"attendu\":{\"dureeMaxSecondes\":0}","\"attendu\":{\"dureeMaxSecondes\":3600}","\"attendu\":{\"citationsExactes\":true}","\"attendu\":{\"ticketsCites\":[\"31\"],\"citationsExactes\":true}","\"attendu\":{\"sourcesMin\":201}","\"attendu\":{\"motsInterdits\":[]}","\"lectureGlpi\":\"interdite\"","\"lectureGlpi\":\"inconnue\"","\"attendu\":{\"filtres\":{\"group\":42}}","\"attendu\":{\"filtres\":{\"code\":1}}"})Try("[{\"id\":\"exemple\",\"question\":\"Essai\""+(suffix.Length>0?",":"")+suffix+"}]");
var template=System.Text.Encoding.UTF8.GetBytes(starter+Environment.NewLine);
var total=RelaisBench.ParseQuestions(starter).Count;
var sha=Convert.ToHexString(SHA256.HashData(template)).ToLowerInvariant();
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{choices,total,sha},json));
