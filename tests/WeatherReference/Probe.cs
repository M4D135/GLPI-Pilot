// Pin 6.3.1, isolated. Pure dashboard functions, no UI and no clipboard.
using System.Text.Json;
using GlpiPilot.Core;
var samples=new List<object>();
void Measure(bool lower,double? warning,double? critical,double? value,bool complete){
    var w=new DashboardWidgetSettings{WarningValue=warning,CriticalValue=critical,LowerIsBetter=lower};
    var report=w.EvaluateVolumeWeather(value,complete);
    samples.Add(new{lower,warning,critical,value,complete,state=report.State,title=report.Title});
}
foreach(var lower in new[]{true,false}){
    var w=lower?5:10;var c=lower?10:5;
    foreach(var v in new double?[]{null,0,4.99,5,5.01,9.99,10,10.01,100})Measure(lower,w,c,v,true);
    Measure(lower,w,c,7,false);
    Measure(lower,w,null,7,true);
    Measure(lower,c,w,7,true);
    Measure(lower,5,5,5,true);
}
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(samples,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
