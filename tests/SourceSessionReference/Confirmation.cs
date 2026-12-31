using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class Confirmation
{
    const string Home="https://confirmation.invalid/glpi/";
    const string Other="https://confirmation.invalid/second/";
    const string Preview="workplace.actions.preview", Confirm="workplace.actions.confirm";
    const BindingFlags Methods=BindingFlags.Instance|BindingFlags.NonPublic;
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketReference Ref(string id)=>new(id,(id=="43"?Other:Home)+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    sealed record Form(string Kind,string Destination,string ActionPath,string Selector,string FieldName,
        string SubmitName,string SubmitValue,string Structure,string Current,string OtherFields,
        TicketActionChoice[] Choices,string Visibility);
    static Form Shape(string kind)
    {
        static object[] Hidden(string name)=>new object[]{name,"INPUT","hidden",false,""};
        static object[] Choice(string name)=>new object[]{name,"SELECT","select-one",false,""};
        var choice=TicketActionService.UsesChoices(kind);
        var file=kind switch{"followup"=>"itilfollowup","task"=>"tickettask","solution"=>"itilsolution",_=>"ticket"};
        var destination=Home+"front/"+file+".form.php";
        var path=new Uri(destination).AbsolutePath;
        int n=kind switch{"followup"=>3,"task"=>4,"solution"=>5,_=>2};
        var selector=$"html>body:nth-of-type(1)>form:nth-of-type({n})";
        var field=kind switch{"assignment"=>"_users_id_assign","status" or "priority"=>kind,_=>"content"};
        var button=choice?"update":"add";
        var value=choice?"save":"ok";
        var fields=new List<object[]>();
        if(choice)fields.AddRange(new[]{Choice("_users_id_assign"),Hidden("id"),Choice("priority"),Choice("status")});
        else
        {
            fields.Add(new object[]{"content","TEXTAREA","textarea",false,""});
            if(kind!="solution")fields.Add(Hidden("is_private"));
            fields.Add(Hidden("tickets_id"));
        }
        var structure=JsonSerializer.Serialize(new{kind,path,fields,submit=new[]{button,value}});
        var labels=kind switch{
            "status"=>new[]{"Nouveau","En cours"},"priority"=>new[]{"Basse","Haute"},
            "assignment"=>new[]{"Agent A","Agent B"},_=>Array.Empty<string>()
        };
        var choices=labels.Select((label,i)=>new TicketActionChoice(i==0?"1":"2",label)).ToArray();
        return new(kind,destination,path,selector,field,button,value,structure,choice?"1":"",
            "Champs fictifs",choices,kind=="followup"?"private":kind=="task"?"public":"unknown");
    }
    static TicketActionAdapter Adapter(Form f,string? key=null,string home=Home)=>new(){
        Key=key??f.Kind,Name=TicketActionService.Operation(f.Kind)+" · "+f.FieldName,Kind=f.Kind,Installation=home,
        FormSelector=f.Selector,ActionPath=new Uri(home).AbsolutePath+"front/"+f.ActionPath.Split('/').Last(),
        FieldName=f.FieldName,SubmitName=f.SubmitName,SubmitValue=f.SubmitValue,
        StructureHash=TicketActionService.Hash(f.Structure)
    };
    static object Row(char id,string ticket,string state,bool reviewed=false)
    {
        var stamp=new DateTimeOffset(2026,1,16,15,0,0,TimeSpan.FromHours(1));
        return new{id=new string(id,32),ticketKey=Key(ticket),ticketId=ticket,operation="Exemple",before="Avant",
            after="Après",otherFields="",requestedAt=stamp,finishedAt=(DateTimeOffset?)null,state,message="Historique fictif",
            reviewedAt=reviewed?stamp.AddHours(1):(DateTimeOffset?)null};
    }

    // Only return a synthetic read of forms and existing evidence. There is
    // no actual browser, navigation, locator, input, click or network method.
    sealed class ReadOnlyPage
    {
        public IPage Page {get;}
        public Form[] Forms=Array.Empty<Form>();
        public int Inspections,HistoryReads;
        object Answer(string script)
        {
            if(script.Contains("__glpiPilotTicket.inspect("))
                return new{ready=true,identityConfirmed=true,title="Fiche fictive"};
            if(script.Contains("new URL(arg.installation)")){Inspections++;return Forms;}
            if(script.Contains("const legacy =")){HistoryReads++;return new[]{new{id="88",text="Suivi antérieur"}};}
            throw new NotSupportedException("Unexpected synthetic DOM call");
        }
        public ReadOnlyPage()
        {
            var frame=PanelsPort.For<IFrame>((method,args)=>method.Name switch{
                "get_Url"=>Ref("42").Url,"get_IsDetached"=>false,
                "EvaluateAsync" when method.ReturnType==typeof(Task<string>)=>
                    Task.FromResult(JsonSerializer.Serialize(Answer((string)args![0]!),Json)),
                "EvaluateAsync" when method.ReturnType==typeof(Task<JsonElement?>)=>Task.FromResult<JsonElement?>(null),
                "EvaluateAsync" when method.ReturnType==typeof(Task)=>Task.CompletedTask,
                _=>throw new NotSupportedException("Unsupported synthetic frame call "+method.Name)
            });
            Page=PanelsPort.For<IPage>((method,args)=>method.Name switch{
                "get_Url"=>Ref("42").Url,"get_IsClosed"=>false,"get_MainFrame"=>frame,"get_Frames"=>new IFrame[]{frame},
                _=>throw new NotSupportedException("Unsupported synthetic page call "+method.Name)
            });
        }
    }

    // Check the whole displayed preview before replacing the ephemeral id and
    // local clock in its text. Never export the real key or generated prefix.
    static JsonObject Compared(JsonElement answer,Dictionary<string,TicketActionPreview> slots,
        DateTimeOffset start,DateTimeOffset end,bool hasMarker)
    {
        var p=slots.Values.Single();
        if(!Guid.TryParseExact(p.Token,"N",out var id)||id==Guid.Empty
            ||p.ExpiresAt<start.AddMinutes(2)||p.ExpiresAt>end.AddMinutes(2)
            ||!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(p,Json),JsonSerializer.SerializeToNode(answer,Json)))
            throw new InvalidDataException("Inconsistent preview, lifetime or slot");
        var marker="[Référence GLPI Pilot : "+p.Token[..12]+"]";
        if(p.After.EndsWith("\n\n"+marker,StringComparison.Ordinal)!=hasMarker)
            throw new InvalidDataException("The generated action reference is inconsistent");
        var clock=p.ExpiresAt.LocalDateTime.ToString("HH:mm:ss",CultureInfo.CurrentCulture);
        if(!p.Text.EndsWith("Validité : "+clock+".",StringComparison.Ordinal))
            throw new InvalidDataException("The displayed lifetime is inconsistent");
        var result=JsonSerializer.SerializeToNode(answer,Json)!.AsObject();
        result.Remove("token");result.Remove("expiresAt");
        result["after"]=p.After.Replace(marker,"[Référence GLPI Pilot : 0123456789ab]",StringComparison.Ordinal);
        result["text"]=p.Text.Replace(marker,"[Référence GLPI Pilot : 0123456789ab]",StringComparison.Ordinal)
            .Replace("Validité : "+clock+".","Validité : 12:34:56.",StringComparison.Ordinal);
        if(result.ToJsonString().Contains(p.Token[..12],StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected action reference in output");
        return result;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var forms=new[]{"status","priority","assignment","followup","task","solution"}.Select(Shape).ToArray();
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource","archive","search","scope","otherList","invalid","full"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Confirmation requires a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var journal=Path.Combine(root,"workplace-action-receipts.json");
            var profiles=Path.Combine(root,"ticket-action-adapters.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||File.Exists(journal)||File.Exists(profiles)||Directory.Exists(cache))
                throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            foreach(var id in new[]{"41","42","43","44","45"})
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),"Dossier "+id,false);
                t.LastActionReceipt="Justificatif antérieur";t.FollowupDraft="Brouillon à préserver";
            }
            WorkplaceStore.Save(workplace,seed);
            var doc=new{tickets=seed.Tickets.Select(t=>new{t.Key,t.Id,t.Url}).ToArray()};
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.SearchVerified=mode!="search";
            data.Provenance.ScopeVerified=mode!="scope";
            var settings=f.App.Settings;
            var portalUrl=settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode switch{
                "file"=>"","otherList"=>portalUrl+"?status=all",_=>portalUrl
            };
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached")
            {
                new LastSourceCacheStore().Save(data,settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline fixture was not restored");
            }
            else if(mode=="archive")
                f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=settings.Dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            var revision=f.App.Revision;
            var calls=new List<object>();
            var receipts=mode switch{
                "browser"=>new[]{Row('a',"41","pending"),Row('b',"44","unknown"),Row('c',"42","pending",true),
                    Row('d',"42","unknown",true),Row('e',"42","verified"),Row('f',"42","notSent")},
                "invalid"=>new[]{Row('a',"41","invalid")},
                "full"=>new[]{Row('a',"42","verified")},
                _=>Array.Empty<object>()
            };
            var copies=mode=="full"?500:1;
            var saved=JsonSerializer.Serialize(Enumerable.Repeat(receipts,copies).SelectMany(r=>r).ToArray(),Json);
            if(receipts.Length!=0)File.WriteAllText(journal,saved);
            var adapters=mode=="browser"?new[]{Adapter(forms[4],"saved"),Adapter(forms[0],"priority",Other),
                Adapter(forms[3],"foreign",Other),Adapter(forms[1],"duplicate"),Adapter(forms[0],"duplicate")}:Array.Empty<TicketActionAdapter>();
            TicketActionProfileStore.Save(profiles,adapters);
            var savedProfiles=File.ReadAllText(profiles);
            var candidates=mode=="browser"?forms.Select(form=>new TicketActionCandidate(Adapter(form),form.Choices,
                form.Current,form.OtherFields)).ToList():new List<TicketActionCandidate>();
            if(mode=="browser")
            {
                var bad=Adapter(forms[5],"broken");bad.FieldName="description";
                candidates.Add(new(bad,Array.Empty<TicketActionChoice>(),"",""));
            }
            var key=Key("42");
            var inspection=new{ticketKey=key,candidates};
            var type=typeof(PilotApplication);
            type.GetField("_workplaceCandidateTicket",Methods)!.SetValue(f.App,key);
            var fields=(Dictionary<string,TicketActionCandidate>)type.GetField("_workplaceCandidates",Methods)!.GetValue(f.App)!;
            foreach(var c in candidates)fields[c.Adapter.Key]=c;
            var slots=(Dictionary<string,TicketActionPreview>)type.GetField("_workplacePreviews",Methods)!.GetValue(f.App)!;
            var pageField=typeof(BrowserService).GetField("_ticketPage",Methods)!;
            var pending=(System.Collections.IDictionary)typeof(BrowserService).GetField("_pendingTicketActions",Methods)!.GetValue(f.App.Browser)!;
            var memory=new ReadOnlyPage();
            if(slots.Count!=0||pending.Count!=0||f.App.Browser.TicketPage!=null)
                throw new InvalidDataException("No prior browser or preview state is allowed");
            string Stable()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(string op,object input,string shape="",string role="tech",string page="closed",
                string slotTicket="42",bool success=false)
            {
                if(slots.Count!=0||pending.Count!=0||f.App.Browser.TicketPage!=null)
                    throw new InvalidDataException("A previous preview was retained");
                // Two inert positions, never the identifier from a real preview.
                TicketActionPreview Slot(string label,string id,bool expired)=>new(label,Ref(id),"Essai","Avant","Après","",
                    DateTimeOffset.UtcNow.AddMinutes(expired?-5:5));
                slots["first"]=Slot("first",slotTicket,shape=="expired");
                slots["second"]=Slot("second","45",false);
                var actual=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
                if(op==Confirm)
                {
                    if(success||page!="closed")throw new InvalidOperationException("Confirm is refusal-only");
                    switch(shape)
                    {
                        case "omitted":break;
                        case "null":actual["token"]=null;break;
                        case "wrongType":actual["token"]=1;break;
                        case "tooLong":actual["token"]=new string('x',63)+"😀";break;
                        case "absent":actual["token"]="absent";break;
                        case "expired":case "first":actual["token"]="first";break;
                        default:throw new InvalidDataException("Unexpected test shape");
                    }
                }
                else if(shape=="longValue")actual["value"]=new string('x',19999)+"😀";
                memory.Forms=page switch{
                    "closed" or "absent"=>Array.Empty<Form>(),
                    "changed"=>forms.Select(g=>g with{Structure=g.Structure+" "}).ToArray(),
                    "ambiguous"=>forms.Concat(forms).ToArray(),
                    "private" or "public" or "unknown"=>forms.Select(g=>g with{Visibility=page}).ToArray(),
                    "normal"=>forms,_=>throw new InvalidDataException("Unexpected form fixture")
                };
                if(page!="closed")pageField.SetValue(f.App.Browser,memory.Page);
                var stable=Stable();var seen=memory.Inspections;var history=memory.HistoryReads;
                f.App.UseOperatorFixture(role);f.Events.Clear();
                JsonElement? answer=null;
                string error="";
                var start=DateTimeOffset.UtcNow;
                try{answer=await f.Call(op,actual);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{pageField.SetValue(f.App.Browser,null);f.App.UseOperatorFixture("tech");}
                var end=DateTimeOffset.UtcNow;
                if(success!=(answer is not null)||success!=(error=="")||pending.Count!=(success?1:0))
                    throw new InvalidDataException($"{mode} {op} step {calls.Count}: unexpected result or pending state. {error}");
                if((receipts.Length==0?File.Exists(journal):File.ReadAllText(journal)!=saved)||File.ReadAllText(profiles)!=savedProfiles
                    ||Directory.Exists(cache)||f.App.Revision!=revision||stable!=Stable()||f.Events.Any(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)))
                    throw new InvalidDataException($"{mode} {op} step {calls.Count}: unexpected change");
                var inspectors=memory.Inspections-seen;
                var reads=memory.HistoryReads-history;
                if(inspectors!=(page=="closed"?0:1)||reads is <0 or >1||reads!=0&&!success)
                    throw new InvalidDataException($"{mode} {op} step {calls.Count}: unexpected form reads");
                var result=success?Compared(answer!.Value,slots,start,end,reads==1):null;
                var remaining=new[]{slots.ContainsKey("first"),slots.ContainsKey("second")};
                pending.Clear();slots.Clear();
                calls.Add(new{role,op,input,shape,page,slotTicket,remaining,inspectors,reads,result,error});
            }
            object Ask(string adapterKey,string value,string id="42")=>new{ticketKey=Key(id),adapterKey,value};
            object Ack(string id="42")=>new{ticketKey=Key(id),confirmed=true};
            if(mode=="browser")
            {
                await Step(Confirm,Ack(),"first",role:"user");
                await Step(Confirm,new{},"first");
                await Step(Confirm,Ack("404"),"first");
                await Step(Confirm,new{ticketKey=key},"first");
                await Step(Confirm,new{ticketKey=key,confirmed=false},"first");
                await Step(Confirm,new{ticketKey=key,confirmed="yes"},"first");
                await Step(Confirm,new{ticketKey=key,confirmed=(bool?)null},"first");
                foreach(var shape in new[]{"wrongType","tooLong","omitted","null","absent","expired"})
                    await Step(Confirm,Ack(),shape);
                await Step(Confirm,Ack(),"first",slotTicket:"41");
                foreach(var id in new[]{"41","44","43"})await Step(Confirm,Ack(id),"first",slotTicket:id);
                await Step(Preview,Ask("status","2"),role:"user");
                await Step(Preview,new{});
                await Step(Preview,Ask("status","2","404"));
                await Step(Preview,Ask("status","2","43"));
                foreach(var id in new[]{"41","44"})await Step(Preview,new{ticketKey=Key(id),adapterKey=42});
                await Step(Preview,new{ticketKey=key,adapterKey=1});
                await Step(Preview,new{ticketKey=key,adapterKey=new string('x',101)});
                await Step(Preview,new{ticketKey=key});
                foreach(var adapter in new[]{"unknown","broken","foreign","duplicate"})
                    await Step(Preview,Ask(adapter,"2"));
                await Step(Preview,Ask("followup","Texte","45"));
                await Step(Preview,new{ticketKey=key,adapterKey="followup",value=3});
                await Step(Preview,new{ticketKey=key,adapterKey="followup",value=(string?)null});
                await Step(Preview,new{ticketKey=key,adapterKey="followup"},"longValue");
                foreach(var value in new[]{" \t\r\n","Avant\u0001Après","Texte valide"})
                    await Step(Preview,Ask("followup",value));
                foreach(var value in new[]{"0","١","-1","1.5","Oui"," 2 "})
                    await Step(Preview,Ask("status",value));
                foreach(var page in new[]{"absent","changed","ambiguous"})
                    await Step(Preview,Ask("status","2"),page:page);
                foreach(var kind in new[]{"priority","status"})
                    await Step(Preview,Ask(kind,"1"),page:"normal");
                await Step(Preview,Ask("assignment","77"),page:"normal");
                foreach(var kind in new[]{"priority","status","assignment"})
                    await Step(Preview,Ask(kind," 2 "),page:"normal",success:true);
                await Step(Preview,Ask("assignment","1"),page:"normal",success:true);
                foreach(var kind in new[]{"followup","task","solution","saved"})
                    await Step(Preview,Ask(kind,"  Première ligne.\r\n  Deuxième ligne.\t🙂 "),page:"normal",success:true);
                foreach(var visibility in new[]{"private","public","unknown"})
                    await Step(Preview,Ask("followup","Visibilité à vérifier"),page:visibility,success:true);
            }
            else
            {
                await Step(Preview,Ask("status","2"));
                await Step(Confirm,Ack(),"first");
                await Step(Confirm,new{ticketKey=key,confirmed=false},"first");
            }
            var session=new{historical=f.App.IsHistorical,data.SourceUrl,provenance=new{
                data.Provenance.RequestedUrl,data.Provenance.SourceKind,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified
            }};
            cases.Add(new{mode,revision,portalUrl,cached=f.App.IsCachedSource,doc,session,
                registry=new{receipts,adapters},copies,inspection,calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{forms,cases},Json);
    }
}
