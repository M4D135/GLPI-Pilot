using System.Text.Json;
using GlpiPilot.Core;
var id="0123456789abcdef0123456789abcdef";
var results=new List<object>();
foreach(var (name,url,pages,rows,expected) in new (string,string,int,int,int?)[]{
    ("  Premier  ","https://first.example/glpi/",200,100000,null),
    ("Équipe A","https://SECOND.example/app/",7,500,219),
    ("  ", "https://empty.example/",3,150,null),
    ("Montagne","https://mountain.example/glpi/",5,1234,100),
    ("Réseau", "https://intranet.example:9443/",42,4000,2048)
}){
    var settings=new AppSettings{PortalUrl=url,MaxPages=pages,MaxRows=rows,ExpectedTotal=expected,AutoMode="pagination",BrowserChannel="msedge"};
    var source=new SourceProfile{Id=id,Name=name,IncludedInCampaign=false};
    source.Capture(settings);
    source.Normalize();
    var next=new AppSettings();
    source.ApplyTo(next);
    results.Add(new{input=new{name,url,pages,rows,expected},source.Id,source.Name,source.Url,source.Mode,source.IncludedInCampaign,source.Browser,
        applied=new{next.PortalUrl,next.MaxPages,next.MaxRows,next.ExpectedTotal,next.ActiveSourceId}});
}
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(results));
