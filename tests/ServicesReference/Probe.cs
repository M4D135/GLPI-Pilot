// Compare published 6.3.1 services without connecting to a provider.
using GlpiPilot.Core;
using System.Text;
using System.Text.Json;
var settings = new TourServiceSettings {
    RoutingEndpoint="https://route.example.invalid/osrm",
    WeatherEndpoint="https://weather.example.invalid/v1/forecast"
};
var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args.Single()))!, Guid.NewGuid().ToString("N")+".json");
var defaults=TourServiceSettings.Load(path);
TourServiceSettings saved;
try { settings.Save(path); saved=TourServiceSettings.Load(path); }
finally { if(File.Exists(path))File.Delete(path); }
var cases=new List<object>();
foreach (var entry in new[] {
    ("https://example.invalid/path","driving"),("http://example.invalid:8000","bike-2_test"),
    ("https://example.invalid/?extra","car"),("https://example.invalid/#foo","car"),
    ("ftp://example.invalid","car"),("https://person@example.invalid","car"),
    ("",""),("","vélo"),("","road/1"),("",new string('x',40)),("",new string('x',41)) })
{
    var proposal = new TourServiceSettings { RoutingEndpoint=entry.Item1, RoutingProfile=entry.Item2 };
    string? failure=null;
    try{proposal.Validate();}catch(InvalidDataException e){failure=e.Message;}
    cases.Add(new {proposal,failure});
}
var cities=new CitySettings{Cities=new(){new(){Id=new string('1',32),Name="Paris",Latitude=48.85,Longitude=2.35}}};
var data=new ExtractionResult{Headers=new(){"ID","Titre","Statut"},Rows=new(){new[]{"42","Paris réseau","Nouveau"}},
    Complete=true,SourceUrl="https://source.example.invalid/glpi/front/ticket.php",ExtractedAt=DateTimeOffset.UnixEpoch};
var dashboard=new DashboardSettings();
var context=TourPlanningService.Prepare(CityDetectionService.Enrich(data,cities,dashboard),cities,dashboard,data.ExtractedAt);
var tour=ScheduledTourService.Create(context,new[]{0},"Essai",new DateOnly(2026,10,26),"Alice");
tour.TimeZoneId="UTC";
tour.Start=new(){Label="Dépôt privé",Latitude=48.8,Longitude=2.3};
var responses=new List<object>();
foreach(var mode in new[]{"route","weather","partial","empty","wrongDay","segment","range","denied","redirect"}) {
    var route=mode is "route" or "segment" or "range" or "denied" or "redirect";
    var body=route ? JsonSerializer.Serialize(new{code="Ok",routes=new[]{new{legs=mode=="segment"?Array.Empty<object>():new object[]{new {distance=mode=="range"?-1:1200,duration=600}}}}}) :
        JsonSerializer.Serialize(new{daily=new{time=new[]{mode=="wrongDay"?"2026-10-25":"2026-10-26"},weather_code=new[]{mode=="empty"?120:61},
         temperature_2m_min=new int?[]{mode=="weather"?4:null},temperature_2m_max=new[]{mode=="empty"?98:13},precipitation_probability_max=new[]{mode=="weather"?60:123}}});
    var mock=new Fake(body,mode=="redirect");
    using var client=new TourExternalServices(mock);
    object? result=null;
    string? failure=null;
    try {
        if(route){
            var leg=(await client.RouteAsync(tour,context,settings,mode!="denied")).RoadLegs.Single();
            result=new {leg.DistanceKm,leg.DurationMinutes};
        }else{
            var forecast=(await client.WeatherAsync(tour,context,settings,true)).Weather.Single();
            result=new {forecast.WeatherCode,forecast.MinimumCelsius,forecast.MaximumCelsius,forecast.RainProbabilityPercent};
        }
    } catch(Exception e) when (e is InvalidDataException or InvalidOperationException){failure=e.Message;}
    responses.Add(new{mode,body,request=mock.Url,result,failure});
}
if(tour.Weather.Count!=0 || tour.RoadLegs.Count!=0) throw new Exception("Mutation");
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{defaults,saved,cases,responses}));
sealed class Fake(string body,bool redirect) : HttpMessageHandler {
    public string? Url;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken cancel){
        if(Url!=null||message.Method!=HttpMethod.Get) throw new Exception("unexpected request");
        Url=message.RequestUri!.AbsoluteUri;
        return Task.FromResult(new HttpResponseMessage(redirect?System.Net.HttpStatusCode.Redirect:System.Net.HttpStatusCode.OK){
            Content=new StringContent(body,Encoding.UTF8,"application/json")});
    }
}
