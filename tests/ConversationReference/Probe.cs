using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Assistant;
var chat = new[] {
    ("  Assistance  "," A\r\nB ","Règle\tlocale"),
    (" Réseau ","",""),("   ","",""),("Équipe","a\u0001b",""),
    (new string('A',80),"",""),(new string('A',81),"",""),
    ("Support","","Essai\rSuivant"),
}.Select(p=>{
    var config=RelaisChatPolicy.Default with { Technical=new(p.Item1,p.Item2,p.Item3) };
    RelaisChatSnapshot? active=null;
    try{active=RelaisChatPolicy.Snapshot(config,"technical");}catch(InvalidDataException){}
    return new{name=p.Item1,context=p.Item2,rules=p.Item3,valid=active!=null,expected=active==null?null:new{active.Name,active.Context,active.Rules}};
});
var corrections=new[]{" liaison   locale ","réseau","",new string('a',81),"infrastructure informatique"}.Select(meaning=>{
    RelaisMemoryItem? result=null;
    try{
       var original=RelaisMemoryRules.Checked(new(){Kind=RelaisMemoryItem.Vocabulary,Installation="site",Term="Réseau",Meaning="liaison filaire"});
       result=RelaisMemoryRules.Checked(original with {Meaning=meaning});
    }catch(Exception e)when(e is InvalidDataException or RelaisMemoryRefusedException or ArgumentException){}
    return new{meaning,display=result?.Text};
});
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{chat,corrections},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
