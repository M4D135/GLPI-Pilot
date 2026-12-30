// Check.ps1 inserts the original journal writer, view, guards and registrations.
// The fake library knows ticket 42. File output is restricted to this temporary directory.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
var probe=new JournalProbe();
var value=await probe.Run();
// Normalize the sole nondeterministic field only after all guard checks.
var json=JsonSerializer.Serialize(value,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true});
File.WriteAllText(args.Single(),json.Replace(probe.TrialId,new string('a',32),StringComparison.Ordinal));

static class UpdateService {
    public static void EnsureNoLinks(string path) {
        if (!Path.GetFullPath(path).StartsWith(JournalProbe.RelaisJournalRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            || (Directory.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))) throw new IOException();
    }
}
static class RelaisJournalReview { public const string JournalFormat="glpi-aipilot-journal/1"; }
static class RelaisBench { public static JsonSerializerOptions Compact=new(); }
static class ObjectIdentity { public static string Key(string site,string kind,string id)=>id; }
static class TicketLibrary { public static Task<object?> GetAsync(string id,CancellationToken ct)=>Task.FromResult<object?>(id=="42"?new object():null); }

sealed class JournalProbe {
    internal static readonly string RelaisJournalRoot=Path.Combine(AppContext.BaseDirectory,"fixture");
    RelaisJournalRun? _relaisJournal;
    string _relaisJournalNotice="";
    bool SessionLocked,ConversationOnly,IsTestMode;
    static void Publish(string _,object value) {}
    readonly Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>> calls=new();
    void Register(string op,Func<JsonElement,CancellationToken,Task<object?>> fn)=>calls.Add(op,fn);
    internal string TrialId="";
    readonly CancellationTokenSource _lifetime=new();
    static class AppPaths { internal const string ApplicationVersion="6.4.0"; }
    static string RelaisBenchCommit()=>"fixture";
    static (bool Installed,string Name) RelaisModel()=>(false,"fixture");
    static dynamic OperatorView()=>new{Active="Technicien"};
    static dynamic DecisionStatus()=>new{Summary="fixture"};
    static Task<object?> ReviewRelaisJournalAsync(string folder)=>Task.FromResult<object?>(new {closed=true});
    // METHODS
    public async Task<object> Run(){
        // REGISTRATIONS
        async Task<object?> Call(string op,object? args=null){
            try{return await calls["relais.journal."+op](JsonSerializer.SerializeToElement(args??new{}),default);}
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException){return e.Message;}
        }
        async Task<object> Status(){
            var v=JsonSerializer.SerializeToElement(await Call("status"));
            return new{recording=v.GetProperty("recording").GetBoolean(),questions=v.GetProperty("questions").GetInt32(),
                 judged=v.GetProperty("judged").GetInt32(),last=v.GetProperty("last").ValueKind==JsonValueKind.Object};
        }
        var initial=await Status();
        await Call("start",new{name=" Essai "});
        var run=_relaisJournal??throw new InvalidOperationException("start");
        var id=TrialId=run.Id;
        if(id.Length<12||run.Name!="Essai"||!File.Exists(Path.Combine(run.Folder,RelaisJournalRun.Notice)))throw new InvalidOperationException("header");
        await Call("start",new{name="Autre"});
        if(!ReferenceEquals(run,_relaisJournal))throw new InvalidOperationException("duplicate");
        var started=await Status();
        var first=new JsonObject();var second=new JsonObject();
        run.Question("fixture",new JsonObject(),first);
        run.Question("fixture",new JsonObject(),second);
        var received=await Status();
        var marks=new List<object>();
        foreach(var request in new object[]{
            new{essai=id,number=1,verdict="inconnu"},
            new{essai=id,number=0,verdict="bonne"},
            new{essai=id,number=3,verdict="fausse"},
            new{essai="previous",number=1,verdict="bonne"},
            new{essai=id,number=1,verdict="bonne",expected="XYZ"},
            new{essai=id,number=1,verdict="bonne",expected="#1234567890"},
            new{essai=id,number=1,verdict="incomplete",expected="#42"},
            new{essai=id,number=1,verdict="bonne"},
            new{essai=id,number=2,verdict="fausse",expected="42002"}
        }) marks.Add(new {request,result=await Call("mark",request),status=await Status()});
        var target=new {essai=id};
        var protectedDelete=await Call("delete",target);
        await Call("stop");
        var closed=await Status();
        var repeatedStop=await Call("stop");
        var wrongId=await Call("delete",new{essai="other"});
        var missingId=await Call("delete");
        SessionLocked=true;var locked=await Call("status");SessionLocked=false;
        IsTestMode=true;var demo=await Call("status");IsTestMode=false;
        ConversationOnly=true;var requester=await Call("status");ConversationOnly=false;
        await Call("delete",target);
        var deleted=await Status();
        return new{initial,started,received,first,second,marks,protectedDelete,closed,repeatedStop,wrongId,missingId,locked,demo,requester,deleted};
    }
}
// WRITER
