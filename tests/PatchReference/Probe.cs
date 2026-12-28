using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using GlpiPilot.Core;
var dir=Path.Combine(Path.GetTempPath(), "glpi-ref-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var csv=Path.Combine(dir,SharedUpdateSource.SiteFile);
    var cities=new CitySettings();
    var city=new CityDefinition{Id=new string('a',32),Name="Rivière",Aliases=["+Cour","Gare"],ExcludedTerms=["Canal"],Latitude=48.25,Longitude=-2.5};
    var site=new SiteDefinition{Id=new string('b',32),Name="@Atelier",CityId=city.Id,Aliases=["Hall"],Address="'Place",Contact="=FICTIF",Equipment="Poste",ClosedDates=["2026-12-28"]};
    var building=new BuildingDefinition{Id=new string('c',32),Name="Bureau",SiteId=site.Id,Floor="1"};
    cities.Cities.Add(city);cities.Sites.Add(site);cities.Buildings.Add(building);
    SitePatchFormat.Write(cities,csv);
    var body=File.ReadAllBytes(csv);
    var sum=Convert.ToHexString(SHA256.HashData(body));
    var manifest=$"{sum}  {SharedUpdateSource.SiteFile}\r\n";
    File.WriteAllText(Path.Combine(dir,SharedUpdateSource.SiteHashes),manifest);
    var offer=await SharedUpdateSource.FindSitesAsync(dir);
    var result=SitePatchFormat.Preview(SitePatchFormat.Read(csv),new CitySettings());
    var rows=CityReferenceService.Export(result.Settings).Rows;
    if(args.Length==2){
        var fromRust=SitePatchFormat.Preview(SitePatchFormat.Read(args[1]),new CitySettings());
        if(!JsonSerializer.Serialize(rows).Equals(JsonSerializer.Serialize(CityReferenceService.Export(fromRust.Settings).Rows),StringComparison.Ordinal))
            throw new InvalidDataException("Divergence des données de référence");
        Console.WriteLine("Rust -> C# 6.3.1 PASS - 3 rows, 21 fields, escaped cells and lists");
    }
    var pack1="GLPI-Pilot_6.3.9_PROD-LIGHT_Windows-x64.zip";
    var pack2="GLPI-Pilot_6.3.10_PROD-LIGHT_Windows-x64.zip";
    var pack3="GLPI-Pilot_6.4.0_PROD_Windows-x64.zip";
    var patch="GLPI-Pilot_6.3.0-vers-6.3.1_Windows-x64.zip";
    var files=new[]{pack1,pack2,pack3,patch};
    // Harmless text with archive names. The lookup never extracts or executes them.
    foreach(var f in files)File.WriteAllBytes(Path.Combine(dir,f),body);
    var groups=new List<object>();
    foreach(var (edition,names) in new[]{("PROD-LIGHT",files),("PROD",files),(SharedUpdateSource.Patch,files),("PROD",new[]{pack1}),("PROD-LIGHT",new[]{pack3}),("PROD-LIGHT",new[]{pack2,pack2}),("PROD",new[]{pack3,"../intrus"}),("PROD-LIGHT",new[]{pack1,"GLPI-Pilot_6.4.0_PROD-LIGHT_Windows-x64.zip"}),(SharedUpdateSource.Patch,new[]{patch,patch.Replace("6.3.0","6.2.0")})})
    {
        var listing=string.Concat(names.Select(n=>$"{sum}  {n}\r\n"));
        File.WriteAllText(Path.Combine(dir,"SHA256SUMS.txt"),listing);
        string? found=null,version=null;
        try{var selected=await SharedUpdateSource.FindAsync(dir,edition,default);found=selected.ArchiveName;version=selected.Version;}catch(InvalidDataException){}
        groups.Add(new{edition,listing,found,version});
    }
    File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new{body,manifest,offer.Name,offer.Sha256,offer.Bytes,rows,files,groups},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
}
finally{Directory.Delete(dir,true);}
