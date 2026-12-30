// The test supplies an in-memory catalogue, interruptible job and profile.
// Check.ps1 inserts the registration bodies from the pinned 6.4 source.
using System.Text.Json;
var probe = new GuideProbe();
var result = await probe.Run();
File.WriteAllText(args.Single(), JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}));

sealed class GuideProbe {
    record Item(string Id,bool Enabled,string Analysis="");
    record RelaisDocumentPassage(string Id,string Location,string Text);
    static class RelaisDocumentLimits { public const int Passages=10000; }
    static object DocumentView(Item item)=>new {item.Id};
    static Task<IReadOnlyList<RelaisDocumentPassage>> PassagesFor(string id){
        var rows=Enumerable.Range(1,43).Select(i=>new RelaisDocumentPassage(
            $"{id}:{i:D5}", i==43?"Ligne 85":$"Lignes {i*2-1}–{i*2}", $"Modem {i}")).ToArray();
        return Task.FromResult<IReadOnlyList<RelaisDocumentPassage>>(rows);
    }
    Task<IReadOnlyList<RelaisDocumentPassage>> PassagesAsync(string id,CancellationToken ct)=>PassagesFor(id);
    sealed class RelaisDocumentJob{
        internal List<string> Waiting=[];
        internal string Priority="";
        internal CancellationTokenSource Cancellation=new();
        internal Task Completion => Cancellation.IsCancellationRequested?Task.CompletedTask:Task.Delay(Timeout.Infinite,Cancellation.Token);
    }
    readonly object _relaisDocumentsGate=new();
    RelaisDocumentJob? _relaisDocumentsJob;
    readonly Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>> calls=new();
    static string Id(char c)=>new(c,32);
    readonly Item[] data=[new(Id('a'),true),new(Id('b'),true),new(Id('c'),true),new(Id('d'),false)];
    GuideProbe RelaisDocuments=>this;
    Task<Item[]> ListAsync(CancellationToken ct)=>Task.FromResult(data);
    Task<Item?> GetAsync(string id,CancellationToken ct)=>Task.FromResult(data.FirstOrDefault(x=>x.Id==id));

    void StartDocumentJob(string[] files,string[] ids)=>_relaisDocumentsJob=new(){Waiting=ids.ToList()};
    static void RequireRelaisDocuments(){}
    static void PublishDocumentProgress(){}
    static void CancelDocumentStep(CancellationTokenSource c)=>c.Cancel();
    void Register(string op,Func<JsonElement,CancellationToken,Task<object?>> fn)=>calls.Add(op,fn);
    public async Task<object> Run(){
        // REGISTRATIONS
        async Task<object?> Call(string op,string id=""){
            try{return await calls["relais.documents."+op](JsonSerializer.SerializeToElement(new {id}),default);}
            catch(Exception e) when (e is InvalidOperationException or InvalidDataException){return e.Message;}
        }
        var missing=await Call("process",Id('e'));
        var disabled=await Call("process",Id('d'));
        var start=await Call("process");
        var job=_relaisDocumentsJob!;
        var busy=await Call("process");
        var size=job.Waiting.Count;
        var first=await Call("priority",Id('b'));
        var second=await Call("priority",Id('c'));
        var choice=job.Priority;
        var invalid=await Call("priority",Id('d'));
        var cancel=await Call("cancel");
        var stopped=job.Cancellation.IsCancellationRequested;
        var repeated=await Call("cancel");
        var id=Id('a');
        var reads=new List<object>();
        foreach(var request in new object[]{
            new {id},new {id,offset=40,passageId=""},new {id,offset=10000},
            new {id,offset=3,passageId=id+":00042"},new {id,passageId=Id('b')+":00001"},
            new {id,passageId=id+":00044"},new {id,passageId=id+":00001",offset=-1},
            new {id,offset=10001},new {id,offset="2"},new {id,passageId=true},
            new {id,passageId=new string('x',81)},new {id=Id('e')}
        }){
            object? expected;
            try{expected=await calls["relais.documents.read"](JsonSerializer.SerializeToElement(request),default);}
            catch(InvalidDataException e){expected=e.Message;}
            catch(InvalidOperationException){expected="InvalidOperationException";}
            reads.Add(new {request,expected});
        }
        return new {missing,disabled,start,busy,size,first,second,choice,invalid,cancel,stopped,repeated,reads};
    }
    // METHODS
}
