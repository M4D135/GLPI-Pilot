using System.Text.Json;
using GlpiPilot.Core;

// No navigation. The same isolated 6.4 application handles row identity,
// column inference, search, acknowledgement and selection across reloads.
internal static class History {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var cases=new List<object>();
        var headers=new[]{"ID","Titre","Statut","Date","Quantité","Référence"};
        var data=new[]{
            new[]{"0042","Écran","En attente","30/12/2026","12,25","9.5.13"},
            new[]{"75","Bobine","Résolu","31/01/2026","1 222","PC"},
            new[]{"1 200","Autre","En cours","2026-03-20","0",""},
        };
        var requested=new[]{"42","0042","1200","75","999","3"};
        const string home="https://session-glpi.test/glpi";
        async Task Source(string deployment, string[] cols, string[][] input,string scope="abc"){
            var d=SessionFixture.Data();
            d.Headers=cols.ToList(); d.Rows=input.ToList();
            d.Provenance.RequestedUrl=d.SourceUrl=deployment+"/front/ticket.php";
            d.Provenance.ScopeFingerprint=scope;
            d.Provenance.SourceKind="browser";
            f.App.LoadSessionFixture(d);
            var revision=f.App.Revision;
            var calls=new List<object>();
            async Task Call(string op, object args){
                object? result=null;
                var error="";
                try{
                    var value=await f.Call("records."+op,args);
                    result=op=="list" ? new {
                        types=value.GetProperty("columnTypes"),
                        found=value.GetProperty("numberRows"),
                        keys=value.GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("key").GetString()).ToArray(),
                        indices=value.GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("index").GetInt32()).ToArray()
                    } : value;
                }catch(Exception e) when (e is InvalidDataException or InvalidOperationException){error=e.Message;}
                if(f.App.Revision!=revision)throw new InvalidDataException("Grid changed source revision");
                calls.Add(new{op,args,result,error});
            }
            await Call("schema",new{});
            await Call("schema",new{accept=true,revision=revision-1});
            await Call("basket",new{});
            await Call("list",new{numbers=requested});
            if(cases.Count==0){
                await Call("basket",new{revision=revision-1,rows=new[]{0}});
                await Call("basket",new{revision,rows=new[]{-1,2,0,2,150}});
            }
            if(cases.Count==2){
                await Call("basket",new{revision,rows=new[]{0,1,2}});
                await Call("schema",new{accept=true,revision});
            }
            await Call("list",new{basketOnly=true,numbers=requested});
            if(cases.Count==5){
                await Call("basket",new{clear=true});
                await Call("basket",new{});
            }
            cases.Add(new{deployment,scope,cols,input,revision,calls});
        }
        await Source(home,headers,data);
        await Source(home,headers,[data[1],data[0],data[2]]);
        var renamed=headers.ToArray();renamed[3]="Date de clôture";renamed[5]="Référence matériel";
        await Source(home,renamed,[data[0],data[0],data[1],new[]{"Ticket #3","Trois","Clos","Non précisé","inconnu","v3"}]);
        await Source(home,renamed,[data[1],data[0]]);
        await Source(home+"-deux",headers,data);
        await Source(home,headers,data,"xyz");
        var changes=new List<object>();
        foreach(var pair in new (string[] before,string[] after)[]{
            (["ID","Date","Titre"],["ID","Titre","Date"]),
            (["ID","Nom","Nom"],["ID","Nom","Nom complet","Lieu"]),
            (["A","B","C"],["A","C"]),
            (["Échéance cible","Date de clôture"],["Echeance cible","Date de résolution","Date de clôture GLPI"]),
            (["ID"],["ID"])
        })changes.Add(new{pair.before,pair.after,change=SourceSchemaStore.Compare(pair.before,pair.after)});
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new {cases,changes},
            new JsonSerializerOptions{WriteIndented=true,NewLine="\n",PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
    }
}
