// Check-Memory.ps1 inserts the original preview, confirmation and refusal logic.
// The fixture replaces SQLite, caller identity and pending proposals.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
var fixture = new Fixture();
var output = await fixture.Run();
File.WriteAllText(args.Single(),JsonSerializer.Serialize(output,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}));

record RelaisMemoryItem(string Id, string Text, bool IsActive, DateTimeOffset CreatedAt)
{
    internal const string Vocabulary="vocabulaire", Solution="solution", Correction="correction";
    internal string Kind=>Vocabulary;
    internal bool Works=>false;
}
record RelaisProposal(RelaisMemoryItem Item);
sealed class RelaisMemoryRefusedException(string reason):Exception(reason);
static class RelaisMemoryRules {
    internal static string Identity(RelaisMemoryItem item)=>item.Id;
    // LABEL
}
// LIMITS
// PREVIEW
sealed class Fixture {
    readonly ConcurrentDictionary<string,RelaisErasure> _relaisErasures=new();
    static bool SessionLocked=>false;
    static string RelaisMemoryOwner()=>"fixture";
    static string RelaisMemorySpace()=>"fixture";
    static bool IsMine(RelaisMemoryItem item,string owner)=>true;
    static int Withdraw(Func<RelaisMemoryItem,bool> match)=>0;
    static RelaisMemoryItem ItemOf(RelaisProposal p)=>p.Item;
    static class RelaisMemory {
        internal static Task<int> ForgetAsync(string key,CancellationToken ct)=>Task.FromResult(2);
    }
    // METHODS
    public async Task<object> Run() {
        var now=DateTimeOffset.UtcNow;
        var rows=Enumerable.Range(0,34).Select(i=>new RelaisMemoryItem("v"+i,"exemple",i!=1,now.AddDays(-i))).ToArray();
        JsonElement View(int count,bool all,DateTimeOffset at) => JsonSerializer.SerializeToElement(
            PreviewView(new(Guid.NewGuid().ToString("N"),rows.Take(count).ToArray(),at),all,[],[]));
        object Fields(JsonElement v) {
            var items=v.GetProperty("items").EnumerateArray().ToArray();
            return new {all=v.GetProperty("all").GetBoolean(),total=v.GetProperty("total").GetInt32(),
                unreadable=v.GetProperty("unreadable").GetInt32(),shown=items.Length,
                current=items.Count(i=>i.GetProperty("current").GetBoolean()),
                pending=items.Count(i=>i.GetProperty("pending").GetBoolean()),
                vocabulary=items.All(i=>i.GetProperty("label").GetString()=="Vocabulaire")};
        }
        async Task<object?> Forget(JsonElement v,bool confirmed) {
            var request=JsonSerializer.SerializeToElement(new{token=v.GetProperty("token").GetString(),confirmed});
            try{return await RelaisMemoryForgetAsync(request,default);}
            catch(Exception e) when(e is InvalidOperationException or RelaisMemoryRefusedException){return e.Message;}
        }
        var active=View(2,false,now+RelaisMemoryThresholds.PreviewLife);
        var all=View(rows.Length,true,now+RelaisMemoryThresholds.PreviewLife);
        var refused=await Forget(active,false);
        var accepted=await Forget(active,true);
        var repeated=await Forget(active,true);
        var expired=await Forget(View(2,false,now.AddMinutes(-1)),true);
        return new{seconds=(int)RelaisMemoryThresholds.PreviewLife.TotalSeconds,selected=Fields(active),all=Fields(all),refused,accepted,repeated,expired};
    }
}
