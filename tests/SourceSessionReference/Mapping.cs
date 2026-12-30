using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// Invoke the published application, including changes to the active profile.
// A new fixture per source keeps an unavailable or local source isolated.
internal static class Mapping {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var cases=new List<object>();
        foreach(var source in new[]{"none","file","browser","other","unknown","scope"}) {
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            d.Provenance.SourceKind=source=="file"?"file":"browser";
            d.Headers.AddRange(new[]{"Créé le","Intervenants","Note"});
            d.Rows=Enumerable.Range(0,7).Select(i=>new[]{(42+i).ToString(),"Observation","Nouveau","84","Alternative",i==1?"inconnue":"2026-03-19T23:10:00Z","A;B|C","4,5"}).ToList();
            d.ExtractedAt=d.ExtractedAt.ToOffset(TimeSpan.FromHours(2));
            if(source=="other") d.Provenance.RequestedUrl="https://other.invalid/glpi/front/ticket.php";
            if(source=="unknown") d.Provenance.SearchVerified=false;
            if(source=="scope") d.Provenance.ScopeVerified=false;
            if(source!="none") f.App.LoadSessionFixture(d);
            var initial=f.App.Revision;
            var calls=new List<object>();
            var next=SessionFixture.MappingB();
            next.ColumnMappings["created"]="Créé le";
            next.ColumnMappings["assignee"]="Intervenants";
            next.ColumnMappings["satisfaction"]="Note";
            next.ValueDictionaries["status"]=new(){["Nouveau"]="Ouvert"};
            next.DueSoonHours=72;
            next.StaleDays=3;
            async Task Call(string op,DashboardSettings? settings=null,bool stale=false){
                var revision=f.App.Revision-(stale?1:0);
                f.Events.Clear();
                JsonNode? response=null;
                string error="";
                try{
                    var res=await f.Call("mapping."+op,new{revision,settings});
                    response=JsonNode.Parse(res.GetRawText());
                    if(response is JsonObject obj){
                        obj["revision"]=obj["revision"]!.GetValue<long>()-initial;
                        if(obj["settings"] is JsonObject conf) {
                            foreach(var k in conf.Select(p=>p.Key).ToList())
                                if(!new[]{"columnMappings","valueDictionaries","staleDays","oldDays","dueSoonHours","dateCulture","numberCulture","sourceTimeZone","multiValueSeparators"}.Contains(k)) conf.Remove(k);
                        }
                    }
                }catch(Exception e){error=e.Message;}
                var saved=f.App.Settings.Dashboard.ColumnMappings.GetValueOrDefault("title");
                var profile=f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Interpretation!.ColumnMappings.GetValueOrDefault("title");
                var events=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray();
                calls.Add(new{op,stale,response,error,saved,profile,delta=f.App.Revision-initial,events});
            }
            await Call("get");
            await Call("preview",next);
            await Call("save",next,true);
            await Call("save",next);
            await Call("get");
            cases.Add(new{source,calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases));
    }
}
