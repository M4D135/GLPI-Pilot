// The PowerShell probe injects the unchanged 6.4 methods below. Only fake rows,
// a board in memory and a clipboard sink are used. No service is contacted.
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

var cases = new List<object>();
object Request(double warning, double critical, bool lower=true, string mode="selection", string unit="count", string denominator="selection-active")
    => new {mode, unit, denominatorKey=denominator, widgetId="volume", warningValue=warning, criticalValue=critical, lowerIsBetter=lower};
var app=new Probe();
foreach (var (request,remove) in new (object,bool)[]{
    (Request(5,5),false),(Request(10,9),false),(Request(10,9,false),false),(Request(-1,5),false),
    (Request(0,101,true,"selection","percent"),false),(Request(0,1,true,"widget"),false),
    (Request(40,70,true,"widget","percent","source-total"),false),
    (Request(1,2,true,"selection","percent","bad-base"),false),
    (Request(1,2,true,"unrelated"),false),(new {widgetId="volume",mode="selection"},true),
    (new {widgetId="volume",mode="widget"},true),(new {widgetId="other"},true),
    (Request(1.5,2.25,true,"selection","percent","selection-sample"),false),
    (Request(1e12,1e12+1),false)
}){
    var error="";
    try { await app.Edit(JsonSerializer.SerializeToElement(request),remove); }
    catch(Exception e) when (e is InvalidDataException or InvalidOperationException){error=e.Message;}
    var w=app.Board.Widgets.Single();
    cases.Add(new{request,remove,error,selections=w.SelectionThresholds.Count,widget=w.WeatherThresholdPolicy is not null});
}
var copies=new List<object>();
foreach (string[] rows in new string[][]{ [" 31 ","","31"," 0042 "],["  "],["23","999"] }){
    var error="";object? result=null;
    try{result=await app.Copy(rows);}catch(InvalidDataException e){error=e.Message;}
    copies.Add(new {rows,error,result,text=app.TextCopied});
}
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new {cases,copies},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));

class Probe {
    public Board Board=new();
    public string TextCopied="";
    readonly object Settings=new();
    int Revision=1;
    public Task<object?> Edit(JsonElement a,bool remove)=>AnalyticsSaveSelectionWeatherAsync(a,default,remove);
    static string Text(JsonElement a,string k,int n,string d="")=>a.TryGetProperty(k,out var v)?v.GetString()!:d;
    static T AnalyticsArgument<T>(JsonElement a,string k)=>a.GetProperty(k).Deserialize<T>()!;
    static readonly JsonSerializerOptions Json=new();
    Run RequireAnalyticsRun(JsonElement a)=>new(Board,Source);
    Layout AnalyticsLayout(bool p)=>new(Board);
    Layout AnalyticsBusinessLayout(string k)=>new(Board);
    DashboardWeatherSelectionScope AnalyticsSelectionScope(Run r,DashboardWidgetSettings w)=>new(){SourceKey="active",SourceIdentity=new('A',64),InterpretationIdentity=new('B',64)};
    void AnalyticsStoreSelectionBoard(string b,bool p,Board board){Board=board;Revision++;}
    record Layout(Board Board) {
        public Board[] Boards=>[Board];
        public Layout Copy()=>new(JsonSerializer.Deserialize<Board>(JsonSerializer.Serialize(Board))!);
    }
    record Run(Board StoredBoard,Table Source){
        public Dictionary<string,Metadata> SelectionWeather=>new(){{"volume",new(true)}};
        public string BusinessView=>""; public string TechnicianKey=>"";
        public Saved Selection=>new();
    }
    record Saved{public Saved Copy()=>new();}
    record Metadata(bool CanEdit);
    public class BoardData {
        public string Id{get;set;}="demo";
        public List<DashboardWidgetSettings> Widgets{get;set;}=[new()];
        public object? SavedSelection{get;set;}
    }
    Table Source=new([]);
    record Table(string[][] Rows){ public (int? Index,string Name)? Column(string k)=>(0,"id"); }
    static Table AnalyticsSnapshot(Run r,JsonElement a)=>r.Source;
    static int[] AnalyticsStockRows(Run r,Table t,JsonElement a,string k,string key)=>Enumerable.Range(0,t.Rows.Length).ToArray();
    Probe Host=>this;
    Task SetClipboardAsync(string s){TextCopied=s;return Task.CompletedTask;}
    public Task<object?> Copy(string[] rows){
        Source=new(rows.Select(r=>new[]{r}).ToArray());TextCopied="";
        return AnalyticsCopyIdsAsync(JsonSerializer.SerializeToElement(new{}),default);
    }
    // SAVE
    // COPY
}
class Board:Probe.BoardData {}
class DashboardWidgetSettings{
    public string Id{get;set;}="volume";
    public string Kind{get;set;}="metric";
    public string Presentation{get;set;}="weather-volume";
    public List<DashboardSelectionThresholds> SelectionThresholds{get;set;}=new();
    public DashboardWeatherThresholdPolicy? WeatherThresholdPolicy{get;set;}
    public string StackedMode="volume";
    public int HistoryPeriodDays=7;
    public double ParetoThresholdPercent=80;
    public double? WarningValue{get;set;}
    public double? CriticalValue{get;set;}
    public double? TargetValue{get;set;}
    public bool LowerIsBetter{get;set;}
    // VALIDATE
}
record DashboardVolumeWeather(string State,string Title,string Explanation);
public class DashboardScopeFilter{
    public string Kind="", SourceKey="", Value="",Value2="";
    public bool Exclude=false,IncludeDescendants=false;
    public IEnumerable<string> Selections()=>[];
    public static List<DashboardScopeFilter> CopyList(List<DashboardScopeFilter> fs)=>new(fs);
    public static void ValidateList(List<DashboardScopeFilter> fs){if(fs.Count!=0) throw new InvalidDataException();}
}
// POLICY
