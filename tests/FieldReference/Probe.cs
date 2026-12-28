using GlpiPilot.Core;
using System.Text.Json;
using F=GlpiPilot.Core.FieldPreparationService;
var catalogue=FieldMaterialDefaults.Create();
string Key(long n)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("https://site.example/glpi/front/ticket.form.php\n"+n)) ).ToLowerInvariant();
FieldPreparationPlan Blank(long n)=>F.NewPlan(new("ticket",Key(n)),"Fiche "+n);
FieldPreparationPlan Line(long n,string reference,decimal quantity,decimal prepared,bool reusable=false){
    var p=F.AddReference(Blank(n),catalogue,reference,quantity);
    p.Lines.Single().PreparedQuantity=prepared;
    p.Lines.Single().Reusable=reusable;
    p.Lines.Single().Id="ligne"+n;
    FieldPreparationDocuments.ValidateMaterialChange(null,p,catalogue);
    return p;
}
var plans=new[]{Blank(1),Blank(2),Line(3,"keyboard-usb",3,1),Line(4,"keyboard-usb",2,2,true),
    Line(5,"cable-roll",2.125m,1.02m),Line(6,"cable-roll",0.125m,0),Line(7,"labels",3,0),Line(8,"labels",2,1)};
plans[1].NoMaterialsRequired=true;
plans[7].State="cancelled";
var checks=plans.Select((p,i)=>new{number=i+1,key=p.Owner.Key,id=p.Id,state=F.Readiness(p),label=F.ReadinessLabel(F.Readiness(p))});
var summary=F.Summarize(plans.Concat(plans),false);
var amounts=summary.Materials.Select(v=>new{v.ReferenceId,v.Quantity,v.PreparedQuantity,v.RemainingQuantity,v.LoadQuantity,v.ReusableQuantity}).OrderBy(v=>v.ReferenceId);
var failures=new List<object>();
foreach(var o in new[]{("keyboard-usb",0m,0m),("keyboard-usb",1.5m,1m),("keyboard-usb",10001m,0m),("cable-roll",1.2345m,0m),("cable-roll",0.01m,0.011m),("cable-roll",0.5m,-1m),("cable-roll",0.001m,0.001m),("labels",10000m,9999m),("labels",1m,0.9m)}){
    var ok=true;
    try{F.Validate(Line(42,o.Item1,o.Item2,o.Item3));}catch(InvalidDataException){ok=false;}
    failures.Add(new{reference=o.Item1,quantity=o.Item2,prepared=o.Item3,ok});
}
var edits=new List<bool>();
foreach(int i in Enumerable.Range(0,5)){
    var c=F.Copy(catalogue);
    if(i==0)c.References.RemoveAt(0);
    if(i==1)c.References[0]=c.References[0] with {Archived=true};
    if(i==2)c.Categories.Add(c.Categories[0]);
    if(i==3)c.References[0]=c.References[0] with {Unit="kg"};
    if(i==4)c.References[0]=c.References[0] with {Code="A1"};
    try{FieldPreparationDocuments.ValidateCatalogueChange(catalogue,c);edits.Add(true);}catch(InvalidDataException){edits.Add(false);}
}
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{catalogue,checks,amounts,failures,edits,summary.PlanCount,summary.ReadyCount},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
