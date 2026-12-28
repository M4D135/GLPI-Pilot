using System.Text;
using System.Text.Json;
using GlpiPilot.Core;
var dir=Path.Combine(Path.GetTempPath(),"glpi-reference-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var ct=CancellationToken.None;
    var cases=new List<object>();
    void TextCase(string file,byte[] body){
        RelaisDocumentExtracted? result=null;
        try{result=RelaisDocumentTextReader.Extract(body,file,ct);}catch(InvalidDataException){}
        cases.Add(new{file,body,format=result?.Format,warnings=result?.Warnings.Count,parts=result?.Passages.Select(p=>new[]{p.Location,p.Text})});
    }
    void Sample(string s)=>TextCase("annexe.TXT",Encoding.UTF8.GetBytes(s));
    TextCase("test.markdown",Encoding.UTF8.GetBytes("\uFEFF# Guides\r\nAccès distant\n\nDépannage\rRéseau"));
    TextCase("sud.md",new byte[]{0x80,32,0xc9,116,233});
    TextCase("source.txt",Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Reconnaissance décalée 📄")).ToArray());
    TextCase("source.txt",Encoding.UTF32.GetPreamble().Concat(Encoding.UTF32.GetBytes("Déconnexion")).ToArray());
    Sample(new string('a',899)+"😀 suite");
    Sample(new string('a',452)+" "+new string('b',699)+"\n\n  fin  ");
    Sample("\n\n Un \r\nDeux\n  \nTrois\n\n");
    Sample("");Sample(" \r\n\t");Sample("texte\0à rejeter");
    var store=new RelaisDocumentStore(Path.Combine(dir,"documents.sqlite"));
    async Task<RelaisDocumentImportResult> Add(string name,string text){
        var path=Path.Combine(dir,name);File.WriteAllText(path,text);
        return await store.ImportAsync(path,ct);
    }
    var a=await Add("Procédure.txt","Ancienmodem branchement.\n\nRedémarrer le boîtier.");
    var b=await Add("Mise à jour.md","Nouveaurouteur branchement.\n\nRedémarrer le boîtier.");
    var dup=await Add("doublon.txt","Ancienmodem branchement.\n\nRedémarrer le boîtier.");
    var stages=new List<object>();
    async Task Save(){
        var items=await store.ListAsync(ct);
        var hits=new List<object>();
        foreach(var q in new[]{"ancienmodem","nouveaurouteur","boitier","introuvable"})
        {
            var results=await new RelaisDocumentRecall(store,()=>true).SearchAsync(q,null,ct);
            hits.Add(new{q,names=results.Select(r=>r.Source.Name).Order(StringComparer.Ordinal)});
        }
        stages.Add(new{items=items.OrderBy(x=>x.Name,StringComparer.Ordinal).Select(i=>new{i.Name,i.Format,i.ContentHash,i.Enabled,i.Provenance,successor=i.SupersededBy==b.Item.Id?"B":"",i.PassageCount}),hits});
    }
    await Save();
    await store.DescribeAsync(b.Item.Id,"Procédure officielle","Accueil","V2","2026-12-27",ct);
    await store.EnabledAsync(b.Item.Id,false,ct);await Save();
    await store.ReplaceAsync(a.Item.Id,b.Item.Id,ct);await Save();
    bool refused=false;
    try{await store.ReplaceAsync(a.Item.Id,b.Item.Id,ct);}catch(InvalidDataException){refused=true;}
    await store.EnabledAsync(a.Item.Id,true,ct);await Save();
    bool removed=await store.RemoveAsync(a.Item.Id,ct);
    bool repeated=await store.RemoveAsync(a.Item.Id,ct);await Save();
    File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{cases,stages,dup.AlreadyKnown,refused,removed,repeated},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
}
finally{Directory.Delete(dir,true);}
