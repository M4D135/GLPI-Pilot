// Compare the published dashboard diagnostics and display preferences on fictitious rows.
using System.Text.Json;
using System.Globalization;
using GlpiPilot.Core;
var at=new DateTimeOffset(2026,10,26,12,0,0,TimeSpan.Zero);
var data=new ExtractionResult{
    ExtractedAt=at,Complete=true,ExpectedTotal=5,
    Headers=new(){"ID","Titre","Statut","Date de création","Dernière modification","Date de résolution","Date de clôture","Lieu","Attribué à - Technicien","Libre"},
    Rows=new(){
        new[]{"41","A","Nouveau","2026-10-25","2026-10-26","","","Paris","Alice; Bruno | alice","Champ"},
        new[]{"0041","B","En attente","2026-10-26 13:15","2026-10-24","2026-10-25","2026-10-24","Lyon","",""},
        new[]{"xx","","Étrange","impossible","","","","","Alice<br>Bob",""},
        new[]{"72","Note","Clos","2026-10-25","","","","","",""},
        new[]{"72","Note","Clos","2026-10-25","","","","","",""}
    }
};
var cfg=new DashboardSettings();
var quality=DataQualityService.Analyze(data,cfg);
var profiles=new List<object>();
foreach (var input in new PreviewColumnPreference[][]{
    [],
    [new(){ SourceIndex=2,DisplayIndex=0,Width=36,Visible=false }, new(){ SourceIndex=2,DisplayIndex=2,Width=300 },new(){SourceIndex=1,DisplayIndex=-2,Width=2500,AutoWidth=true},new(){SourceIndex=32}],
    [new(){SourceIndex=1,DisplayIndex=0,Visible=false},new(){ SourceIndex=2,DisplayIndex=1,Visible=false},new(){SourceIndex=0,DisplayIndex=2,Visible=false}]
})profiles.Add(new {input,output=PreviewViewPreferences.Normalize(input,3)});
var interpretation=new List<object>();
foreach(var (kind,value) in new[]{("assignee","Alice; Bruno | alice"),("group","Jean<br/>Sophie;Aucun"),("created","2026-10-25"),("updated","impossible"),("satisfaction","4,5"),("title","Exercice"),("text","")})
    interpretation.Add(new{kind,value,expected=InterpretCell(value,kind,cfg,TimeSpan.Zero)});
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{data.Headers,data.Rows,quality.Columns,quality.IssueCount,
    issues=quality.Issues.Select(v=>new{v.Kind,v.Field,v.Row}),fingerprint=PreviewViewPreferences.Fingerprint(data.Headers),
    families=data.Headers.Select(DataObjectIdentity.Family),profiles,interpretation}));
// Exact body of PilotApplication.Records.InterpretCell from the pinned 6.3.1.
static string InterpretCell(string value, string role, DashboardSettings settings, TimeSpan offset)
    {
        if (value.Length == 0) return "Non renseigné";
        if (role is "created" or "updated" or "resolved" or "closed" or "due") return DashboardService.TrySourceDate(value, settings, offset, out var date) ? date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "Date non interprétable";
        var normalized = settings.ValueDictionaries.TryGetValue(role, out var dictionary) ? dictionary.GetValueOrDefault(value, value) : value;
        if (role is "assignee" or "group") return string.Join(" | ", DashboardService.SplitTechnicianNames(normalized, settings.MultiValueSeparators));
        if (role == "satisfaction") return DashboardService.TrySourceNumber(normalized, settings, out var number) ? number.ToString(CultureInfo.InvariantCulture) : "Nombre non interprétable";
        return normalized;
    }
