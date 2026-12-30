using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// No browser and no user profile. The published engine is given a synthetic
// report in its isolated test folder. Only the sample values below are used.
internal static class Differences {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var folder=Path.GetFullPath(AppPaths.CellDivergenceFolder);
        if(!folder.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Diagnostic outside test root");
        var instant=new DateTimeOffset(2026,1,2,1,2,3,471,TimeSpan.FromHours(2));
        const string run="dd123abc";
        var report=new NativeCellDivergenceReport(run,instant);
        var cells=new[] {
            new NativeCellDivergence("1",0,2,1,1,"Titre","Intitulé","title","🎯A\u00a0B","🎯A B","other"),
            new NativeCellDivergence("2",1,1,2,3,"État","Statut","status","A\tB\nC","A\u0085B\rC","controls"),
            new NativeCellDivergence("3",2,3,3,4,"Créé","Date","created","30/12/2026","12-30-2026","date"),
            new NativeCellDivergence("4",3,4,0,1,"Test","Contrôle","inconnu","","ligne","missing-cell",true,false),
            new NativeCellDivergence("5",4,5,4,5,"Site","Ville","city","é","e\u0301","other"),
            new NativeCellDivergence("6",5,0,1,2,"A","B","title","🎯","🎪","other"),
            new NativeCellDivergence("7",6,6,6,7,"A","B","other","suivi","","empty"),
            new NativeCellDivergence("8",7,7,5,3,"A","B","title",new string('a',4095)+"🚦",new string('a',4095)+"🎯","other")
        };
        for(int i=0;i<cells.Length;i++)report.Add(i%2==0?"initial":"final",cells[i]);
        var calls=new List<object>();
        async Task Probe(string state,bool export=false,bool stale=false,bool cancel=false){
            var revision=f.App.Revision;
            var op=export?"records.divergences.export":"records.divergences";
            f.Host.SavePath=cancel?null:Path.Combine(f.Root,"out.json");
            var error="";
            JsonNode? answer=null;
            JsonNode? document=null;
            try{
                answer=JsonNode.Parse((await f.Call(op,new{revision=stale?revision-1:revision})).GetRawText());
                if(export&&!cancel){
                    if(answer!["path"]!.GetValue<string>()!=f.Host.SavePath)throw new Exception("Unexpected destination");
                    answer["path"]="checked";
                    document=JsonNode.Parse(File.ReadAllBytes(f.Host.SavePath!));
                }
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
            calls.Add(new{state,export,stale,cancel,error,answer,document,delta=f.App.Revision-revision});
        }
        await Probe("none");
        var d=SessionFixture.Data();
        d.Provenance.RunId=run;
        d.Quality=new ExtractionQuality();
        f.App.LoadSessionFixture(d);
        await Probe("empty");
        await Probe("empty",export:true);
        var name=report.Save(folder);
        d.Quality.DivergenceReportName=name;
        d.Quality.DivergenceReportCount=report.Count;
        d.Quality.DivergenceTotalCount=report.TotalCount;
        f.App.LoadSessionFixture(d);
        await Probe("ready",stale:true);
        await Probe("ready");
        await Probe("ready",export:true,cancel:true);
        await Probe("ready",export:true);
        await Probe("ready",export:true,stale:true);
        d.Provenance.RunId="77777777";
        f.App.LoadSessionFixture(d);
        await Probe("mismatch");
        await Probe("mismatch",export:true);
        d.Provenance.RunId=run;
        d.Quality.DivergenceReportName=name.Replace(run,"77777777");
        f.App.LoadSessionFixture(d);
        await Probe("missing");
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{run,instant,name,cells,calls}));
    }
}
