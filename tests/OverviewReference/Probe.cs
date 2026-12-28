using GlpiPilot.Core;
using System.Text.Json;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
using var sample = JsonDocument.Parse(File.ReadAllBytes(args[0]));
var day = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero);
var data = new ExtractionResult {
    Headers = sample.RootElement.GetProperty("Headers").Deserialize<List<string>>()!,
    Rows = sample.RootElement.GetProperty("Rows").Deserialize<List<string[]>>()!,
    Complete = true, ExtractedAt = day
};
var reports = new[] {day.AddHours(8), day.AddHours(17),day.AddHours(17).AddSeconds(1), day.AddDays(8)}.
    Select(time => new Compare(data,time).Report());
File.WriteAllBytes(args[3],JsonSerializer.SerializeToUtf8Bytes(new Exercise().Agenda(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
File.WriteAllBytes(args[2],JsonSerializer.SerializeToUtf8Bytes(new Exercise().Report(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
File.WriteAllBytes(args[1],JsonSerializer.SerializeToUtf8Bytes(reports, new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
File.WriteAllBytes(args[4],JsonSerializer.SerializeToUtf8Bytes(new Personal().Run(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
sealed class Personal {
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private WorkplaceDocument current = new();
    public Personal(){
        WorkplaceStore.Remember(current,new TicketReference("4","https://simulation.glpi-pilot.invalid/front/ticket.form.php?id=4"),"Fictif");
    }
    private WorkplaceDocument WorkDocument()=>current;
    private PersonalTicket WorkPersonal(JsonElement a)=>current.Tickets.Single();
    /* HELPERS */
    private void Apply(JsonElement a) {
        /* PATCH */
        current=WorkplaceStore.Validate(doc);
    }
    public IEnumerable<object> Run() {
        object[] actions = [
            new {notes="  Note\r\nN° 4 📝  ",reminderAt="",snoozedUntil="",pinned=true,queued=true,offline=false,snoozeReason="",checklist=new[]{new {text="  Tester  ",done=true}}},
            new {reminderAt="2024-03-05T13:00:00Z",reminderContact="  Alex Exemple  ",reminderZone="Europe/Paris"},
            new {acknowledge=true},
            new {reminderAt="2024-03-05T14:00:00+01:00"},
            new {reminderAt="2024-03-06T10:00:00Z",snoozedUntil="2024-03-05T08:30:00Z",snoozeReason="  Attente  "},
            new {queued=false,reminderAt="",snoozedUntil=(string?)null},
            new {notes="Refus",reminderAt="invalide"},new {notes="Refus",pinned="non"},
            new {notes="Refus",checklist=Enumerable.Range(1,41).Select(i=>new{text="Suite",done=false})},
            new {notes="Refus",snoozeReason="a\0b"},
            new {notes="Refus",reminderAt="2024-03-05T13:00:00Z",reminderContact=new string('x',151)},
            new {position=new {sectionKey="  simulation-timeline  ",type="  Suivi  ",search="  atelier  ",pageIndex=2,rowIndex=0,scrollOffset=23.5,viewMode=1,from="2024-03-01T00:00:00"}},
            new {position=new {pageIndex=21}},new {position=new {rowIndex=-2}},new {position=new {scrollOffset=-1}},new {position=new {viewMode=2}},
            new {position=new {author="Test\tchamp"}},
            new {position=new {sectionKey="simulation-fields",wholeTicketSearch=" test ",to="2024-03-12T00:00:00"}}
        ];
        foreach(var action in actions){
           var input=JsonSerializer.SerializeToElement(action,Json);string error="";
           try {
              if(input.TryGetProperty("position",out var position)){
                 var doc=current.Copy(); doc.Tickets.Single().ReadingPosition=Read<TicketReadingPosition>(position);current=WorkplaceStore.Validate(doc);
              }else Apply(input);
           }catch(InvalidDataException ex){error=ex.Message;}
           var p=current.Tickets.Single();
           yield return new {input,error,state=new {p.Notes,p.Pinned,p.QueueOrder,p.Checklist,p.ReminderContact,p.ReminderZone,acknowledged=p.ReminderAcknowledgedAt.HasValue,
           reminder=p.ReminderAt?.ToUnixTimeSeconds(),snooze=p.SnoozedUntil?.ToUnixTimeSeconds(),p.SnoozeReason,p.ReadingPosition}};
        }
    }
}
sealed class Compare(ExtractionResult data, DateTimeOffset instant)
{
    private readonly ExtractionResult Result = data;
    private const long Revision=23;
    private sealed class Options { public DashboardSettings Dashboard {get;} = new(); }
    private readonly Options Settings = new();
    private Options EffectiveSettings => Settings;
    private ExtractionResult RequireResult() => Result;
    private TechnicianWorkloadSnapshot WorkWorkload(CancellationToken ct) => TechnicianWorkloadService.Calculate(Result,Settings.Dashboard,referenceTime:instant,ct:ct);
    private int[] WorkScopeRows(JsonElement args,CancellationToken ct) => Enumerable.Range(0,Result.Rows.Count).ToArray();
    private static string Text(JsonElement args,string field,int length) => args.GetProperty(field).GetString()!;
    public object Report() {
        var summary=JsonSerializer.SerializeToElement(WorkOverview(default,default));
        var token=summary.GetProperty("token").GetString();
        var rows = _workOverviewSelection!.Rows.Keys.ToDictionary(key=>key,key=>WorkOverviewRows(JsonSerializer.SerializeToElement(new{token,key})));
        string Error(string key, string supplied) {
            try { WorkOverviewRows(JsonSerializer.SerializeToElement(new{token=supplied,key}));return "missing"; }
            catch(InvalidOperationException e){return e.Message;}
            catch(InvalidDataException e){return e.Message;}
        }
        return new { instant=instant.ToString("yyyy-MM-dd HH:mm:ss"),rows,
            priority=summary.GetProperty("priority").EnumerateArray().Select(p=>new{rowIndex=p.GetProperty("rowIndex"),reasons=p.GetProperty("reasons")}).ToArray(),
            stale=Error("active","expired"), unknown=Error("other",token!) };
    }
    /* OVERVIEW */
}
sealed class Exercise
{
    private sealed class Options { public DashboardSettings Dashboard {get;} = new(); }
    private readonly Options EffectiveSettings = new();
    private readonly Options _simulationLiveSettings = new();
    private readonly Dictionary<int,TicketReference> _simulationReferences = new();
    private readonly Dictionary<string,int> _simulationRows = new();
    private readonly Dictionary<string,TicketDetailResult> _simulationDetails = new();
    private readonly ExtractionResult _simulationLiveData=CreateDemo(new DateTime(2024,3,1));
    private ExtractionResult RequireResult()=>_simulationLiveData;
    private static void WorkValidateReference(TicketReference t){if(new Uri(t.Url).Host!="simulation.glpi-pilot.invalid")throw new InvalidDataException();}
    private object Selected(int index) {
        var ct=CancellationToken.None;
        var columns=DashboardService.ResolveColumns(_simulationLiveData.Headers,EffectiveSettings.Dashboard);
        /* SEED */
        var fields=detail.Sections[0];
        var timeline=detail.Sections[1];

        string Check(string current){
            var a=JsonSerializer.SerializeToElement(new{tabKey=current});
            try {
                /* TAB */
                return "accepted";
            }catch(InvalidOperationException e){return e.Message;}
        }
        return new {index, detail.Title, fields=fields.Data.Rows.Count, timeline.Data.Headers,timeline.Data.Rows,
             tabs=detail.Tabs.Select(t=>new{t.Key,t.Name,t.Loaded,check=Check(t.Key)}),missing=Check("no-such-tab")};
    }
    private static string Text(JsonElement a,string key,int n)=>a.GetProperty(key).GetString()!;
    public object Report(){
        for(int i=0;i<60;i++){
            string id=(i+1).ToString(CultureInfo.InvariantCulture);
            var ticket=new TicketReference(id,"https://simulation.glpi-pilot.invalid/front/ticket.form.php?id="+id);
            _simulationReferences.Add(i,ticket);_simulationRows.Add(WorkplaceStore.TicketKey(ticket),i);
        }
        return new[]{0,1,2,3,4,5,7,59}.Select(Selected).ToArray();
    }
    private sealed record Place(int Row,string Location) {
        public string SiteId => "";
        public CalendarTicketReference Reference(){
            var id=(Row+1).ToString(CultureInfo.InvariantCulture);
            var url="https://simulation.glpi-pilot.invalid/front/ticket.form.php?id="+id;
            return new(){Key=WorkplaceStore.TicketKey(new TicketReference(id,url)),Id=id,Installation="simulation.glpi-pilot.invalid",Url=url};
        }
    }
    private Place[] CalendarCatalog(CancellationToken ct)=>_simulationLiveData.Rows.Select((r,i)=>new Place(i,r[19])).ToArray();
    public object Agenda(){
        var ct=CancellationToken.None;
        var people=TechnicianDashboardService.Detect(_simulationLiveData,EffectiveSettings.Dashboard,ct).Technicians.ToArray();
        var entries=new List<CalendarIntervention>();
        var today=new DateTime(2024,3,1);
        /* AGENDA */
        object Range(int lower,int upper){
            var from=today.AddDays(lower);var to=today.AddDays(upper);
            var paris=TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
            var list=InterventionCalendarService.Expand(entries,TimeZoneInfo.ConvertTimeToUtc(from,paris),TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1),paris));
            return new{from=from.ToString("yyyy-MM-dd"),to=to.ToString("yyyy-MM-dd"),summary=InterventionCalendarService.Summarize(list),
              rows=list.OrderBy(e=>e.StartLocal).ThenBy(e=>e.Title,StringComparer.Ordinal).Select(e=>new{e.Title,e.StartLocal,e.EndLocal,e.State,e.ParticipantKeys,ticket=e.Tickets.FirstOrDefault()?.Id})};
        }
        return new[]{Range(0,7),Range(-9,29),Range(4,4),Range(0,0)};
    }
    /* DATA */
    /* DETAIL */
}
