// Isolated diagnostics on made-up cells. No runtime logging of values.
using System.Text.Json;
using GlpiPilot.Core;
var time=DateTimeOffset.Parse("2026-10-26T14:00:00+02:00");
var run="abcdef12";
var path=Directory.CreateTempSubdirectory("glpi-ecarts-").FullName;
try {
    var report=new NativeCellDivergenceReport(run,time);
    void Add(int row,string displayed,string received,string category="other",bool missing=false){
        report.Add("final",new NativeCellDivergence((100+row).ToString(),row,row,1,1,"Commentaire","Commentaire","other",displayed,received,category,false,missing));
    }
    Add(0,"Bonjour 😀 suite","Bonjour 😃 suite");
    Add(1,"<a>\u0080\t…","Espace\u00a0","controls");
    Add(2,"","Valeur","empty");
    Add(3,"Date","", "missing-cell",true);
    Add(4,new string('z',4095)+"🚉"+new string('a',180),new string('z',4095)+"🚗"+new string('b',180));
    Add(5,"2026-10-26","2026-10-27","date");
    var name=report.Save(path);
    var file=Path.Combine(path,name);
    var original=File.ReadAllText(file);
    var read=NativeCellDivergenceReport.Read(path,name);
    var rejected=new List<string>();
    foreach (var (test,bad) in new (string,string)[]{
        ("run",original.Replace(run,"00000000")),("category",original.Replace("\"controls\"","\"unsafe\"")),
        ("version",original.Replace("\"version\": 1","\"version\": 9")),("truncation",original.Replace("\"displayTruncated\": false","\"displayTruncated\": true"))}){
        File.WriteAllText(file,bad);
        try { _=NativeCellDivergenceReport.Read(path,name);throw new Exception(test+" accepted"); }
        catch(InvalidDataException){rejected.Add(test);}
    }
    for (var i=6;i<83;i++)Add(i,"Source","Export");
    var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{name,read,rejected,report.Count,report.TotalCount},options));
} finally { Directory.Delete(path,true); }
