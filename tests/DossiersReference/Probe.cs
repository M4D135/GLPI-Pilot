// Compare the published workplace state on synthetic ticket identities.
using System.Text.Json;
using GlpiPilot.Core;
const string site="https://glpi.invalid/support/";
TicketReference Ref(int id)=>new(id.ToString(),site+"front/ticket.form.php?id="+id);
var state=new WorkplaceDocument();
var changes=new List<object>();
foreach (var id in Enumerable.Range(1,12).Concat([1,13,5,14])){
    var current=WorkplaceStore.Remember(state,Ref(id),"\tPoste "+id+"\n");
    current.LastOpenedAt=DateTimeOffset.UnixEpoch.AddSeconds(changes.Count+1);
    changes.Add(new {id,key=current.Key,title=current.Title,active=state.ActiveTicketKey,opened=state.OpenTicketKeys.ToArray()});
}
var moves=new List<object>();
foreach(var t in state.Tickets.Take(5))t.QueueOrder=int.Parse(t.Id)%3;
foreach(var (id,dir) in new[]{(3,-1),(2,1),(4,-1),(4,1),(1,0),(6,1),(5,1)}) {
    WorkplaceStore.MoveQueue(state,WorkplaceStore.TicketKey(Ref(id)),dir);
    moves.Add(new{id,dir,order=state.Tickets.Take(6).Select(t=>t.QueueOrder).ToArray()});
}
object Preferences(WorkplaceDocument raw){
    var d=WorkplaceStore.Validate(raw);
    return new{d.ActiveWorkspace,d.DefaultSection,d.FavoriteSections,d.SectionOrder,d.DayScope,d.DaySearch,d.DaySelectedKey,d.DesktopReminders,d.GroupTimelineByDay};
}
var standard=Preferences(new());
var prefs=Preferences(new(){ActiveWorkspace=" personal ",DefaultSection=" overview ",FavoriteSections=["dates"," dates ","Dates"],SectionOrder=["b"," a ","b"],DayScope=8, DaySearch=" VPN ",DaySelectedKey=" dossier ",DesktopReminders=false,GroupTimelineByDay=false});
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{changes,moves,standard,prefs})+"\n");
