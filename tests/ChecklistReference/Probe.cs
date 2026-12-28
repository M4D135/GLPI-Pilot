using System.Text.Json;
using GlpiPilot.Core;
var steps=new List<object>();
var doc=new WorkplaceDocument();
void Step(string name,string[]? items){
    var candidate=doc.Copy();bool accepted=false;
    try{
        if(name.Length>100)throw new InvalidDataException();
        if(items==null)candidate.ChecklistTemplates.Remove(name);
        else{
            if(name.Trim().Length==0)throw new InvalidDataException();
            candidate.ChecklistTemplates[name.Trim()]=items.ToList();
        }
        doc=WorkplaceStore.Validate(candidate);accepted=true;
    }catch(InvalidDataException){}
    steps.Add(new{name,items,accepted,count=doc.ChecklistTemplates.Count,current=doc.ChecklistTemplates.GetValueOrDefault(name.Trim())});
}
var initial=doc.ChecklistTemplates;
Step(" Essai ",["  Lire ","","  ","Contrôler","Lire"]);
Step("Essai",["Corrigé"]);
Step("essai",["Autre"]);
Step("Essai",["Interdit\tici"]);
Step("Essai",[new string('x',500)]);
Step("Essai",[new string('x',501)]);
Step("Test",Enumerable.Repeat("x",40).ToArray());
Step("Test",Enumerable.Repeat("x",41).ToArray());
Step("",["x"]);
Step("Essai",null);Step("Essai",null);
Step("Intervention",null);
for(int i=0;i<28;i++)Step("Test "+i,["Vérifier"]);
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{initial,steps},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
