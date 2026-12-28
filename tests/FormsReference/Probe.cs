using GlpiPilot.Core;
using System.Text.Json;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
using var sample=JsonDocument.Parse(File.ReadAllBytes(args[0]));
var list=new ExtractionResult{
 Headers=sample.RootElement.GetProperty("Headers").Deserialize<List<string>>()!,
 Rows=sample.RootElement.GetProperty("Rows").Deserialize<List<string[]>>()!
};
File.WriteAllBytes(args[1],JsonSerializer.SerializeToUtf8Bytes(new Forms(list).Run(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
sealed class Forms(ExtractionResult data){
    private ExtractionResult _simulationLiveData=data;
    private ExtractionResult RequireResult()=>_simulationLiveData;
    private sealed class Options{public DashboardSettings Dashboard {get;}=new();}
    private readonly Options EffectiveSettings=new();
    private Options? _simulationLiveSettings=>null;
    private readonly Dictionary<string,int> _simulationRows=new();
    private readonly HashSet<string> _simulationSavedAdapters=new();
    private readonly Dictionary<string,TicketActionCandidate> _workplaceCandidates=new();
    private string _workplaceCandidateTicket="";
    private static string Text(JsonElement a,string k,int n)=>a.GetProperty(k).GetString()!;
    /*CELL*/
    /*CANDIDATES*/
    public IEnumerable<object> Run(){
        var track=new (int,string,string)[]{
            (0,"get",""),(0,"save","followup"),(0,"inspect",""),(0,"save","wrong"),
            (0,"save","followup"),(0,"save","followup"),(0,"save","status"),
            (3,"get",""),(3,"save","task"),(3,"inspect",""),(3,"remove","followup"),
            (0,"get",""),(0,"remove","status"),(6,"inspect",""),(7,"inspect","")
        };
        foreach(var (index,op,kind) in track){
            string id=(index+1).ToString(CultureInfo.InvariantCulture);
            var p=new PersonalTicket{Key="row"+index,Id=id,Url="https://simulation.glpi-pilot.invalid/front/ticket.form.php?id="+id};
            _simulationRows[p.Key]=index;
            var key="simulation-"+kind;var a=JsonSerializer.SerializeToElement(new{adapterKey=key});
            string error="";
            try{
                if(op=="inspect"){/*INSPECT*/}
                if(op=="save"){/*SAVE*/}
                if(op=="remove"){/*REMOVE*/}
            }catch(InvalidOperationException ex){error=ex.Message;}
            var candidates=SimulationCandidates(p);
            yield return new{index,op,key,error,/*STATE*/simulated=true};
        }
    }
}
