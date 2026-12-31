using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class QueryEdits
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    const string Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Other="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh isolated session is required");
        // Only this disposable app, never the Windows policy.
        var app=typeof(PilotApplication);
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        void Profile(string role)
        {
            f.App.UseOperatorFixture(role);
            if(app.GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        if(!Path.GetFullPath(AppPaths.SettingsFile).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a disposable settings file");
        var data=SessionFixture.Data();
        data.Rows.Add(["43","Papier","Clos","85","Autre"]);
        data.Provenance.RunId="11111111111111111111111111111111";
        f.App.Settings.Queries.Queries=[];
        f.App.LoadSessionFixture(data);
        var calls=new List<object>();var states=new List<JsonNode>();
        var previews=new List<string>();var runs=new List<string>();
        var initial=f.App.Revision;
        int Capture()
        {
            var entries=JsonSerializer.SerializeToNode(f.App.Settings.Queries.Queries,Json)!;
            var index=states.FindIndex(item=>JsonNode.DeepEquals(entries,item));
            if(index>=0)return index;
            states.Add(entries);
            return states.Count-1;
        }
        int Handle(JsonNode raw,List<string> values)
        {
            var id=raw.GetValue<string>();
            if(!Guid.TryParseExact(id,"N",out var guid)||guid==Guid.Empty||values.Contains(id))
                throw new InvalidDataException("Invalid handle");
            values.Add(id);return values.Count-1;
        }
        string PackFile()=>Path.Combine(root,"pack-query.json");
        async Task Call(string command,object args,string role="tech",QueryPack? from=null)
        {
            var before=Capture();
            var op="queries."+command;
            var rev=f.App.Revision;
            var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(sent["runId"] is JsonNode label&&int.TryParse(label.ToString(),out var i))sent["runId"]=runs[i];
            if(sent["previewId"] is JsonNode token&&int.TryParse(token.ToString(),out var j))sent["previewId"]=previews[j];
            JsonNode? file=null;
            f.Host.OpenPath=null;
            if(from!=null){
                file=JsonSerializer.SerializeToNode(from)!;
                await File.WriteAllTextAsync(PackFile(),file.ToJsonString());
                f.Host.OpenPath=PackFile();
            }
            Profile(role);f.Events.Clear();
            JsonNode? result=null;var error="";
            try{result=JsonNode.Parse((await f.Call(op,sent)).GetRawText());}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{Profile("tech");}
            if(result?["runId"] is JsonNode run){
                // The calculation itself is covered in QueryDesk. Only the handle and
                // the definition authorize a subsequent compare-and-save here.
                result=new JsonObject{["runId"]=Handle(run,runs),["revision"]=result["revision"]!.DeepClone(),
                    ["definition"]=result["definition"]!.DeepClone(),["rows"]=result["rows"]!.DeepClone()};
            }
            if(result?["previewId"] is JsonNode preview)result["previewId"]=Handle(preview,previews);
            if(command=="list"&&result!=null)
                result=new JsonObject{["queries"]=result["queries"]!.DeepClone(),["maximum"]=result["maximum"]!.DeepClone()};
            var events=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray();
            var state=Capture();
            if(error!=""&&(before!=state||rev!=f.App.Revision||events.Length!=0))
                throw new InvalidDataException("Rejected operation changed the session");
            if(File.Exists(AppPaths.SettingsFile)){
                var persisted=JsonSerializer.SerializeToNode(AppSettings.Load().Queries.Queries,Json);
                if(!JsonNode.DeepEquals(states[state],persisted))throw new InvalidDataException("Unexpected persisted definition");
            }
            calls.Add(new{role,op,input,file,result,error,revision=f.App.Revision,events,state});
        }
        Task Save(object query,string role="tech")=>Call("save",new{query},role);
        Task Get(string id)=>Call("get",new{id});
        Task ListAll()=>Call("list",new{});
        Task Drop(string id,string role="tech")=>Call("delete",new{id},role);
        Task Import(params SavedQuery[] items)=>Call("import.preview",new{},from:new QueryPack{
            Name="Vérification",Description="Essai",ExportedAt=data.ExtractedAt,Queries=items.ToList()});
        var first=new SavedQuery{Id=Id,Name="Première",Category="Locale",GroupBy="role:status"};
        await Save(first);await Get(Id);await ListAll();
        await Call("list",new{},"user");await Call("get",new{id=Id},"user");await Save(first,"user");await Drop(Id,"user");
        await Call("import.preview",new{builtIn="Villes"},"user");
        await Save(new{id=Id,name="  Nouvelle 🧰  ",description="  Test\r\nligne  ",category="  Équipe  ",favorite=true});
        await Get(Id);await ListAll();await Save(new{id=Id.ToUpperInvariant(),name="Collision hexadécimale"});
        await Get(Id.ToUpperInvariant());await Drop(Id.ToUpperInvariant());
        await Call("save",new{});
        await Save(new{id="",name="Anonyme"});
        await Save(new{id=Other,name=new string('x',119)+"📎"});
        var next=new SavedQuery{Id=Other,Name="Montant",Parameters=[new(){Key="seuil",Type="number",DefaultValue="1 200,50"}],
            ComputedFields=[new(){Key="double",Label="Double",Field="column:Montant",Function="multiply",Constant="2"},
                            new(){Key="delta",Label="Écart",Field="calc:double",Function="subtract",OtherField="column:Frais"}],
            Conditions=[new(){Field="calc:delta",Operator="number-between",ValueSource="parameter",Value="seuil",Value2Source="field",Value2="calc:double"},
                new(){Field="role:title",Operator="empty"}],ConditionExpression="1 AND NOT 2",Aggregate="sum",AggregateField="calc:delta"};
        await Save(next);await Get(Other);await ListAll();await Save(next);
        SavedQuery Change(Action<SavedQuery> edit){var copy=next.Copy();edit(copy);return copy;}
        await Save(Change(q=>q.Parameters[0].DefaultValue="1.2.3"));
        await Save(Change(q=>q.Parameters[0].DefaultValue=new string(' ',200)+"4"));
        await Save(Change(q=>q.Parameters.Add(q.Parameters[0].Copy())));
        await Save(Change(q=>q.Parameters[0].Key="école"));
        foreach(var fn in new[]{"concat","days-between","add","divide","coalesce"})
            await Save(Change(q=>{q.ComputedFields[0].Function=fn;q.ComputedFields[0].Constant="";}));
        await Save(Change(q=>q.ComputedFields[0].OtherField="calc:delta"));
        await Save(Change(q=>q.ComputedFields[0].Field="calc:oubli"));
        await Save(Change(q=>q.AggregateField="calc:absent"));
        await Save(Change(q=>q.GroupBy="calc:indefini"));
        await Save(Change(q=>q.GroupBySecondary="role:title"));
        await Save(Change(q=>q.Conditions[1].Field="calc:quantite"));
        await Save(Change(q=>q.Conditions[1].Operator="invalide"));
        await Save(Change(q=>q.Conditions[0].Value2="calc:absent"));
        await Save(Change(q=>q.Conditions[0].Value2="titre"));
        await Save(Change(q=>q.Conditions[0].Value=""));
        await Save(Change(q=>q.Conditions[0].Value="autre"));
        await Save(Change(q=>{q.Conditions[0].Value2Source="literal";q.Conditions[0].Value2="non";}));
        await Save(Change(q=>{q.Conditions[1].Operator="next-days";q.Conditions[1].Value="36501";}));
        await Save(new{id=Other,conditions=new object?[]{null}});
        await Save(new{id=Other,parameters=new object?[]{null}});
        await Save(new{id=Other,computedFields=new object?[]{null}});
        await Save(new{id=Other,conditions=(object?)null});
        await Save(new{id=Other,computedFields=(object?)null});
        foreach(var expr in new[]{"2","1 et 3","1 ou","(1 OU 2","1 2","1 ; 2","(((((((((1 ou 2)))))))))",
            string.Join(" OU ",Enumerable.Repeat("1",96))+" OU 2",
            "1"+new string('\u2003',850)+"ET 2","1 AND (2 OR NOT 1)"})
            await Save(Change(q=>q.ConditionExpression=expr));
        SavedQuery Chain(int count)=>new(){Id=Other,Name="Chaîne",ComputedFields=Enumerable.Range(1,count)
            .Select(i=>new QueryComputedField{Key="n"+i,Label="Valeur "+i,Function="length",Field=i==1?"role:title":"calc:n"+(i-1)}).ToList()};
        await Save(Chain(8));await Save(Chain(9));await Get(Other);
        var candidate=first.Copy();candidate.Name="Comparaison";candidate.Favorite=true;
        await Call("preview",new{query=candidate,revision=f.App.Revision,compareSaved=true});
        if(runs.Count!=1)throw new InvalidDataException("Comparison unavailable");
        await Call("save",new{query=first,revision=f.App.Revision,runId=0});
        await Call("save",new{query=next,revision=f.App.Revision,runId=0});
        await Call("save",new{query=candidate,revision=f.App.Revision-1,runId=0});
        await Call("save",new{query=candidate,revision=f.App.Revision,runId=0});
        await Call("save",new{query=candidate,revision=f.App.Revision,runId=0});
        await Get(Id);await ListAll();
        await Import(Chain(9));
        await Import(Change(q=>q.Conditions[0].Value="inconnu"));
        await Import(Change(q=>q.ComputedFields[0].Field="calc:absent"));
        await Import(Change(q=>q.ConditionExpression="1"));
        await Import(next,next.Copy());
        var third=next.Copy();third.Id="cccccccccccccccccccccccccccccccc";third.Name="  Troisième  ";
        await Import(third);
        if(previews.Count!=1)throw new InvalidDataException("Invalid preview validation");
        await Drop(Other);await Call("import.commit",new{previewId=0});
        await Import(third);await Call("import.commit",new{previewId=1});await Get(third.Id);
        await Call("import.commit",new{previewId=1});await ListAll();await Drop(Other);await Drop(third.Id);await Get(third.Id);
        await Drop(Id);await ListAll();
        await Save(first,"admin");await Call("list",new{},"admin");await Drop(Id,"admin");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{initial,data.Headers,data.Rows,data.Complete,data.ExtractedAt,states,calls},Json);
    }
}
