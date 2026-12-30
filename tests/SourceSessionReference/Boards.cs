using System.Text.Json;
using System.Text.Json.Nodes;

// Names and positions are compared in order. Board/widget identifiers are
// generated per session and always checked for uniqueness before redaction.
internal static class Boards {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var templates=new JsonObject();
        var cases=new List<object>();
        foreach(var loaded in new[]{false,true}){
            await using var f=new SessionFixture(loadResult:loaded);
            var baseline=f.App.Revision;
            var calls=new List<object>();
            async Task<JsonElement> Get(bool personal)=>await f.Call("dashboard.layout.get",new{personal});
            async Task Call(string action,bool personal=false,string? preset=null,string? name=null) {
                f.Events.Clear();
                var input=new JsonObject{{"personal",personal}};
                var op="dashboard."+action;
                if(preset!=null)input["preset"]=preset;
                if(name!=null)input["name"]=name;
                if(action=="layout.save"){
                    var draft=JsonNode.Parse((await Get(personal)).GetRawText())!;
                    if(name!=null)draft["boards"]![0]!["name"]=name;
                    input["layout"]=draft;
                    if(preset=="stale")input["baseFingerprint"]="stale";
                }
                var error="";
                JsonNode? response=null;
                try{
                    var raw=await f.Call(op,input);
                    response=JsonNode.Parse(raw.GetRawText());
                }catch(Exception e)when(e is InvalidDataException or InvalidOperationException){error=e.Message;}
                var layout=await Get(personal);
                var boards=layout.GetProperty("boards").EnumerateArray().ToArray();
                var id=layout.GetProperty("activeBoardId").GetString();
                if(boards.Select(b=>b.GetProperty("id").GetString()).Distinct().Count()!=boards.Length)
                    throw new InvalidDataException("Duplicate board");
                var selected=Array.FindIndex(boards,b=>b.GetProperty("id").GetString()==id);
                if(response?["boardId"]!=null){
                    if(response["boardId"]!.GetValue<string>()!=id)throw new InvalidDataException("Bad target");
                    response["boardId"]=selected;
                }
                if(action=="layout.get")response=null;
                if(action=="board.create"&&error.Length==0&&!loaded){
                    var board=JsonNode.Parse(boards[selected].GetRawText())!.AsObject();
                    board["id"]="board";
                    var ids=new HashSet<string>();
                    foreach(var w in board["widgets"]!.AsArray()){
                        if(!ids.Add(w!["id"]!.GetValue<string>()))throw new InvalidDataException("Duplicate widget");
                        w!["id"]="widget-"+ids.Count;
                    }
                    templates[preset!]=board;
                }
                var events=f.Events.Select(v=>v.Name).Where(s=>s=="session.changed"||s=="settings.changed").ToArray();
                calls.Add(new{action,personal,preset,name,error,response,selected,names=boards.Select(b=>b.GetProperty("name").GetString()).ToArray(),events,delta=f.App.Revision-baseline});
            }
            await Call("layout.get");
            await Call("layout.undo");
            await Call("layout.redo",true);
            await Call("layout.save",false,"stale","Modification refusée");
            await Call("layout.save");
            await Call("layout.save",false,null,"Équipe");
            await Call("layout.save",false,null,"Équipe");
            await Call("layout.undo");
            await Call("layout.redo");
            await Call("board.create",false,"absent","Inconnu");
            foreach(var p in new[]{"empty","overview","personal","team","deadlines","quality","geography","analysis","operations","service"})
                await Call("board.create",false,p,p);
            await Call("layout.undo");
            await Call("layout.redo");
            await Call("layout.get",true);
            await Call("layout.save",true,null,"Personnel");
            await Call("layout.undo",true);
            await Call("layout.save",true,null,"Après");
            await Call("layout.redo",true);
            await Call("layout.import");
            await Call("layout.export");
            cases.Add(new{loaded,calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{templates,cases}));
    }
}
