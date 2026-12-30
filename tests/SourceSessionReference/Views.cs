using System.Text.Json;

internal static class Views {
    // Invoke the runtime itself. All state, including named views, resides in the test root.
    public static async Task Run(string path) {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        await using var f=new SessionFixture();
        var rows=new List<object>();
        var headers=SessionFixture.Data().Headers;
        const string first="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string second="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var revision=f.App.Revision;
        async Task Record(string op,object request) {
            object? result=null;
            string error="";
            try { result=await f.Call("records."+op,request); }
            catch(Exception e) when (e is InvalidDataException or InvalidOperationException){error=e.Message;}
            if(f.App.Revision!=revision)throw new InvalidDataException("A view changed the source revision.");
            rows.Add(new{op,request,result,error});
        }
        await Record("views",new{});
        await Record("columns",new{});
        object[] columns=[new{sourceIndex=1,displayIndex=0,visible=false,width=55.5},new{sourceIndex=0,displayIndex=1,width=1625,autoWidth=true},new{sourceIndex=0,width=500}];
        await Record("columns",new{revision=revision-1,columns});
        await Record("columns",new{revision,columns});
        await Record("columns",new{});
        await Record("columns",new{revision,columns=Enumerable.Range(0,headers.Count).Select(i=>new{sourceIndex=i,displayIndex=0,visible=false})});
        var transform=new{filters=new object[]{new{column=1,value="écran"},new{column=2,@operator="not-empty"}},sorts=new object[]{new{column=0,type="number"},new{column=1,descending=true}}};
        await Record("saveView",new{revision,id=first,name="Zèbre",search="écran",columns,transform});
        await Record("saveView",new{revision,id=second,name="Audio"});
        await Record("views",new{});
        await Record("saveView",new{revision,id=first,name="Filtré",search="autre"});
        await Record("views",new{});
        foreach(var request in new object[]{
            new{revision=revision-1,id=second},new{id=second},new{revision,id="bad"},
            new{revision,id=first,name=""},new{revision,id=first,name=new string('x',121)},
            new{revision,id=first,search=new string('x',2001)},new{revision,id=second,columns=new[]{new{},new{},new{},new{},new{},new{}}},
            new{revision,id=first,transform=new{filters=new[]{new{column=-1}}}},
            new{revision,id=first,transform=new{filters=new[]{new{column=5}}}},
            new{revision,id=first,transform=new{filters=new[]{new{column=2,@operator="any"}}}},
            new{revision,id=first,transform=new{filters=Enumerable.Repeat(new {column=2},13)}},
            new{revision,id=first,transform=new{sorts=new[]{new{column=1},new{column=1}}}},
            new{revision,id=first,transform=new{sorts=new[]{new{column=2,type="auto"}}}},
            new{revision,id=first,transform=new{sorts=Enumerable.Range(0,5).Select(i=>new {column=i})}}
        })await Record("saveView",request);
        await Record("views",new{});
        await Record("removeView",new{id=new string('z',81)});
        await Record("removeView",new{id="absent"});
        await Record("removeView",new{});
        await Record("removeView",new{id=first});
        await Record("views",new{});
        await Record("removeView",new{id=second});
        await Record("views",new{});
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new {headers,revision,rows},
            new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
    }
}
