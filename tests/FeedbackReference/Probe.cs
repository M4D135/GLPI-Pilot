using System.Text.Json;
using GlpiPilot.Core;
var cases=new[]{"Déconnexion RÉSEAU ?", "deconnexion--reseau", "Wi-Fi 5 GHz", "VＰＮ lent", "oﬃce", "   Tableau\u200B   absent ", "Retour d’impression", "","---","Erreur 502 / serveur"}.Select(q=>{
    bool accepted=true;
    try{RelaisMemoryRules.Checked(new(){Kind=RelaisMemoryItem.Solution,Text=q,Target="T",Works=true,Installation="fixture"});}catch(RelaisMemoryRefusedException){accepted=false;}
    return new{q,fold=RelaisMemoryRules.Fold(q),accepted};
});
var items=new List<(string key,bool works)>();var steps=new List<object>();
foreach(var op in new[]{("T1","VPN lent",true),("T1","vpn lent !",true),("T1","VPN LENT",false),("T2","vpn lent",true),("T1","Plus de réseau",false),("T1","vpn lent",true)}){
    var item=RelaisMemoryRules.Checked(new(){Kind=RelaisMemoryItem.Solution,Text=op.Item2,Target=op.Item1,Works=op.Item3,Installation="fixture"});
    var k=item.Target+"\n"+RelaisMemoryRules.Fold(item.Text);
    int i=items.FindIndex(it=>it.key==k);
    var known=i>=0&&items[i].works==item.Works;
    if(i<0)items.Add((k,item.Works));else items[i]=(k,item.Works);
    steps.Add(new{target=item.Target,question=item.Text,works=item.Works,known,total=items.Count,positive=items.Count(it=>it.works)});
}
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{cases,steps},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
