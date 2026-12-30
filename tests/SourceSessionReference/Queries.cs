using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// No generated IDs, real profile, or connection. Retain the checked page,
// revision delta and invalidation events of every operation.
internal static class Queries {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var loaded in new[]{false,true}){
            await using var f=new SessionFixture(loadResult:false);
            var d=SessionFixture.Data();
            d.Headers.AddRange(new[]{"Étage","Site","Site"});
            d.Rows=new(){
                new[]{"17","Alarme","Nouveau","57","Autre","Sud","x","y"},
                new[]{"18","Clôture","Clos","58","B","Sud","z","v"},
                new[]{"19","Reprise","Nouveau","59","C","Est","t","t"}
            };
            if(loaded) f.App.LoadSessionFixture(d);
            var initial=f.App.Revision;
            var calls=new List<object>();
            string? runId=null;
            async Task Call(string action,object args){
                var op="queries."+action;
                var input=JsonSerializer.SerializeToNode(args,new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
                f.Events.Clear();
                var error="";
                JsonNode? answer=null;
                try{
                    var raw=await f.Call(op,input);
                    answer=JsonNode.Parse(raw.GetRawText());
                    if(answer?["runId"] is JsonNode run){
                        runId=run.GetValue<string>();
                        if(!Guid.TryParseExact(runId,"N",out _))throw new Exception("Invalid run");
                        answer["runId"]="current";
                        var stamp=answer["calculatedAt"]!.GetValue<DateTimeOffset>().ToString("dd/MM/yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture);
                        var detail=answer["metric"]!["explanation"]!.GetValue<string>();
                        if(!detail.Contains(stamp))throw new Exception("Missing time");
                        answer["metric"]!["explanation"]=detail.Replace(stamp,"{instant}");
                        answer["calculatedAt"]="checked";
                    }
                    if(answer?["revision"]!=null)answer["revision"]=answer["revision"]!.GetValue<long>()-initial;
                }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
                if(input["revision"]!=null)input["revision"]=input["revision"]!.GetValue<long>()-initial;
                if(runId!=null && input["runId"]?.ToString()==runId)input["runId"]="current";
                var events=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray();
                calls.Add(new{op,input,answer,error,delta=f.App.Revision-initial,events});
            }
            var query=new SavedQuery{Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Name="Synthèse",Category="Exemple",Description="Fictif",GroupBy="role:status"};
            var id=query.Id;
            await Call("list",new{});
            await Call("fields",new{});
            await Call("fields",new{revision=initial-1,search="titre"});
            await Call("fields",new{search="ÉTAGE"});
            await Call("fields",new{search="column:",offset=2});
            await Call("fields",new{offset=600});
            await Call("get",new{id});
            await Call("save",new{query});
            await Call("get",new{id});
            await Call("list",new{});
            var revision=f.App.Revision;
            await Call("preview",new{revision=revision-1,query});
            await Call("preview",new{revision,query});
            if(runId!=null){
                await Call("results",new{revision,runId});
                await Call("results",new{revision,runId,hierarchy=true,offset=1,limit=1});
                await Call("rows",new{revision,runId,limit=2});
                await Call("rows",new{revision,runId,groupIndex=0});
                await Call("rows",new{revision,runId,groupIndex=7});
                await Call("explain",new{revision,runId,rowIndex=0});
                await Call("explain",new{revision,runId,rowIndex=17});
                var filtered=query.Copy();
                filtered.Conditions.Add(new(){Field="role:title",Operator="contains",Value="alarme"});
                filtered.Conditions.Add(new(){Field="column:Étage",Operator="equals",Value="Est"});
                filtered.ConditionExpression="1 OR 2";
                await Call("preview",new{revision,query=filtered});
                await Call("results",new{revision,runId});
                foreach(var rowIndex in new[]{0,1,2})await Call("explain",new{revision,runId,rowIndex});
            }
            query.Name="Actifs";query.BaseProbe="active";query.Favorite=true;
            await Call("save",new{query});
            await Call("results",new{revision,runId});
            await Call("get",new{id});
            await Call("delete",new{id});
            await Call("delete",new{id});
            await Call("list",new{});
            var templates=new List<JsonElement>();
            if(!loaded){
                foreach(var template in (await f.Call("queries.list")).GetProperty("queries").EnumerateArray())
                    templates.Add(await f.Call("queries.get",new{id=template.GetProperty("id").GetString()}));
            }
            cases.Add(new{loaded,headers=d.Headers,rows=d.Rows,calls,templates});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases));
    }
}
