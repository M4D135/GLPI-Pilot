// Test-only doubles for the portal and its dependencies. Check.ps1 appends
// the two unmodified production methods after verifying their source hash.
using System.Text.Json;
var results = new Dictionary<string,object>();
foreach (var scenario in new[]{"unchanged","body","author","date","confirmation","private","ambiguous","missing","mixed","discard","other","expired","user"})
    results.Add(scenario,await new Probe().Exercise(scenario));
File.WriteAllText(args.Single(),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));

sealed class Probe
{
    record Proof(string Token);
    record Context(string Event,string Date,string Author,string Anchor,string Confirmation,string Reserve="",bool Private=false);
    record RelaisAgentCitation(int Key,string TicketId,string Label,string Text,string Url,Context Context,bool VerifiedSolution=false);
    record RelaisConversation(string Audience,string Installation,string Profile,string Scope,long Revision,RelaisAgentCitation[] Citations);
    record EvidenceRow(string EventName,string Date,string Author,string Body,string Confirmation,string Visibility) {
        public string Event => EventName;
        public string Text => Body;
        public string Reserve => "";
        public bool VerifiedRemedy => false;
    }
    record Ticket(string Url,string Scope,EvidenceRow[] Evidence,string Reserve="");
    record Options(string PortalUrl="https://glpi.invalid/",string ActiveSourceId="id") {public Options Copy()=>this;}
    static class ObjectIdentity {public static string Installation(string s)=>s;}
    readonly HashSet<string> _workplacePreviews=new();
    Proof? _relaisActionProof=null;
    static string Text(JsonElement a,string k,int n)=>a.GetProperty(k).GetString()!;
    static bool Flag(JsonElement a,string k)=>a.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.True;
    static int NumberRelaisSource(RelaisAgentCitation s)=>s.Key;
    bool SessionLocked=>false;
    bool ConversationOnly=>false;
    bool RelaisOnline=>true;
    long Revision=>1;
    record View(string Active="tech");
    View OperatorView()=>new();
    Options Settings=>new();
    Probe Browser=>this;
    static Task<IDisposable> PauseTicketSearchIndexAsync(CancellationToken ct)=>Task.FromResult<IDisposable>(new MemoryStream());
    Task VerifyRelaisScopeAsync(Options o,string scope,CancellationToken ct)=>Task.CompletedTask;
    string scenario="";
    string Url(string id)=>Settings.PortalUrl+"front/ticket.form.php?id="+id;
    Task<Ticket> ReadRelaisLiveTicketAsync(Options o,string id,string scope,CancellationToken ct){
        var e=new EvidenceRow("Suivi","2026-03-11","B","Nouvelle bobine","OK","Publique");
        e=scenario switch {
            "author"=>e with {Author="C"}, "date"=>e with {Date="2026-03-12"},
            "confirmation"=>e with {Confirmation="Refus"}, "private"=>e with {Visibility="Privée"},
            "ambiguous"=>e with {Visibility="Ambiguë"}, "body"=>e with {Body="Autre texte"},
            "mixed" when id=="42"=>e with {Body="Autre texte"},_=>e
        };
        return Task.FromResult(new Ticket(Url(id),scope,scenario=="missing"?[]:[e]));
    }
    public async Task<object> Exercise(string test){
        scenario=test;
        var ctx=new Context("Suivi","2026-03-11","B","Nouvelle bobine","OK");
        var citations=new[]{"42","75"}.Select((id,i)=>new RelaisAgentCitation(i+1,id,"#"+id+" · Imprimante",ctx.Anchor,Url(id),ctx)).ToArray();
        SaveInterruptedRelais(new(test=="user"?"user":"tech",Settings.PortalUrl,"id","scope",Revision,citations),"abc",0);
        if(test=="expired")_lastInterrupted=_lastInterrupted! with { Expires=DateTimeOffset.UtcNow.AddSeconds(-1) };
        async Task<JsonElement> Call(object args)=>JsonSerializer.SerializeToElement(await RecoverRelaisAsync(JsonSerializer.SerializeToElement(args),default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var preview=await Call(new {requestId=test=="other"?"xyz":"abc",dropPreview=true});
        var result=await Call(new {requestId="abc",discard=test=="discard",confirmed=test!="discard"});
        var retry=await Call(new {requestId="abc",confirmed=true});
        return new {preview=preview.GetProperty("count").GetInt32(),result,retry=retry.GetProperty("count").GetInt32()};
    }
