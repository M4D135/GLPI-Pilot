using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

// No network, accounts or real exports. Compare every field including labels,
// elapsed revision, order and the full count beyond the retained detail limit.
internal static class Quality {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"none","legacy","file","partial","sample","empty","mapped","limit"}){
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            d.ExtractedAt=d.ExtractedAt.ToOffset(TimeSpan.FromHours(2));
            d.Headers.AddRange(new[]{"Créé le","Dernière modification","Échéance","Résolu le","Clos le","Détail"});
            d.Rows=new(){
                new[]{"00042","Ticket","Nouveau","99","Alternative","22/10/2026 10:30","2026-10-22T08:29Z","2026-10-21","2026-10-21","2026-10-20","A"},
                new[]{"42","Ticket","Ouvert","x","Alternative","2026-10-22T09:05:01Z","","","","","a"},
                new[]{"1 001","  ","Attribué","","","2026-10-22T09:05:00Z","","","","",new string('é',99)+"👋!"},
                new[]{"x","X","En attente","99","Alternative","31/02/2026","","?","","",""},
                new[]{"", "B", "Erreur", "100", "", "", "", "", "", "", ""}
            };
            d.Rows.Add(d.Rows[0].ToArray());
            if(mode=="limit"){
                d.Rows=Enumerable.Range(0,10011).Select(i=>new[]{"#"+i,"T","Nouveau","1","B","","","","","",""}).ToList();
            }
            if(mode=="empty")d.Rows.Clear();
            if(mode=="file"){
                d.Provenance.SourceKind="file";d.Complete=false;
                d.Quality=new(){SourceRows=d.Rows.Count,RowCountVerified=true,AllPagesRequested=false};
            }
            if(mode is "partial" or "sample" or "mapped"){
                d.ExpectedTotal=d.Rows.Count+(mode=="partial"?2:0);
                d.Quality=new(){SourceRows=d.Rows.Count,ExpectedRows=d.ExpectedTotal,AllPagesRequested=true,
                    RowCountVerified=mode!="partial",FinalTotalVerified=true,ScopeStable=true,
                    InitialSample=new(){RepresentationVerified=true},
                    FinalSample=new(){RepresentationVerified=mode=="sample"}};
            }
            if(mode!="none") f.App.LoadSessionFixture(d);
            var settings=mode=="mapped"?SessionFixture.MappingB():SessionFixture.MappingA();
            if(mode=="mapped"){
                foreach(var (role,header) in new[]{("created","Créé le"),("updated","Dernière modification"),("due","Échéance"),("resolved","Résolu le"),("closed","Clos le")})
                    settings.ColumnMappings[role]=header;
                settings.ValueDictionaries["status"]=new(){["Ouvert"]="Nouveau"};
                settings.NumberCulture="en-US";
                await f.Call("mapping.save",new{revision=f.App.Revision,settings});
            }
            var before=f.App.Revision;
            f.Events.Clear();
            object? response=null;
            string error="";
            try{
                var result=await f.Call("records.quality",new{revision=before-1});
                if(mode=="limit"){
                    var issues=result.GetProperty("issues");
                    response=new{count=result.GetProperty("issueCount"),retained=issues.GetArrayLength(),last=issues[9999],
                        column=result.GetProperty("columns")[0],summary=result.GetProperty("summary")};
                }else response=result;
            }catch(InvalidOperationException e){error=e.Message;}
            var rows=mode=="limit"?null:d.Rows;
            cases.Add(new{mode,headers=d.Headers,rows,stamp=d.ExtractedAt,expected=d.ExpectedTotal,complete=d.Complete,quality=d.Quality,
                mappings=settings.ColumnMappings,response,error,delta=f.App.Revision-before,
                events=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray()});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
