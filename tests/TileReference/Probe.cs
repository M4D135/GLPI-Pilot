// Pinned in-process reference. Never issue an HTTP request.
using System.Text.Json;
using GlpiPilot.Core;
string[] urls = [
    "https://tile.openstreetmap.org/0/0/0.png","https://tile.openstreetmap.org/19/524287/524287.png",
    "https://tile.openstreetmap.org/19/524288/0.png","https://tile.openstreetmap.org/20/0/0.png",
    "https://tile.openstreetmap.org/1/1/2.png","https://tile.openstreetmap.org/00/0/0.png",
    "https://tile.openstreetmap.org/1/0/0.png?x=1","https://tile.openstreetmap.org/1/0/0.png#test",
    "https://tile.openstreetmap.org/2/0/0.PNG","https://tile.openstreetmap.org/3/0/-1.png",
    "https://other.invalid/1/0/0.png","https://tile.openstreetmap.org:444/0/0/0.png",
    "https://a@tile.openstreetmap.org/0/0/0.png","http://tile.openstreetmap.org/0/0/0.png",
    "https://tile.openstreetmap.org/12/14/23.png","https://tile.openstreetmap.org/0/0/0.png/extra"
];
var cities=new CitySettings();
for(int i=0;i<4;i++){
    string label="ABCD"[i].ToString();
    var city=new CityDefinition{Id=(i+1).ToString("x32"),Name="Ville exemple "+label,Latitude=44+i*.08,Longitude=5+i*.06};
    cities.Cities.Add(city);
    cities.Sites.Add(new SiteDefinition{Id=(i+11).ToString("x32"),CityId=city.Id,Name="Site exemple "+label,Latitude=city.Latitude,Longitude=city.Longitude,Address="Adresse fictive de démonstration"});
}
var result=new{urls=urls.Select(url=>new{url,allowed=EmbeddedMapsService.IsTileUrl(url)}),
    tileUrl=EmbeddedMapsService.TileTemplate,maxZoom=EmbeddedMapsService.MaximumZoom,
    sites=cities.Sites.Select((s,i)=>EmbeddedMapsService.ForSite(s,cities.Cities[i]) with {Sequence=i+1}),
    cities=cities.Cities.Select(c=>EmbeddedMapsService.ForCity(c) with {Sequence=1})};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
