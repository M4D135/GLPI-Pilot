// Compare the runtime methods with an in-memory table and an injected receipt.
// Never read a profile, write a cache, start a browser or contact a service.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
var probe=new Probe();
var cells=new List<object>();
foreach (var input in new object[]{
    new {revision=7},new {revision=7,row=1},new {revision=7,column=2},
    new {revision=7,row=-1},new {revision=7,column=6},new {revision=7,row=8},
    new {revision=6},new {},new {revision=7,row=0.25}
}.Concat(Enumerable.Range(0,3).SelectMany(r=>Enumerable.Range(0,6).Select(c=>(object)new {revision=7,row=r,column=c})))) {
    var request=JsonSerializer.SerializeToElement(input);
    object? answer=null;
    string error="";
    try {answer=await probe.Cell(request);} catch (Exception e) when (e is InvalidDataException or InvalidOperationException){error=e.Message;}
    cells.Add(new { request,answer,error });
}
var settings=new DashboardSettings();
var roles=new List<object>();
foreach (var headers in new string[][]{Probe.Headers,["Ticket > Général > ID","Titre","Titre (2)","Demandeur - ID","Lieu - Ville"],["Numéro du ticket","Statut","Date de clôture"]}){
    foreach (var target in new[]{"","ID","numéro DU Ticket","absent"}){
        settings.ColumnMappings.Clear();
        if(target!="")settings.ColumnMappings.Add("id",target);
        roles.Add(new{headers,target,roles=DashboardService.ResolveColumns(headers,settings)});
    }
}
var values=new List<object>();
void Cases(string role,params string[] samples){
    foreach(var raw in samples)values.Add(new{role,raw,culture=settings.NumberCulture,dates=settings.DateCulture,zone=settings.SourceTimeZone,
       separators=settings.MultiValueSeparators,result=Probe.Interpret(raw,role,settings)});
}
foreach (var culture in new[]{"fr-FR","en-GB","de-DE","en-US","invariant"}){
    settings.NumberCulture=culture;
    Cases("satisfaction","0","+5,6","12,34,567","1 423,5","1.234,56","1.5","2e-6","-0,0"," 1\u00a0234 ","1e12345","NaN","1E+18","1e-4",".125","1.","1,003","1 2","-1,");
}
Cases("group","A;B;A","Groupe X | groupe x<br>Équipe 2","A,B","a|b","N/A; non attribué;0","A  B;\r\nA B");
settings.MultiValueSeparators=",;";
Cases("assignee","N/A; Luc;LUC, Bob","A\nB","A | B");
foreach (var culture in new[]{"fr-FR","en-GB","en-US","invariant"}){
    settings.DateCulture=culture;
    Cases("created","02/01/2025","30-12-2026 9:27","2025-01-03T11:04:00Z","2025-01-03 14:04:00+0300","2025-01-03T11:04:00.151","01/02/2025 9:30 PM","15 janvier 2025","15 May 2025 8:45","1888-01-01","2024-02-29","2025-02-29","-");
}
settings.DateCulture="fr-FR";settings.SourceTimeZone="Europe/Paris";
Cases("due","2026-03-29 02:35","2026-10-25 02:45","2025-12-15 14:00","2025-07-14 08:42","2025-07-14T08:42:00Z");
var cache=probe.States();
var output=new {cells,roles,values,cache};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(output,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true,NewLine="\n"}));
record DashboardRole(string Key,string Label,string[] Aliases);
record DashboardColumn(string Role,string Label,int? Index,string Header,string State);
class DashboardSettings{
    public Dictionary<string,string> ColumnMappings=new();
    public Dictionary<string,Dictionary<string,string>> ValueDictionaries=new();
    public string MultiValueSeparators=";\n|",SourceTimeZone="",DateCulture="fr-FR",NumberCulture="fr-FR";
}
static class DashboardService{
    // ROLES
    // RESOLVE
    // SPLIT
    // PARSE
    // NORMAL
    // DATE
}
class Probe{
    static readonly JsonSerializerOptions Json=new();
    const long Revision=7;
    public static readonly string[] Headers=["ID","Titre","Statut","Date d'ouverture","Attribué à - Groupe","Autre"];
    private record Table(IReadOnlyList<string> Headers,List<string[]> Rows,DateTimeOffset ExtractedAt);
    private static Table RequireResult()=>new(Headers,[
        ["31","Essai","Nouveau","2026-01-02","Bleu;Bleu;Vert","🎫"],
        ["32","", "Clos","2026-03-03T11:08:00Z","Nord<br>Sud","Test"],
        ["33","Suite","En attente","invalide","N/A",""]],DateTimeOffset.UnixEpoch);
    static readonly (DashboardSettings Dashboard, bool Dummy) EffectiveSettings=(new(),false);
    private const bool IsHistorical=false;
    public Task<object?> Cell(JsonElement a)=>CellAsync(a,default);
    public static string Interpret(string v,string r,DashboardSettings s)=>InterpretCell(v,r,s,TimeSpan.Zero);
    // ARG
    // CELL
    // INTERPRET
    private record LastSourceCacheEntry(string SourceKind,string FileName,string Title,string SourceUrl,
        DateTimeOffset ExtractedAt,DateTimeOffset SavedAt,int Rows,int Columns,bool Complete);
    private static class SourceCache{
        public static LastSourceCacheEntry? Entry;
        public static LastSourceCacheEntry? Describe()=>Entry;
    }
    private static class LastSourceCacheStore{public static bool IsStorageError(Exception e)=>false;}
    private static class AppPaths{public static string SafeError(Exception e)=>throw e;}
    private bool IsTestMode,IsCachedSource,_cachedRecovered;
    private LastSourceCacheEntry? _activeCachedEntry;
    private string _cacheError="";
    public object[] States(){
        var values=new List<object>{SourceCacheState()};
        SourceCache.Entry=new("file","source.csv","source.csv","",DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch,3,6,false);
        values.Add(SourceCacheState());
        IsTestMode=true;values.Add(SourceCacheState());IsTestMode=false;
        IsCachedSource=true;values.Add(SourceCacheState());
        _activeCachedEntry=SourceCache.Entry;_cachedRecovered=true;values.Add(SourceCacheState());
        SourceCache.Entry=null;values.Add(SourceCacheState());
        return values.ToArray();
    }
    // STATE
}
