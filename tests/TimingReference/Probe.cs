using GlpiPilot.Assistant.Trial;
using System.Text.Json;
var results=new List<object>();
foreach (var times in new double?[][]{[],[null],[0],[1.125,2.25],[0.001,0.003,2.75],[3.75,null,0,9.5],[1,1,1,1,1,1]})
{
    var trial = new TrialRun("essai",TrialCodes.Short,"test","fast");
    var item = new TrialItem("S01",TrialCodes.Scenario){
        Seen=times.Select(t=>new TrialSeen{TotalSeconds=t??99,Error=t==null?"erreur":""}).ToArray()
    };
    trial.Items=[item];
    var lengths=new[]{TrialCodes.Short,TrialCodes.Full}.Select(length=>new{length,turns=TrialPaper.Turns(length),seconds=TrialPaper.Turns(length)*trial.Usual});
    results.Add(new{times,trial.Usual,lengths});
}
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(results,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
