// Isolate the actual 6.4 guards and baskets. No browser, profile, filesystem or GLPI server.
using System.Text.Json;
var commands = File.ReadAllLines(args[0]);
if (commands.Length != 537 || commands.Distinct().Count() != 537) throw new InvalidDataException();
var checks = new List<object>();
foreach (bool cache in new[] {false,true}) {
    var p = new Probe { IsCachedSource=cache, IsFileSource=!cache };
    var refused = new List<string>();
    string? error=null;
    foreach (var op in commands) {
        try { p.Allow(op); }
        catch(InvalidOperationException e) {
            if(error!=null && error!=e.Message) throw;
            error=e.Message;
            refused.Add(op);
        }
    }
    if (refused.Count==0) throw new InvalidDataException();
    checks.Add(new {cache,refused,error});
}
var baskets=new List<object>();
foreach (bool test in new[] {false,true}) {
    var p=new Probe();
    foreach (object step in new object[] {
        new {},new {revision=7,rows=new[]{2,0,2}},new {revision=7,rows=new[]{1}},
        new {revision=7,rows=new[]{3}},new {revision=7,rows=new[]{-1}},new {revision=6,rows=new[]{0}},
        new {rows=new[]{0}},new {clear=true}, new {revision=7,rows=new[]{0,2},clear=true}
    }) {
        var request=JsonSerializer.SerializeToElement(step);
        object? result=null;
        string error="";
        try { result=p.Basket(request,test); }
        catch(Exception e) when (e is InvalidDataException or InvalidOperationException) {error=e.Message;}
        baskets.Add(new {test,request,result,error,after=p.Basket(JsonSerializer.SerializeToElement(new {}),test)});
    }
}
File.WriteAllBytes(args[1],JsonSerializer.SerializeToUtf8Bytes(new {checks,baskets},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
class Probe {
    public bool IsFileSource;
    public bool IsCachedSource;
    private readonly HashSet<int> _fileRecordBasket=new(), _testRecordBasket=new();
    private const long Revision=7;
    static readonly JsonSerializerOptions Json=new();
    private sealed record Table(List<string[]> Rows);
    private static Table RequireResult()=>new([["1"],["2"],["3"]]);
    public object Basket(JsonElement a,bool test)=>test?TestRecordBasket(a):FileRecordBasket(a);
    public void Allow(string operation) { EnsureCachedSourceOperationAllowed(operation); EnsureSourceOperationAllowed(operation); }
    // COMMON
    // REASON
    // FILE
    // CACHE
    // TEST
}
