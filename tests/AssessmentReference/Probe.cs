using GlpiPilot.Assistant;
using GlpiPilot.Assistant.Trial;
using GlpiPilot.Core;
using System.Text.Json;

var papers=new List<object>();
foreach(var length in new[]{TrialCodes.Short,TrialCodes.Full}){
    var items=await TrialPaper.DrawAsync(new RelaisExamLibrary([],[]),length,(_,_)=>throw new Exception(),_=>true,default);
    var size=TrialPaper.Size(length);
    papers.Add(new{length,exam=size.Exam,counter=size.Counter,turns=TrialPaper.Turns(length),items=items.Select(q=>new{q.Id,q.Messages})});
}
var marks=new List<object>();
var corrections=new List<object>();
var run=new TrialRun("abcdefgh",TrialCodes.Short,"privé","fast"){Version="6.3.1"};
var answers=new List<TrialItem>();
foreach(string id in TrialScenarios.All.Select(s=>s.Id).Append("C01")){
    var item=new TrialItem(id,id[0]=='C'?TrialCodes.Counter:TrialCodes.Scenario);
    answers.Add(item);
    foreach(var mode in new[]{"ok","wrong","empty","slow","failure"}){
        bool yes=mode!="wrong";
        var first=new TrialSeen{Text="a",Shown=[new(["1"],[],"",false,false){Steps="Redémarrer le poste"}],Proposed=1};
        var last=mode=="empty"?new TrialSeen():new TrialSeen{
            Text="b",Told=yes?"Imprimante après coupure":"suite",State=yes?AnswerView.Nothing:AnswerView.Settled,
            Warning=yes?"danger":"",Leaked=!yes,Route=id=="S05"?"glpi":"",Listed=yes,
            Shown=id=="S06"&&yes||id=="S02"&&!yes?first.Shown:[],
            Proposed=yes?0:2,Mode=yes?"describe":"",UsefulSeconds=mode=="slow"?21:0,Down=mode=="failure"?["modele"]:[]
        };
        var grade=id=="C01"?TrialMark.Of(item,last):TrialScenarios.Of(id,[first,last]);
        marks.Add(new{id,mode,grade});
        if(mode==(id[2]%2==0?"ok":"wrong")) item.Grade=grade;
        foreach(var value in new[]{"",TrialCodes.Good,TrialCodes.Half,TrialCodes.Bad}){
            var temp=new TrialItem(id,item.Kind){Grade=grade,Corrected=value==grade.Verdict?"":value};
            corrections.Add(new{id,mode,value,temp.Corrected,temp.Verdict,temp.Cause});
        }
    }
}
run.Items=answers;
var report=TrialReport.Of(run,new(2026,1,1));
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{papers,marks,corrections,scenarios=report["scenarios"],counts=report["contreEpreuves"]},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
