using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// Replay the same portable layout with and without a loaded list. Retain the
// actual widget definition. Random IDs are checked before being normalised.
internal static class Layouts {
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var cases=new List<object>();
        foreach(var loaded in new[]{false,true}){
            await using var f=new SessionFixture(loadResult:loaded);
            var personal=!loaded;
            var query=new SavedQuery{Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Name="Par statut",GroupBy="role:status"};
            await f.Call("queries.save",new{query});
            var layout=new DashboardLayoutSettings{ActiveBoardId="main"};
            layout.Boards.Add(new(){Id="main",Name="Équipe"});
            layout.Boards.Add(new(){Id="other",Name="Équipe (importé)"});
            await f.Call("dashboard.layout.save",new{personal,layout});
            var seed=await f.Call("dashboard.layout.get",new{personal});
            var baseline=f.App.Revision;
            var calls=new List<object>();
            var input=Path.Combine(f.Root,"layout.json");
            var output=Path.Combine(f.Root,"export.json");
            JsonNode? export=null;
            JsonNode? import=null;
            var fingerprint="";
            var attached=new Dictionary<string,string>();
            string Alias(string? id){
                if(id is null) throw new Exception("null identifier");
                if(id is "main" or "other" or "local" or "retained") return id;
                if(!Guid.TryParseExact(id,"N",out _)) throw new Exception("bad identifier");
                if(!attached.ContainsKey(id))attached.Add(id,"new-"+attached.Count);
                return attached[id];
            }
            async Task Step(string action,string mode=""){
                var op=action=="widget"?"queries.widget.add":"dashboard.layout."+action;
                var args=new JsonObject{{"personal",personal}};
                if(action=="widget"){
                    args["queryId"]=mode=="absent"?"inconnue":query.Id;
                    args["grouped"]=mode=="group";
                    if(mode=="missing")args["boardId"]="absent";
                    if(mode=="group")args["boardId"]="other";
                }
                if(action=="export")f.Host.SavePath=mode=="cancel"?null:output;
                if(action=="import")f.Host.OpenPath=mode=="cancel"?null:input;
                if(action=="append"){
                    args["layout"]=import!.DeepClone();
                    args["baseFingerprint"]=mode=="stale"?"bad":fingerprint;
                }
                f.Events.Clear();
                JsonNode? answer=null;
                string error="";
                try{
                    answer=JsonNode.Parse((await f.Call(op,args)).GetRawText())!;
                    if(action=="export" && mode!="cancel"){
                        if(answer["path"]!.ToString()!=output)throw new Exception("wrong export");
                        answer["path"]="checked";
                        export=JsonNode.Parse(File.ReadAllBytes(output));
                    }
                    if(action=="import" && mode!="cancel"){
                        fingerprint=answer["baseFingerprint"]!.ToString();
                        if(fingerprint.Length!=64||!fingerprint.All(Uri.IsHexDigit))throw new Exception("bad fingerprint");
                        answer["baseFingerprint"]="checked";
                        import=answer["layout"]!.DeepClone();
                        answer.AsObject().Remove("layout");
                    }
                    if(answer["boardId"]!=null)answer["boardId"]=Alias(answer["boardId"]!.ToString());
                    if(answer["addedBoards"] is JsonArray additions){
                        foreach(var addition in additions){
                            var from=addition!["sourceId"]!.ToString();
                            var to=addition["id"]!.ToString();
                            if(from=="main"){
                                if(!Guid.TryParseExact(to,"N",out _))throw new Exception("collision");
                                addition["id"]="changed";
                            }else if(from!=to)throw new Exception("lost board");
                        }
                    }
                }catch(Exception e)when(e is InvalidDataException or InvalidOperationException){error=e.Message;}
                var events=f.Events.Select(v=>v.Name).Where(s=>s=="session.changed"||s=="settings.changed").ToArray();
                var current=JsonNode.Parse((await f.Call("dashboard.layout.get",new{personal})).GetRawText())!;
                var ids=new HashSet<string>();
                var boards=new List<object>();
                foreach(var b in current["boards"]!.AsArray()){
                    string id=Alias(b!["id"]!.ToString());
                    if(!ids.Add(id))throw new Exception("duplicate");
                    var wids=new HashSet<string>();
                    var widgets=b["widgets"]!.AsArray();
                    foreach(var w in widgets){
                        var wid=Alias(w!["id"]!.ToString());
                        if(!wids.Add(wid))throw new Exception("duplicate widget");
                        w["id"]=wid;
                    }
                    boards.Add(new{id,name=b["name"]!.ToString(),widgets});
                }
                calls.Add(new{action,mode,error,answer,events,delta=f.App.Revision-baseline,boards,active=Alias(current["activeBoardId"]!.ToString())});
            }
            await Step("widget","absent");
            await Step("widget","missing");
            await Step("widget","group");
            await Step("widget","metric");
            await Step("undo");
            await Step("redo");
            await Step("export","cancel");
            await Step("export");
            await Step("import","cancel");
            var incoming=JsonNode.Parse(seed.GetRawText())!;
            var first=incoming["boards"]![0]!;
            var second=incoming["boards"]![1]!;
            first["name"]="ÉQUIPE";
            second["id"]="local";
            second["name"]="Autre";
            var keep=export!["boards"]![0]!["widgets"]![0]!.DeepClone();
            keep["id"]="retained";
            first["widgets"]!.AsArray().Add(keep);
            var portable=export.DeepClone();
            foreach(var b in portable["boards"]!.AsArray())foreach(var w in b!["widgets"]!.AsArray())w!["id"]=Alias(w["id"]!.ToString());
            File.WriteAllText(input,incoming.ToJsonString());
            await Step("import");
            await Step("append","stale");
            await Step("append");
            await Step("append","repeat");
            await Step("undo");
            await Step("redo");
            cases.Add(new{loaded,personal,seed,portable,incoming,import,calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(cases));
    }
}
