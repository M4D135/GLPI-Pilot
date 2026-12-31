using System.Text.Json;
using System.Text.Json.Nodes;

// No server or production settings. Calls are sequenced to exercise the exact
// same calendar, identity, record scope and revision as the released client.
internal static class People {
    public static async Task Run(string path, bool repeat=false) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var cases=new List<object>();
        foreach(var source in new[]{"none","missing","browser"}) {
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            d.Provenance.SourceKind="browser";
            d.Headers=new(){"ID","Titre","Statut","Attribution","Équipes"};
            d.Rows=new(){
                new[]{"1","Alpha","Nouveau","Éloïse Martin;Luc Brun","Nord"},
                new[]{"2","Bêta","Résolu","Ana Test","Sud"},
                new[]{"3","Gamma","En attente","Luc Brun;Luc Brun","Nord;Sud"},
                new[]{"4","Delta","Inconnu","","Est"},
                new[]{"5","Epsilon","Clos","Ana Test","Sud"},
                new[]{"6","Zêta","En cours","Eloise Martin","Est"}
            };
            if(source!="none") f.App.LoadSessionFixture(d);
            if(source=="browser"){
                var s=SessionFixture.MappingA();
                s.ColumnMappings["assignee"]="Attribution";
                s.ColumnMappings["group"]="Équipes";
                await f.Call("mapping.save",new{revision=f.App.Revision,settings=s});
            }
            if(source=="none"){
                await f.Call("mapping.save",new{revision=f.App.Revision,settings=new{staleDays=14,oldDays=40,dueSoonHours=72}});
                var reset=await f.Call("mapping.save",new{revision=f.App.Revision,settings=new{}});
                var defaults=reset.GetProperty("settings");
                if(defaults.GetProperty("staleDays").GetInt32()!=7 || defaults.GetProperty("oldDays").GetInt32()!=30 ||
                   defaults.GetProperty("dueSoonHours").GetInt32()!=24)
                    throw new InvalidDataException("Mapping reset differs");
            }
            var rev=f.App.Revision;
            var calls=new List<object>();
            async Task Call(string op, object args) {
                f.Events.Clear();
                JsonNode? response=null;
                var error="";
                try{
                    var value=await f.Call(op,args);
                    if(op=="records.list"){
                        response=JsonSerializer.SerializeToNode(value.GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("index").GetInt32()).ToArray());
                    } else {
                        response=JsonNode.Parse(value.GetRawText());
                        if(response is JsonObject obj && obj["revision"]!=null)
                            obj["revision"]=obj["revision"]!.GetValue<long>()-rev;
                    }
                }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){error=e.Message;}
                var events=f.Events.Select(v=>v.Name).Where(s=>s=="calendar.changed"||s=="workplace.changed"||s=="session.changed"||s=="settings.changed").ToArray();
                var input=JsonSerializer.SerializeToNode(args)!;
                if(input["revision"]!=null)input["revision"]=input["revision"]!.GetValue<long>()-rev;
                calls.Add(new{op,input,response,error,events,delta=f.App.Revision-rev});
            }
            if (repeat) {
                await Call("identity.clear",new{});
                await Call("identity.clear",new{revision=f.App.Revision});
                await Call("identity.create",new{revision=f.App.Revision,label="Jo Test"});
                await Call("calendar.identity",new{key="JO TEST"});
                await Call("identity.set",new{revision=f.App.Revision,key="JO TEST"});
                await Call("identity.create",new{revision=f.App.Revision,label="Jo Test"});
                await Call("calendar.identity",new{key="  "});
                await Call("calendar.identity",new{key="INCONNU"});
                if(source=="browser"){
                    await Call("calendar.identity",new{key="LUC BRUN"});
                    await Call("calendar.identity",new{key="LUC BRUN"});
                    await Call("identity.set",new{revision=f.App.Revision,key="LUC BRUN"});
                }
                await Call("identity.get",new{currentOnly=true});
                await Call("identity.clear",new{revision=f.App.Revision});
                await Call("identity.clear",new{revision=f.App.Revision});
                await Call("identity.get",new{});
                cases.Add(new{source,headers=d.Headers,rows=d.Rows,calls});
                continue;
            }
            await Call("identity.get",new{});
            await Call("identity.get",new{currentOnly=true});
            if(source!="none"){
                await Call("records.list",new{mine=true});
                await Call("records.list",new{technicianKeys=new[]{"LUC BRUN"}});
            }
            await Call("identity.set",new{revision=f.App.Revision-1,key="ANA TEST"});
            await Call("identity.set",new{revision=f.App.Revision,key="ABSENT"});
            await Call("identity.create",new{revision=f.App.Revision,label="A;B"});
            await Call("identity.create",new{revision=f.App.Revision,label="  Jo   Test  "});
            await Call("identity.get",new{currentOnly=true});
            await Call("identity.get",new{search="test",limit=1,offset=1});
            if(source=="browser"){
                await Call("identity.set",new{revision=f.App.Revision,key="LUC BRUN"});
                await Call("identity.get",new{});
                await Call("records.list",new{mine=true,technicianKeys=new[]{"ANA TEST"}});
                await Call("records.list",new{mine=true,focusKeys=new[]{"group:Sud"}});
                await Call("records.list",new{focusKeys=new[]{"group:Nord","group:Sud"}});
                await Call("records.list",new{focusKeys=new[]{"group:Absent"}});
                await Call("records.list",new{focusKeys=new[]{"team:unknown"}});
                await Call("records.list",new{technicianKeys=new[]{"@unassigned"}});
                await Call("records.list",new{technicianKeys=new[]{"ELOISE MARTIN","ÉLOÏSE MARTIN"}});
                await Call("records.list",new{technicianKeys=new[]{"ANA TEST"},statusScope="active"});
                await Call("records.list",new{technicianKeys=new[]{"ANA TEST"},revision=f.App.Revision,indices=new[]{4,3,2,1,0}});
                await Call("records.list",new{technicianKeys=new[]{""}});
                await Call("records.list",new{focusKeys=new[]{" "}});
                await Call("records.list",new{technicianKeys=Enumerable.Repeat("X",65).ToArray()});
            }
            await Call("identity.clear",new{revision=f.App.Revision});
            await Call("identity.get",new{});
            await Call("calendar.identity",new{key="JO TEST"});
            await Call("calendar.identity",new{key="ABSENT"});
            cases.Add(new{source,headers=d.Headers,rows=d.Rows,calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
    }
}
