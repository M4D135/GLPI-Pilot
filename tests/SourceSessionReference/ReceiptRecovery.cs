using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Isolated confirmation, including the late failure where the application
// still has the preview but the browser no longer owns it. Never construct a
// browser page. ConfirmTicketActionAsync necessarily stops on dictionary miss.
internal static class ReceiptRecovery
{
    const string Home="https://confirmation.invalid/glpi/";
    const string Confirm="workplace.actions.confirm", Review="workplace.actions.review", Read="workplace.actions.get";
    const string Draft="Réponse de la maquette\nà conserver 🙂";
    const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance;
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static JsonNode? Compared(JsonNode? n)
    {
        if(n is JsonArray list){foreach(var v in list)Compared(v);}
        else if(n is JsonObject o)
        {
            foreach(var k in new[]{"requestedAt","finishedAt","reviewedAt"})
                if(o[k]!=null)o[k]=true;
            if(o["receipts"] is JsonArray rows)Compared(rows);
        }
        return n;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        var ticket=new TicketReference("42",Home+"front/ticket.form.php?id=42");
        var key=WorkplaceStore.TicketKey(ticket);
        var stamp=new DateTimeOffset(2026,1,16,15,0,0,TimeSpan.FromHours(1));
        var previewId=new string('a',32);
        var oldId=new string('b',32);
        var after=Draft+"\n\n[Référence GLPI Pilot : "+previewId[..12]+"]";
        // Construct a *display-only* value. The id is fixed public test data
        // and cannot map to an actual browser preview in the empty fixture.
        var preview=new TicketActionPreview(previewId,ticket,TicketActionService.Operation("followup"),
            "(vide)",after,"is_private : 1",new DateTimeOffset(new DateTime(2099,1,15,12,34,56,DateTimeKind.Local)))
            {Audience=TicketActionService.Audience("followup","private"),Effect=TicketActionService.Effect("followup","private")};
        foreach(var mode in new[]{"closed","pending","unknown","reviewed","unverified"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Receipt recovery requires a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var journal=Path.Combine(root,"workplace-action-receipts.json");
            if(File.Exists(workplace)||File.Exists(journal)||Directory.Exists(Path.Combine(root,"TicketCache")))
                throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            var current=WorkplaceStore.Remember(seed,ticket,"Fiche isolée",false);
            current.FollowupDraft=Draft;current.LastActionReceipt="Ancien reçu";
            WorkplaceStore.Save(workplace,seed);
            var data=SessionFixture.Data();
            data.Provenance.SourceKind="browser";
            data.Provenance.SearchVerified=mode!="unverified";
            data.SourceUrl=data.Provenance.RequestedUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.UseOperatorFixture("tech");
            f.App.LoadSessionFixture(data);
            var before=new List<object>();
            if(mode is "pending" or "unknown" or "reviewed")
                before.Add(new{id=oldId,ticketKey=key,ticketId="42",operation="Suivi antérieur",before="",
                    after="Exemple",otherFields="",requestedAt=stamp,finishedAt=mode=="pending"?(DateTimeOffset?)null:stamp.AddSeconds(3),
                    state=mode=="pending"?"pending":"unknown",message="Résultat incertain",
                    reviewedAt=mode=="reviewed"?stamp.AddMinutes(2):(DateTimeOffset?)null});
            if(before.Count!=0)File.WriteAllText(journal,JsonSerializer.Serialize(before,Json));
            var slots=(Dictionary<string,TicketActionPreview>)typeof(PilotApplication).GetField("_workplacePreviews",Flags)!.GetValue(f.App)!;
            var browser=(System.Collections.IDictionary)typeof(BrowserService).GetField("_pendingTicketActions",Flags)!.GetValue(f.App.Browser)!;
            if(slots.Count!=0||browser.Count!=0||f.App.Browser.TicketPage!=null)throw new InvalidOperationException("Nonempty fixture");
            slots[previewId]=preview;
            var calls=new List<object>();
            JsonArray Registry()=>File.Exists(journal)?JsonNode.Parse(File.ReadAllText(journal))!.AsArray():new JsonArray();
            async Task Step(string op,object input,string role="tech")
            {
                if(browser.Count!=0||f.App.Browser.TicketPage!=null)throw new InvalidDataException("No page may be attached");
                var original=Registry();
                f.App.UseOperatorFixture(role);f.Events.Clear();
                JsonNode? result=null;var error="";
                var start=DateTimeOffset.UtcNow;
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var end=DateTimeOffset.UtcNow;
                var rows=Registry();
                var stages=f.Events.Where(e=>e.Name=="workplace.actions.stage").Select(e=>JsonSerializer.SerializeToNode(e.Data,Json)).ToArray();
                var doc=WorkplaceStore.Load(workplace).Tickets.Single();
                if(doc.Key!=key||doc.FollowupDraft!=Draft||browser.Count!=0||f.App.Browser.TicketPage!=null)
                    throw new InvalidDataException("Draft or browser was altered");
                if(op==Confirm&&error=="")
                {
                    var r=result!.AsObject();
                    var t=r["requestedAt"]!.GetValue<DateTimeOffset>();
                    var u=r["finishedAt"]!.GetValue<DateTimeOffset>();
                    if(t<start||u<t||u>end||r["state"]!.GetValue<string>()!="notSent"||!JsonNode.DeepEquals(r,rows.Last())
                        ||stages.Length!=2||stages[0]!["stage"]!.GetValue<string>()!="sending"||stages[1]!["stage"]!.GetValue<string>()!="notSent")
                        throw new InvalidDataException("Unexpected late refusal");
                    original.Add(r.DeepClone());
                }
                else if(op==Review&&error=="")
                {
                    var r=result!.AsObject();
                    var t=r["reviewedAt"]!.GetValue<DateTimeOffset>();
                    if(t<start||t>end||!JsonNode.DeepEquals(r,rows[0]))throw new InvalidDataException("Review is not durable");
                    original[0]!["reviewedAt"]=r["reviewedAt"]!.DeepClone();
                }
                if(!JsonNode.DeepEquals(original,rows))throw new InvalidDataException("Unexpected journal change");
                calls.Add(new{role,op,input,error,result=Compared(result),stages,rows=Compared(rows),remaining=slots.ContainsKey(previewId),
                    draft=doc.FollowupDraft,legacyReceipt=doc.LastActionReceipt});
            }
            var confirm=new{ticketKey=key,token=previewId,confirmed=true};
            await Step(Confirm,confirm,"user");
            await Step(Confirm,new{ticketKey=key,token=previewId,confirmed=false});
            await Step(Confirm,confirm);
            await Step(Confirm,confirm);
            await Step(Read,new{ticketKey=key});
            if(mode is "pending" or "unknown")
            {
                var ack=new{ticketKey=key,receiptId=oldId,confirmed=true};
                await Step(Review,ack,"user");
                await Step(Review,new{ticketKey=key,receiptId=oldId,confirmed=false});
                await Step(Review,ack);
                await Step(Confirm,confirm);
                await Step(Read,new{ticketKey=key});
            }
            cases.Add(new{mode,before,calls});
        }
        // Real helpers used by WorkConfirmActionAsync. Include .NET line
        // terminators, the generated suffix and a change to the user's text.
        var helper=typeof(PilotApplication).GetMethod("WorkSentDraft",BindingFlags.NonPublic|BindingFlags.Static)!;
        var matches=new List<object>();
        foreach(var draft in new[]{Draft," "+Draft+" ",Draft+"!","",Draft.Replace("\n"," "),after})
            foreach(var newline in new[]{"\n","\r","\r\n","\u0085","\f","\u2028","\u2029"})
            {
                var sent=after.Replace("\n",newline);
                matches.Add(new{sent,draft,matched=(bool)helper.Invoke(null,new object[]{sent,draft})!});
            }
        var clip=typeof(PilotApplication).GetMethod("WorkClip",BindingFlags.NonPublic|BindingFlags.Static)!;
        var limits=new[]{38999,39000,39001,40000}.Select(size=>{
            var text=new string('x',size-2)+"🙂";
            var clipped=(string)clip.Invoke(null,new object[]{text,39000})!;
            return new{size,length=clipped.Length,tail=clipped[^36..]};
        }).ToArray();
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{ticket,key,draft=Draft,preview=new{ticket,token=previewId,preview.Text,
            preview.Operation,preview.Before,preview.After,preview.OtherFields},cases,matches,limits},Json);
    }
}
