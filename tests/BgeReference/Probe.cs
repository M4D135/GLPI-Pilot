// Native inference with the pinned CPU engine. No server, personal data or GLPI session.
using GlpiPilot.Core;
using System.Text.Json;
using System.Security.Cryptography;
var bin=Environment.GetEnvironmentVariable("GLPI_BGE_BIN")!;
var dir=Environment.GetEnvironmentVariable("GLPI_BGE_WEIGHTS")!;
var manifest=File.ReadAllLines("build-tools/relais/runtime.sha256").Select(l=>l.Split("  ")).ToDictionary(a=>a[1],a=>a[0]);
void Verify(string f,string hash){
 using var stream=File.OpenRead(f);
 if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
}
foreach(var f in Directory.GetFiles(bin)) if(new[]{".dll",".exe"}.Contains(Path.GetExtension(f).ToLowerInvariant())) Verify(f,manifest["bin/"+Path.GetFileName(f)]);
string bge=Path.Combine(dir,"bge-m3-q4_k_m.gguf"),rank=Path.Combine(dir,"bge-reranker-v2-m3-q8_0.gguf");
Verify(bge,"6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06");
Verify(rank,"a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3");
using var engine=new RelaisLlamaNative(bin);
string question="Papier bloqué dans l’imprimante";
string[] passages=["Retrait de la feuille coincée dans le bac de l’imprimante.","Ajout d’une salle à un calendrier."];
var first=engine.Generate(new(bge,"","",null,null,null,0,2,2,0,0,Texts:[question,..passages]),_=>{},_=>{},default);
var second=engine.Generate(new(rank,"","",null,null,null,0,2,2,0,0,Question:question,Passages:passages),_=>{},_=>{},default);
if(first.Status!="ok"||second.Status!="ok"||first.Output.Length!=3072||second.Output.Length!=8)throw new InvalidDataException(first.Status+" / "+second.Status);
var result=new {question,passages,vectors=first.Output.Chunk(1024).Select(b=>Convert.ToBase64String(b)),scores=new[]{BitConverter.ToSingle(second.Output,0),BitConverter.ToSingle(second.Output,4)},sizes=RelaisLlamaNative.Sizes};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
