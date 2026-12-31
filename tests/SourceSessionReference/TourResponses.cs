using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TourResponses
{
    const string Address="https://visites.invalid/api/";
    // An in-process HttpMessageHandler is the only transport. No listener or DNS.
    sealed class Capture(string body):HttpMessageHandler
    {
        public readonly List<string> Calls=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var target=req.RequestUri!.AbsoluteUri;
            if(req.Method!=HttpMethod.Get||!target.StartsWith(Address.TrimEnd('/'),StringComparison.Ordinal)
                ||req.Content is not null||req.Headers.Authorization!=null||req.Headers.Contains("Cookie"))throw new InvalidDataException("Unexpected transport");
            Calls.Add(target);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")});
        }
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var cities=f.App.Settings.Cities;
        cities.Enabled=true;cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=new string('a',32),Name="Alpha",Latitude=45,Longitude=3},
                       new CityDefinition{Id=new string('b',32),Name="Beta",Latitude=46,Longitude=4}];
        var data=SessionFixture.Data();
        data.SourceUrl=data.Provenance.RequestedUrl="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
        data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
        data.Rows=[["41","Alpha","Nouveau","","Test Un"],["42","Beta","Clos","","Test Un"]];
        data.ExpectedTotal=2;
        data.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
        var settings=f.App.Settings.Dashboard;
        var ctx=TourPlanningService.Prepare(CityDetectionService.Enrich(data,cities,settings),cities,settings,data.ExtractedAt);
        var tour=ScheduledTourService.Create(ctx,[0,1],"Secret entretien",new DateOnly(2026,3,26),"Test Un");
        tour.Start=new(){Label="Maison",Latitude=43,Longitude=2};
        var endpoints=new TourServiceSettings{RoutingEndpoint=Address,WeatherEndpoint=Address};
        var calls=new List<object>();
        async Task Step(bool route,string body)
        {
            var transport=new Capture(body);
            using var provider=new TourExternalServices(transport);
            JsonArray? result=null;string error="";
            try{
                var copy=route?await provider.RouteAsync(tour,ctx,endpoints,true,default)
                              :await provider.WeatherAsync(tour,ctx,endpoints,true,default);
                var value=JsonSerializer.SerializeToNode(copy,PilotApplication.Json)!;
                result=value[route?"roadLegs":"weather"]!.AsArray();
                foreach(var row in result){
                    var stamp=row!["retrievedAt"]!.GetValue<DateTimeOffset>();
                    if(stamp==default)throw new IOException("Missing stamp");
                    row["retrievedAt"]="<time>";
                    foreach(var k in new[]{"fromStop","toStop","stopId"}){
                        if(row[k] is not JsonNode node||node.GetValue<string>()=="start") continue;
                        var pos=tour.Stops.FindIndex(s=>s.Id==node.GetValue<string>());
                        if(pos<0)throw new IOException("Unknown stop");
                        row[k]="stop-"+pos;
                    }
                }
            }catch(InvalidDataException ex){error=ex.Message;}
            if(tour.Weather.Count+tour.RoadLegs.Count!=0) throw new IOException("Draft changed");
            calls.Add(new{route,body,uris=transport.Calls,result,error});
        }
        await Step(true,"""{"code":"Ok","routes":[{"legs":[{"distance":12500,"duration":600},{"distance":3200,"duration":120}]}]}""");
        await Step(true,"""{"code":"NoRoute"}""");
        await Step(true,"""{"code":"Ok","routes":[{"legs":[]}]}""");
        await Step(true,"""{"code":"Ok","routes":[{"legs":[{"distance":-1,"duration":0},{}]}]}""");
        await Step(false,"""{"daily":{"time":["2026-03-26"],"weather_code":[3],"temperature_2m_min":[-1],"precipitation_probability_max":[20]}}""");
        await Step(false,"""{"daily":{"time":["2026-03-26"],"weather_code":[1.25],"temperature_2m_min":[-110],"precipitation_probability_max":[999]}}""");
        await Step(false,"""{"daily":{"time":["2026-03-27"],"weather_code":[3]}}""");
        await Step(false,"{");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{calls},PilotApplication.Json));
    }
}
