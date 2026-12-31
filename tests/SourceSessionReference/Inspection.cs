using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Inspection
{
    // Match the six visible action fields on the intercepted Windows #42
    // fixture. This reference covers the transformation after DOM discovery,
    // with no WebView, external URL, inspection request or submission.
    const string Home="https://glpi.invalid/support/";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        var ticket=new TicketReference("42",Home+"front/ticket.form.php?id=42");
        var installation=TicketActionService.Installation(ticket);
        var forms=new List<object>();
        var candidates=new List<TicketActionCandidate>();
        static object[] Hidden(string name)=>new object[]{name,"INPUT","hidden",false,""};
        static object[] Choice(string name)=>new object[]{name,"SELECT","select-one",false,""};
        foreach(var kind in new[]{"status","priority","assignment","followup","task","solution"})
        {
            var choice=TicketActionService.UsesChoices(kind);
            var file=kind switch{"followup"=>"itilfollowup","task"=>"tickettask","solution"=>"itilsolution",_=>"ticket"};
            var destination=Home+"front/"+file+".form.php";
            var actionPath=new Uri(destination).AbsolutePath;
            int number=kind switch{"followup"=>3,"task"=>4,"solution"=>5,_=>2};
            var selector=$"html>body:nth-of-type(1)>form:nth-of-type({number})";
            var fieldName=kind switch{"assignment"=>"_users_id_assign","status" or "priority"=>kind,_=>"content"};
            var submitName=choice?"update":"add";
            var submitValue=choice?"save":"ok";
            var fields=new List<object[]>();
            if(choice)fields.AddRange(new[]{Choice("_users_id_assign"),Hidden("id"),Choice("priority"),Choice("status")});
            else
            {
                fields.Add(new object[]{"content","TEXTAREA","textarea",false,""});
                if(kind!="solution")fields.Add(Hidden("is_private"));
                fields.Add(Hidden("tickets_id"));
            }
            var structure=JsonSerializer.Serialize(new{kind,path=actionPath,fields,submit=new[]{submitName,submitValue}});
            var current=choice?"1":"";
            var otherFields=kind switch{
                "status"=>"priority : Basse\n_users_id_assign : Agent A",
                "priority"=>"status : Nouveau\n_users_id_assign : Agent A",
                "assignment"=>"status : Nouveau\npriority : Basse",
                "followup"=>"is_private : 1","task"=>"is_private : 0",_=>"Aucun autre champ métier."
            };
            var labels=kind switch{
                "status"=>new[]{"Nouveau","En cours"},"priority"=>new[]{"Basse","Haute"},
                "assignment"=>new[]{"Agent A","Agent B"},_=>Array.Empty<string>()
            };
            var choices=labels.Select((label,i)=>new TicketActionChoice(i==0?"1":"2",label)).ToArray();
            forms.Add(new{kind,destination,actionPath,selector,fieldName,submitName,submitValue,structure,current,otherFields,choices});
            var adapter=TicketActionService.Validate(new TicketActionAdapter{
                Key="",Name=TicketActionService.Operation(kind)+" · "+fieldName,Kind=kind,
                Installation=installation,FormSelector=selector,ActionPath=actionPath,
                FieldName=fieldName,SubmitName=submitName,SubmitValue=submitValue,StructureHash=TicketActionService.Hash(structure)
            },ticket);
            candidates.Add(new TicketActionCandidate(adapter,choices,current,otherFields));
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{installation,ticket,forms,result=new{ticketKey=WorkplaceStore.TicketKey(ticket),candidates}},Json);
    }
}
