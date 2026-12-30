// The C# guard, selection handler, validators and canonicalizer come from 6.4.0.
// The fake board store is process-local, with no loaded source or user profile.
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

var p=new Probe();
var cases=new List<object>();
var options=new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true,NewLine="\n"};
async Task Run(object data) {
    var a=JsonSerializer.SerializeToElement(data,options);
    object? result=null;
    var error="";
    try {
        result=await p.Call(a);
    } catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) {error=ex.Message;}
    var snapshot=JsonSerializer.SerializeToElement(new {request=a,result,error,p.Revision},options);
    cases.Add(snapshot);
}
foreach(var view in BusinessDashboardSettings.ViewKeys) await Run(new{businessView=view});
await Run(new{});
await Run(new{boardId=""});
await Run(new{businessView="absent"});
await Run(new{boardId="absent"});
await Run(new{personal=true,boardId=new string('x',97)});
await Run(new{personal=1});
await Run(new{businessView="groups",selection=new{focusKeys=new[]{"group:B","group:A","group:B"},technicianKey="T"}});
await Run(new{businessView="groups",selection=new{focusKeys=new[]{"group:A","group:B"},technicianKey="T"}});
await Run(new{businessView="groups"});
await Run(new{personal=true,selection=new{focusKeys=new[]{"team:A"}}});
await Run(new{});
await Run(new{personal=true});
var f=new{kind="distribution",sourceKey="category",includeDescendants=true,values=new[]{"A > Bé","Service > Audio"}};
var g=new{kind="date",sourceKey="closed",value="2026-02-01",value2="2026-02-28"};
await Run(new{selection=new{crossFilters=new object[]{f,g}}});
await Run(new{selection=new{crossFilters=new object[]{g,new{kind="distribution",sourceKey="category",includeDescendants=true,values=new[]{"service>audio","a>Be\u0301"}},g}}});
await Run(new{});
await Run(new{selection=new{crossFilters=new[]{new{kind="metric",sourceKey="active",exclude=true}}}});
await Run(new{selection=new{focusKeys=new[]{"  "}}});
await Run(new{selection=new{focusKeys=Enumerable.Repeat("x",65)}});
await Run(new{selection=new{technicianKey=new string('x',301)}});
await Run(new{selection=new{crossFilters=Enumerable.Repeat(g,13)}});
await Run(new{selection=new{crossFilters=new[]{new{kind="metric",sourceKey="active",values=new[]{"n"}}}}});
await Run(new{selection=new{crossFilters=new[]{new{kind="date",sourceKey="updated",value="2026-02-29",value2="2026-03-01"}}}});
await Run(new{selection=new{crossFilters=new[]{new{kind="distribution",sourceKey="category",includeDescendants=true,value="A> >B"}}}});
await Run(new{});
await Run(new{selection=new{}});
await Run(new{selection=new{}});
await Run(new{});
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(cases,options));
class Probe {
    public int Revision=1;
    readonly object Settings=new();
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    readonly Dictionary<string,DashboardBoardSettings> saved=new();
    const string Default="00000000000000000000000000000001";
    DashboardLayoutSettings Fetch(string group,string id)=>new(saved.GetValueOrDefault(group)??new(id));
    DashboardLayoutSettings AnalyticsLayout(bool personal)=>Fetch(personal?"personal":"main",Default);
    DashboardLayoutSettings AnalyticsBusinessLayout(string key)=>Fetch(key,"business-"+key);
    void AnalyticsStoreSelectionBoard(string business,bool personal,DashboardBoardSettings board){
        saved[business.Length>0?business:personal?"personal":"main"]=board.Copy();
        // ApplySavedSettings keeps the same session revision for board-only changes.
        // The separate SourceSessionReference project verifies this on the unmodified runtime.
    }
    public Task<object?> Call(JsonElement args){
        CancellationToken ct=default;
        if(args.TryGetProperty("selection",out _))return AnalyticsRememberSelectionAsync(args,ct);
        // GET
    }
    // TEXT
    // BOOL
    // ARG
    // GROUP
    // LAYOUT
    // SAVE
}
class BusinessDashboardSettings {
    // KEYS
}
record DashboardLayoutSettings(DashboardBoardSettings Board){
    public string ActiveBoardId=>Board.Id;
    public List<DashboardBoardSettings> Boards=>[Board];
    public DashboardLayoutSettings Copy()=>new(Board.Copy());
}
record DashboardBoardSettings(string Id){
    public DashboardSavedSelection? SavedSelection {get;set;}
    public DashboardBoardSettings Copy()=>new(Id){SavedSelection=SavedSelection?.Copy()};
}
// FILTERS
// POLICY
