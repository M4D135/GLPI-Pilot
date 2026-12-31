using System.Reflection;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class FieldVisits
{
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var directory=Path.GetFullPath(f.Root);
        if(!string.Equals(directory,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(new LibraryPreferences().DatabasePath).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The shared workspace must be disposable");
        const string portal="https://calendar.invalid/glpi/front/ticket.php";
        f.App.Settings.PortalUrl=portal;
        var d=SessionFixture.Data();
        d.Provenance.SourceKind="browser";
        d.Provenance.RunId=new string('5',32);
        d.Provenance.ScopeFingerprint="scope-fictif";
        d.Provenance.RequestedUrl=d.SourceUrl=portal;
        d.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
        d.Headers=["ID","Titre","Statut","Attribution","Équipes","Type","Lieu","Échéance","Description","Demandeur"];
        d.Rows=[["41","École","Nouveau","Éloïse Martin;Luc Brun","Nord","Incident","Salle A","2026-10-25","Vérifier le câble bleu.","Essai A"],
             ["42","Réseau","Résolu","Ana Test","Sud","Demande","Salle B","","Poste mobile","Essai B"],
             ["43","Courriel","En attente","Luc Brun","Nord;Sud","","","","","Essai C"]];
        d.ExpectedTotal=d.Rows.Count;
        var mapping=SessionFixture.MappingA();
        foreach(var (role,header) in new[]{("assignee","Attribution"),("group","Équipes"),("type","Type"),("location","Lieu"),("due","Échéance"),("description","Description"),("requester","Demandeur")})
            mapping.ColumnMappings[role]=header;
        f.App.Settings.Dashboard=mapping;
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        f.App.LoadSessionFixture(d);
        f.App.UseOperatorFixture("tech");
        var rev=f.App.Revision;
        var catalog=(await f.Call("calendar.tickets",new{revision=rev})).GetProperty("rows");
        var keys=catalog.EnumerateArray().OrderBy(r=>r.GetProperty("rowIndex").GetInt32()).Select(r=>r.GetProperty("key").GetString()!).ToArray();
        if(keys.Length!=3)throw new IOException("Expected three ticket keys");
        var settings=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(settings.DatabasePath);
        if(!string.Equals(directory,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||settings.SharingEnabled)
            throw new IOException("Expected an isolated local workspace");
        settings.AutoSync=false;
        typeof(PilotApplication).GetField("_assignment",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(
            f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var json=PilotApplication.Json;
        const string EventId="77777777777777777777777777777777",Zone="Europe/Paris",Visit=EventId+":1";
        var window=new{from="2026-03-26",to="2026-04-04",timeZoneId=Zone};
        CalendarTicketReference Ticket(int index){
            var row=catalog.EnumerateArray().Single(t=>t.GetProperty("rowIndex").GetInt32()==index);
            return new CalendarTicketReference{Key=keys[index],Id=row.GetProperty("id").GetString()!,
                Installation=row.GetProperty("installation").GetString()!,Url=row.GetProperty("url").GetString()!,
                Title=row.GetProperty("title").GetString()!};
        }
        var series=new CalendarIntervention{Id=EventId,Title="Vérification de l’école & réseau",Kind="intervention",
            StartLocal="2026-03-28T10:00",EndLocal="2026-03-28T11:00",TimeZoneId=Zone,
            ParticipantKeys=["ÉLOÏSE MARTIN","LUC BRUN"],Location="Salle A",Address="1, allée fictive",
            Contact="Contact fictif",Tickets=[Ticket(0)],Recurrence=new(){Frequency="daily",Count=2}};
        var stages=new List<object>();var calls=new List<object>();
        // Mutate only this fixture's calendar. Reopen SQLite before every projection.
        // entry is the persisted input for Rust. events are independent expected outputs.
        async Task Stage(string name,CalendarIntervention proposed,bool deleted=false){
            var store=new TeamWorkspaceStore(db);
            var prior=await store.GetAsync(EventId);
            var next=CalendarWorkspaceDocuments.ForIntervention(proposed.Copy(),"Atelier fictif");
            next.Deleted=deleted;
            var saved=(await store.SaveCalendarBatchAsync(new[]{(next,(long?)(prior?.Revision??0))})).Single();
            var item=await new TeamWorkspaceStore(db).GetAsync(EventId)??throw new IOException("Fixture calendar write lost");
            if(item.Deleted!=deleted||item.Revision!=saved.Revision||item.Revision!=(prior?.Revision??0)+1)
                throw new IOException("Unexpected calendar revision at "+name);
            var entry=CalendarWorkspaceDocuments.ReadIntervention(item);
            var events=deleted?Array.Empty<CalendarOccurrence>():InterventionCalendarService.Expand(new[]{entry},
                InterventionCalendarService.ResolveLocal(window.from+"T00:00",Zone),
                InterventionCalendarService.ResolveLocal(window.to+"T00:00",Zone)).ToArray();
            foreach(var occ in events){
                var resolved=InterventionCalendarService.PreparationOccurrence(new[]{entry},occ.Key);
                if(resolved is null||resolved.Title!=occ.Title||resolved.StartUtc!=occ.StartUtc||resolved.EndUtc!=occ.EndUtc
                    ||resolved.Revision!=item.Revision||resolved.State!=occ.State)throw new IOException("Unstable visit at "+name);
            }
            if(events.Length!=(deleted?0:entry.Recurrence!.Count))throw new IOException("Missing visit at "+name);
            stages.Add(new{name,deleted,revision=item.Revision,entry,events});
        }
        var ids=new Dictionary<string,string>();
        void Stable(JsonNode? n){
            if(n is JsonArray list)foreach(var row in list)Stable(row);
            else if(n is JsonObject obj)foreach(var pair in obj.ToArray()){
                if(pair.Key is "observedAtUtc" or "updatedAt" && pair.Value is not null){
                    if(!DateTimeOffset.TryParse(pair.Value.ToString(),out var stamp)||stamp==default)throw new IOException("Invalid timestamp");
                    obj[pair.Key]="<time>";
                }else if(pair.Key=="token" && pair.Value!=null){
                    var key=pair.Value.ToString();
                    if(!Guid.TryParseExact(key,"N",out var token)||token==Guid.Empty||!ids.TryAdd(key,"draft-"+ids.Count))
                        throw new IOException("Draft token not fresh");
                    obj[pair.Key]=ids[key];
                }else Stable(pair.Value);
            }
        }
        async Task<JsonNode?> Step(string command,object? raw=null,string role="tech"){
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(input["token"] is JsonNode label)sent["token"]=ids.Single(k=>k.Value==label.ToString()).Key;
            JsonNode? result=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{
                var x=await f.Call("field."+command,sent);
                result=JsonSerializer.SerializeToNode(x,json);
                if(command=="open"&&result!=null){
                    if(!JsonNode.DeepEquals(result["catalogue"],JsonSerializer.SerializeToNode(FieldMaterialDefaults.Create(),json)))
                        throw new IOException("Unexpected catalogue");
                    result.AsObject().Remove("catalogue");
                }
                Stable(result);
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            calls.Add(new{stage=stages.Count-1,command,input,role,result,error});
            return result;
        }
        object Request(string key)=>new{revision=rev,occurrenceKey=key,window.from,window.to,window.timeZoneId};
        async Task<JsonNode> Open(object request,string role="tech")=>await Step("open",request,role)
            ??throw new IOException("Unexpected opening refusal at stage "+(stages.Count-1));
        var reference=FieldMaterialDefaults.Create().References[0];
        var category=FieldMaterialDefaults.Create().Categories.Single(c=>c.Id==reference.CategoryId);
        object Edit(JsonNode draft,string note,int prepared=1){
            var plan=draft["document"]!["plan"]!.DeepClone();
            // The server must retain the title, date and assignees owned by the calendar.
            plan["title"]="Titre forgé";plan["preparationNote"]=note;
            plan["lines"]=JsonSerializer.SerializeToNode(new[]{new FieldMaterialLine{Id=new string('c',32),
                ReferenceId=reference.Id,Code=reference.Code,Label=reference.Label,Category=category.Name,Unit=reference.Unit,
                Quantity=3,PreparedQuantity=prepared,Reusable=true}},json);
            return new{token=draft["token"]!.ToString(),plan};
        }
        async Task Save(object edit){
            var result=await Step("save",edit);
            if(result?["saved"]?.GetValue<bool>()!=true)throw new IOException("Expected a saved preparation at stage "+(stages.Count-1));
        }
        async Task ListAll(){await Step("get",new{includeClosed=true,selectAll=true});}

        await Stage("planned",series);
        await Step("open",Request(Visit),"user");
        await Step("get",window,"user");
        await Step("open",new{revision=rev-1,occurrenceKey=Visit,window.from,window.to,window.timeZoneId});
        await Step("open",new{revision=rev,occurrenceKey=Visit,ticketKey=keys[0],window.from,window.to,window.timeZoneId});
        await Step("open",Request(EventId+":98"));
        await Step("open",Request(EventId+":x"));
        await Step("open",Request("absent:1"));
        var first=await Open(Request(Visit));
        var id=first["document"]!["plan"]!["id"]!.ToString();
        var other=await Open(Request(EventId+":0"),"admin");
        if(other["document"]!["plan"]!["id"]!.ToString()==id)throw new IOException("Occurrences share a preparation id");
        await Step("close",new{token=other["token"]!.ToString()},"admin");
        var initial=Edit(first,"Prendre le câble long.");
        await Step("save",initial,"user");
        await Save(initial);
        await Step("save",initial);
        await ListAll();
        await Step("get",new{from="2026-03-28",to="2026-03-29",timeZoneId=Zone});
        await Step("get",new{from="2026-03-29",to="2026-03-30",timeZoneId=Zone});
        var old=await Open(new{id});
        var changed=series.Copy();
        changed.StartLocal="2026-03-30T14:30";changed.EndLocal="2026-03-30T16:00";
        changed.Title="École déplacée <B> & courriel";changed.Location="Salle B";changed.ParticipantKeys=["LUC BRUN"];
        changed.Tickets.Add(Ticket(2));changed.State="confirmed";
        await Stage("moved",changed);
        await Step("save",Edit(old,"Saisie périmée"));
        await ListAll();
        await Step("get",new{technicianKey="ÉLOÏSE MARTIN"});
        await Step("get",new{technicianKey="LUC BRUN",search="courriel"});
        await Open(new{id});
        var moved=await Open(Request(Visit));
        if(moved["document"]!["plan"]!["id"]!.ToString()!=id)throw new IOException("Preparation did not follow ordinal");
        await Save(Edit(moved,"Deux éléments prêts.",2));
        await ListAll();
        foreach(var state in new[]{"inProgress","done","cancelled"}){
            var status=changed.Copy();status.State=state;await Stage(state,status);
            await Step("get");await ListAll();
            var current=await Open(new{id});
            await Step("save",Edit(current,"Contrôle "+state,2));
        }
        var available=changed.Copy();available.State="planned";available.Tickets=[];
        await Stage("no-ticket",available);
        var held=await Open(Request(Visit));await ListAll();
        var shorter=available.Copy();shorter.Recurrence!.Count=1;
        await Stage("lost-ordinal",shorter);
        await Step("save",Edit(held,"Après retrait"));
        await Step("open",Request(Visit));await ListAll();
        var snapshot=await Open(new{id});await Step("save",Edit(snapshot,"Hors planning"));
        var blocked=available.Copy();blocked.Kind="unavailability";
        await Stage("unavailability",blocked);
        await Step("open",Request(Visit));await ListAll();
        await Open(new{id});
        await Stage("deleted",blocked,true);
        await Step("open",Request(Visit));await ListAll();
        var archived=await Open(new{id});await Step("save",Edit(archived,"Après suppression"));
        var returned=changed.Copy();returned.Title="Retour de la visite";returned.State="planned";
        await Stage("restored",returned);
        await Step("save",Edit(archived,"Brouillon archivé"));
        await ListAll();
        var fresh=await Open(new{id});
        await Save(Edit(fresh,"Visite réouverte.",3));
        await ListAll();
        await Open(Request(Visit));
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(
            new{portal,rev,d.Headers,d.Rows,d.ExtractedAt,catalog,window,eventId=EventId,occurrenceKey=Visit,stages,calls},json));
    }
}
