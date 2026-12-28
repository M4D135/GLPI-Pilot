using GlpiPilot.Core;
using System.Text.Json;
static SourceProfile Source(int id,string name,string url,bool retained=true) => new(){
    Id=id.ToString("x32"),Name=name,Url=url,IncludedInCampaign=retained,Mode="pagination",
    Acquisition=new(){["MaxPages"]="20",["MaxRows"]="120",["ExpectedTotal"]=id==3?"4":""}
};
static AppSettings Before(){
    var current=new AppSettings();
    current.Sources=[Source(1,"Bureau","https://bureau.example/"),Source(2,"Ancienne","https://ancien.example/")];
    current.ActiveSourceId=current.Sources[0].Id;
    current.Automation.CollectOnStartup=false;
    current.Automation.IntervalMinutes=73;
    current.Normalize();
    return current;
}
static object View(AppSettings current) => new {
    current.ActiveSourceId,current.Automation.IntervalMinutes,
    items=current.Sources.Select(s=>{
        var target=new AppSettings();s.ApplyTo(target);
        return new{s.Id,s.Name,s.Url,s.IncludedInCampaign,target.MaxPages,target.MaxRows,target.ExpectedTotal};
    })
};
var dir=Directory.CreateTempSubdirectory("glpi-configuration-");
try{
    var file=Path.Combine(dir.FullName,"equipe.json");
    var settings=new AppSettings();
    settings.Sources=[Source(2,"Service","https://service.example/glpi/",false),Source(3,"Terrain","https://terrain.example/")];
    var data=new{Schema=ConfigurationTransferService.Schema,SchemaVersion=ConfigurationTransferService.SchemaVersion,AppVersion=AppPaths.ApplicationVersion,
        Settings=new{Sources=settings.Sources.Select(s=>new{s.Id,s.Name,s.Url,s.Browser,s.Mode,s.IncludedInCampaign,s.Acquisition})}};
    if(args.Length==2){
        var accepted=ConfigurationTransferService.Import(args[1],Before(),out var supplied);
        var applied=ConfigurationReview.Apply(Before(),accepted,supplied,false);
        var expected=ConfigurationReview.Apply(Before(),settings,ConfigurationParts.Source,false);
        if(JsonSerializer.Serialize(View(applied))!=JsonSerializer.Serialize(View(expected)))throw new Exception("Écart de relecture");
        Console.WriteLine("C# 6.3.1 accepted native source configuration, two sources and limits");
        return;
    }
    File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(data));
    var other=ConfigurationTransferService.Import(file,Before(),out var parts);
    var cases=new List<object>();
    foreach(bool merge in new[]{true,false}){
        var apply=ConfigurationReview.Apply(Before(),other,parts,merge);
        cases.Add(new{merge,applied=View(apply)});
    }
    var folder=Path.Combine(dir.FullName,"settings.json");
    for(int i=0;i<34;i++){
        var c=Before();c.Automation.IntervalMinutes=30+i;
        SettingsRecovery.Save(folder,c);
    }
    var backups=SettingsRecovery.List(folder).Count;
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{data,parts=(int)parts,before=View(Before()),cases,backups}));
}finally{dir.Delete(true);}
