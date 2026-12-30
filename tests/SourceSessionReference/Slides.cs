using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// Presentation runs are deliberately kept open across saves. Checks include
// exact fingerprints, the effect on the layout journal and unknown fields.
internal static class Slides {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:true);
        var board=new DashboardBoardSettings{Id="board",Name="Relevé de réunion"};
        board.Widgets.Add(new(){Id="open",Kind="metric",SourceKey="total",ShowMiniHistory=false});
        board.Widgets.Add(new(){Id="masked",Kind="metric",SourceKey="total",Hidden=true});
        board.Widgets.Add(new(){Id="other",Kind="metric",SourceKey="active",ShowMiniHistory=false});
        var layout=new DashboardLayoutSettings{ActiveBoardId="board",Boards=[board]};
        await f.Call("dashboard.layout.save",new{layout});
        var seed=await f.Call("dashboard.layout.get",new{});
        var run=await f.Call("dashboard.get",new{boardId="board"});
        var runId=run.GetProperty("runId").GetString();
        long revision=f.App.Revision;
        var calls=new List<object>();
        var finger="";
        var deck=JsonNode.Parse("""
            {"slides":[{"items":[{"widgetId":"open","id":"a","y":0,"x":1,"width":999,"height":80}],"title":"Équipe + \"A\" & <audit> 🚦","id":"t"}],"version":1}
            """)!;
        async Task Step(string action,string mode="",JsonNode? value=null) {
            var args=new JsonObject{{"revision",mode=="revision"?revision-1:revision},{"runId",mode=="run"?"absent":runId}};
            if(action=="save"){
                args["baseFingerprint"]=mode=="stale"?"bad":finger;
                if(mode!="missing")args["deck"]=value?.DeepClone();
            }
            JsonNode? answer=null;
            string error="";
            f.Events.Clear();
            try{
                answer=JsonNode.Parse((await f.Call("dashboard.presentation."+action,args)).GetRawText())!;
                finger=answer["fingerprint"]!.GetValue<string>();
                if(finger.Length!=64||!finger.All(Uri.IsHexDigit)) throw new Exception("bad fingerprint");
                if(action=="save"&&!answer.AsObject().Remove("settings"))throw new Exception("missing settings");
                answer["revision"]=answer["revision"]!.GetValue<long>()-revision;
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or JsonException or ArgumentException){error=e.Message;}
            var events=f.Events.Select(v=>v.Name).Where(s=>s=="session.changed"||s=="settings.changed").ToArray();
            var stored=(await f.Call("dashboard.layout.get",new{})).GetProperty("boards")[0].GetProperty("presentation");
            calls.Add(new{action,mode,value,error,answer,events,stored,delta=f.App.Revision-revision});
        }
        await Step("get","run");
        await Step("get","revision");
        await Step("get");
        await Step("save","missing");
        await Step("save","stale",deck);
        await Step("save","version",new JsonObject{{"version",2},{"slides",new JsonArray()}});
        foreach(var mode in new[]{"hidden","outside","narrow","duplicate","repeat","control","unknown","missing-widget"}){
            var v=deck.DeepClone();
            var slides=v["slides"]!.AsArray();
            var slide=slides[0]!;
            var items=slide["items"]!.AsArray();
            var item=items[0]!;
            switch(mode){
                case "hidden": item["widgetId"]="masked"; break;
                case "outside": item["x"]=2; break;
                case "narrow": item["width"]=79; break;
                case "duplicate": slides.Add(slide.DeepClone()); break;
                case "repeat": items.Add(item.DeepClone());items[1]!["id"]="b";break;
                case "control": slide["title"]="test\t";break;
                case "unknown": item["ghost"]=true;break;
                case "missing-widget": item["widgetId"]="missing"; break;
            }
            await Step("save",mode,v);
        }
        await Step("save","write",deck);
        await Step("get","verify");
        await Step("save","stale",deck);
        var small=JsonNode.Parse("""{"slides":[{"id":"s","items":[{"id":"b","widgetId":"other"}]}]}""");
        await Step("save","defaults",small);
        await Step("save","clear");
        await Step("get","after");
        var undoError="";
        try{await f.Call("dashboard.layout.undo",new{});}catch(Exception e)when(e is InvalidOperationException or InvalidDataException){undoError=e.Message;}
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{seed,calls,undoError}));
    }
}
