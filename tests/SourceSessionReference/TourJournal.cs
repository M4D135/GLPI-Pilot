using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TourJournal
{
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string S="cccccccccccccccccccccccccccccccc",T="dddddddddddddddddddddddddddddddd";
    const string Day="2026-03-26",Home="https://terrain.invalid/glpi/front/ticket.php?is_deleted=0";
    public static async Task Run(string path, bool planning=false, bool adjustments=false, bool selection=false, bool assignment=false, bool states=false, bool staffing=false, bool providers=false, bool briefing=false)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var file=Path.Combine(root,"scheduled-tours.json");
        var temp=Path.Combine(root,"tour-drafts.json");
        if(AppPaths.TestDataRoot!=root||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)||File.Exists(file)||File.Exists(temp))
            throw new InvalidOperationException("Tour register requires a disposable profile");
        var calls=new List<object>();var sources=new List<object>();var json=PilotApplication.Json;
        var cities=f.App.Settings.Cities;
        cities.Enabled=true;cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=A,Name="Alpha"},new CityDefinition{Id=B,Name="Beta"}];
        cities.Sites=[new SiteDefinition{Id=S,CityId=A,Name="Atelier Ouest",Address="1 rue des tests"},
            new SiteDefinition{Id=T,CityId=B,Name="Bureau Sud",Address="2 rue des tests"}];
        var aliases=new Dictionary<string,string>();
        int version=0;string id="",stop="";
        void Stable(JsonNode? n)
        {
            if(n is JsonArray array)for(int i=0;i<array.Count;i++){
                if(array[i] is JsonValue leaf&&leaf.TryGetValue<string>(out var key)&&key.StartsWith("tour:",StringComparison.Ordinal)){
                    var parts=key.Split(':');
                    if(parts.Length!=4||parts[2]!="stop")throw new InvalidDataException("Malformed occurrence");
                    array[i]="tour:"+aliases[parts[1]]+":stop:"+aliases[parts[3]];
                }
                else Stable(array[i]);
            }
            if(n is not JsonObject obj)return;
            foreach(var pair in obj.ToArray()){
                if(pair.Value is JsonValue leaf&&leaf.TryGetValue<string>(out var text)){
                    if(pair.Key is "updatedUtc" or "createdUtc" or "atUtc" or "recoveredAt" or "at" or "created"){
                        if(!DateTimeOffset.TryParse(text,out var t)||t==default)throw new InvalidDataException("A tour clock must be an instant");
                        obj[pair.Key]="<time>";
                    }
                    if(text.Length==32&&text!=A&&text!=B&&text!=S&&text!=T&&Guid.TryParseExact(text,"N",out var guid)&&guid!=Guid.Empty){
                        if(!aliases.TryGetValue(text,out var label)){label="f"+(aliases.Count+1).ToString("D31"); aliases.Add(text,label);}
                        obj[pair.Key]=label;
                    }
                }
                else Stable(pair.Value);
            }
        }
        void Load(bool duplicate=false)
        {
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Home;
            data.Headers=["ID","Titre","Statut","Lieu","Technicien"];
            data.Rows=[["41","Alpha","Nouveau","","Test Un"],["42","Beta","Clos","","Test Un"],
                       ["43","Zone sans repère","Nouveau","","Test Deux"],["44","Beta et Alpha","Nouveau","",""],
                       [duplicate?"41":"45","Atelier Ouest","En attente","","Test Un"]];
            data.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(sources.Count+1).ToString("D32");
            data.ExpectedTotal=data.Rows.Count;
            f.App.LoadSessionFixture(data,null);
            sources.Add(new{data.Headers,data.Rows,data.ExtractedAt,url=Home});
        }
        async Task Step(string name,object? raw=null,string role="tech",bool write=false)
        {
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            if(name is not ("state" or "list" or "day")&&!input.ContainsKey("revision"))input["revision"]=f.App.Revision;
            if(name is not ("state" or "list" or "day" or "basket" or "select" or "create" or "open" or "createFromSearch")&&!input.ContainsKey("draftVersion"))
                input["draftVersion"]=version;
            var actual=input.DeepClone().AsObject();
            if(input["id"] is JsonNode label&&aliases.ContainsValue(label.ToString()))actual["id"]=aliases.Single(p=>p.Value==label.ToString()).Key;
            if(input["otherId"] is JsonNode other&&aliases.ContainsValue(other.ToString()))actual["otherId"]=aliases.Single(p=>p.Value==other.ToString()).Key;
            if(input["stopId"] is JsonNode stopLabel&&aliases.ContainsValue(stopLabel.ToString()))actual["stopId"]=aliases.Single(p=>p.Value==stopLabel.ToString()).Key;
            var revision=f.App.Revision;f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonObject? result=null;string error="";
            var dest=write?Path.Combine(root,"visites-"+calls.Count+"."+input["format"]):null;
            f.Host.SavePath=dest;
            var before=File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>();
            try{result=JsonSerializer.SerializeToNode(await f.Call("terrain.tours."+name,actual),json)!.AsObject();}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.Host.SavePath=null;f.App.UseOperatorFixture("tech");}
            if(result?["path"] is JsonNode output)
            {
                if(dest==null||output.GetValue<string>()!=dest)throw new InvalidDataException("Unexpected export path");
                var bytes=await File.ReadAllBytesAsync(dest);
                var content=new System.Text.UTF8Encoding(false,true).GetString(bytes);
                if(content.StartsWith("\ufeff",StringComparison.Ordinal))throw new InvalidDataException("Unexpected BOM");
                if(input["format"]!.ToString()=="ics"){
                    // Folded UID and DTSTAMP are the only run-specific fields in an ICS.
                    foreach(var pair in aliases)content=content.Replace(pair.Key,pair.Value,StringComparison.Ordinal);
                    content=System.Text.RegularExpressions.Regex.Replace(content,@"DTSTAMP:\d{8}T\d{6}Z","DTSTAMP:<time>");
                }
                result["path"]=Path.GetFileName(dest);
                result["exportText"]=content;
            } else if(File.Exists(dest)) throw new InvalidDataException("Unexpected file");
            var changed=!(File.Exists(file)?File.ReadAllBytes(file):Array.Empty<byte>()).SequenceEqual(before);
            if(changed&&(error!=""||name is not ("save" or "delete" or "transition")))throw new InvalidDataException("Unexpected change at "+name);
            Stable(result);
            if(name=="stops"&&result?["items"] is JsonArray {Count:>0} visits)stop=visits[0]!["stop"]!["id"]!.GetValue<string>();
            if(result?["draftVersion"] is JsonNode v)version=v.GetValue<int>();
            if(name=="allocate"&&result?["state"]?["draftVersion"] is JsonNode nextVersion)version=nextVersion.GetValue<int>();
            if(result?["draft"]?["id"] is JsonNode key)id=key.GetValue<string>();
            var saved=ScheduledTourStore.Load(file).Tours.Select(t=>new {t.Id,t.Name,t.Date,t.State,tickets=t.Tickets.Count,stops=t.Stops.Count}).ToArray();
            var register=JsonSerializer.SerializeToNode(saved,json);
            Stable(register);
            calls.Add(new{name,source=sources.Count-1,revision,next=f.App.Revision,role,input,result,error,register,draftOnDisk=File.Exists(temp)});
        }
        if(staffing) {
            var directory=new TechnicianPreferences();
            void Seed(string key,object input) {
                var value=JsonSerializer.Deserialize<TechnicianPreference>(JsonSerializer.Serialize(input,json),json)!;
                directory=directory.With(key,value);
            }
            Seed("TEST UN",new{dailyCapacityMinutes=120,skills=new[]{"Réseau"},primaryTerritories=new[]{"Alpha"}});
            Seed("TEST DEUX",new{dailyCapacityMinutes=60,skills=new[]{"Support"},primaryTerritories=new[]{"Beta"}});
            directory.Save(Path.Combine(root,"technician-preferences.json"));
        }
        if(providers){
            Load();
            var actions=new[]{"route","weather"};
            foreach(var op in actions){await Step(op,role:"user");await Step(op);}
            await Step("select",new{rows=new[]{0,1,4}});
            await Step("create",new{name="Matinée",date=Day,technician="Test Un"});
            await Step("state");
            const string address="https://terrain.invalid/api/";
            var settings=new{routingEndpoint=address,weatherEndpoint=address,routingProfile="car"};
            // All sites and cities lack coordinates. No provider request can be sent.
            foreach(var op in actions){
                await Step(op,new{draftVersion=-1});
                await Step(op,new{revision=-1});
                await Step(op,new{settings,consentEndpoint=address,consent=false});
                await Step(op,new{consent=true});
                await Step(op,new{settings=new{},consent=true});
                await Step(op,new{settings=new{routingEndpoint=address,weatherEndpoint=address,routingProfile="car?"},consent=true});
                await Step(op,new{settings=new{routingEndpoint=address+"?q=y",weatherEndpoint=address},consent=true});
                await Step(op,new{settings=new{routingEndpoint=address,weatherEndpoint=address+"#x"},consent=true});
                await Step(op,new{settings,consent=true,consentEndpoint=address+"old"});
                await Step(op,new{settings,consent=true,consentEndpoint=address});
                await Step("state");
                await Step(op,new{settings,consent=true,consentEndpoint=address},role:"user");
            }
            await Step("save"); await Step("list");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        if(briefing){
            Load();
            var actions=new[]{"export","departure"};
            foreach(var op in actions){await Step(op,role:"user");await Step(op);}
            await Step("select",new{rows=new[]{0,1,4}});
            await Step("create",new{name="Matinée <&> à l'atelier",date=Day,technician="Test Un"});
            await Step("state");await Step("stops");var firstPoint=stop;
            foreach(var op in actions){
                await Step(op,new{revision=-1});
                await Step(op,new{draftVersion=-1});
                await Step(op,role:"user");
                await Step(op);
            }
            await Step("export",new{format="txt"});
            await Step("export",new{format="html"});
            await Step("departure");
            await Step("export",new{format="ics"},write:true);
            await Step("departure");
            await Step("export",new{format="html"},write:true);
            await Step("departure");
            await Step("stopEdit",new{stopId=firstPoint,fields=new{date=Day,technicianKey="TEST UN",durationMinutes=45,travelMinutes=22,
                earliest="10:30",latest="12:30",locked=false,notes="Matin\nconfirmer, <b>;« retour »",contact="Accueil",equipment="Écran",requiredSkills=Array.Empty<string>()}});
            await Step("departure"); await Step("save"); await Step("departure");
            await Step("export",new{format="ics"},write:true);
            await Step("departure");await Step("export",new{format="html"},write:true);
            await Step("departure");
            Load(duplicate:true);
            await Step("departure");
            await Step("export",new{format="ics"},write:true);
            await Step("list");await Step("state");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        if(assignment||states){
            Load();
            var action=assignment?"allocate":"transition";
            await Step(action,role:"user");await Step(action);
            await Step("select",new{rows=new[]{0,1,4}});
            await Step("create",new{name="Matinée",date=Day,technician="Test Un"});
            await Step("stops"); var firstPoint=stop;
            await Step(action,new{draftVersion=-1});
            if(assignment){
                await Step("allocate");
                await Step("allocate",new{technicians=Array.Empty<string>()});
                await Step("allocate",new{technicians=new[]{"Autre"}});
                await Step("allocate",new{technicians=new[]{"Test Un"},days=15});
                await Step("allocate",new{technicians=new[]{"Test Un","test un"},days=2});
                await Step("state");await Step("stops");await Step("save");
                await Step("stopEdit",new{stopId=firstPoint,fields=new{date=Day,technicianKey="TEST UN",durationMinutes=45,travelMinutes=22,
                    earliest="10:30",latest="12:30",locked=true,notes="Matin",contact="Accueil",equipment="Écran",requiredSkills=new[]{"Réseau"}}});
                await Step("allocate",new{technicians=new[]{"Test Deux","test un"},days=1});
                await Step("stops");await Step("calculate");
                await Step("allocate",new{technicians=new[]{"Test Deux"},days=5});
                await Step("stops");await Step("state");await Step("save");
                await Step("day",new{date=Day});
                await Step("list");
            }else{
                await Step("transition",new{state="bad"});
                await Step("transition",new{state="draft",reason="Rouvrir"});
                await Step("transition",new{state="done",reason="Trop tôt"});
                await Step("transition",new{state="ready",reason=" "});
                await Step("transition",new{state="ready",reason="Préparation terminée"});
                await Step("state");await Step("list");await Step("stops");
                await Step("transition",new{state="ready",reason="Encore"});
                await Step("transition",new{state="done",reason="Visites effectuées"});
                await Step("state");await Step("list");
                await Step("transition",new{state="ready",reason="Retour"});
                await Step("transition",new{state="draft",reason="Replanifier"});
                await Step("transition",new{state="ready",reason="Tout est prêt"});
                await Step("stopEdit",new{stopId=firstPoint,fields=new{date=Day,technicianKey="TEST UN",durationMinutes=45,travelMinutes=22,
                    earliest="10:30",latest="12:30",locked=false,notes="Matin",contact="Accueil",equipment="Écran",requiredSkills=Array.Empty<string>()}});
                await Step("save");await Step("list");
                await Step("select",new{rows=new[]{2}});
                await Step("create",new{name="Sans adresse",date=Day,technician="Test Deux"});
                await Step("transition",new{state="ready",reason="Impossible"});
                await Step("list");await Step("state");
            }
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        if(selection){
            cities.Cities[0].Latitude=44;cities.Cities[0].Longitude=2;
            cities.Cities[1].Latitude=44;cities.Cities[1].Longitude=5;
            cities.Sites[0].Latitude=44;cities.Sites[0].Longitude=2.2;
            Load();
            var rev=f.App.Revision;
            object Query(params int[] indices)=>new{revision=rev,indices};
            await Step("createFromSearch",role:"user");
            await Step("createFromSearch");
            await Step("createFromSearch",new{ticketSearch=17});
            await Step("createFromSearch",new{ticketSearch=new{revision=rev-1}});
            await Step("createFromSearch",new{ticketSearch=Query(1,7)});
            await Step("createFromSearch",new{ticketSearch=new{revision=rev,indices=new[]{0,4},selectedRows=new[]{1}}});
            await Step("createFromSearch",new{ticketSearch=Query(),date=Day,name="Vide"});
            await Step("createFromSearch",new{ticketSearch=Query(4,1,1,0),name="Bureaux",date=Day,technician="Test Un"});
            await Step("point",new{place="site:"+S});
            await Step("stops");await Step("proximity");await Step("stops");await Step("save");
            await Step("list",new{ticketSearch=Query(2)});await Step("list",new{ticketSearch=Query(4)});
            await Step("createFromSearch",new{ticketSearch=new{revision=rev,search="Atelier"},date=Day,name="Atelier"});
            await Step("stops");await Step("save");await Step("list",new{ticketSearch=Query(4)});
            await Step("createFromSearch",new{ticketSearch=new{revision=rev,indices=new[]{0,4,3},selectedRows=new[]{0}},date=Day,name="Sélection"});
            await Step("stops");
            await Step("createFromSearch",new{ticketSearch=Query(2),date=Day,name="Conflit de brouillon"});
            Load(true);await Step("state");await Step("list",new{ticketSearch=Query(0)});
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        if(adjustments){
            Load();
            foreach(var name in new[]{"point","move","stopEdit","compare","proximity","rebuild"})
                await Step(name,role:"user");
            await Step("point",new{place="city:"+B});
            await Step("point",new{place="site:"+S});
            await Step("point",new{place="site:"+A});
            await Step("select",new{rows=new[]{0,1,4}});
            await Step("create",new{name="Matinée",date=Day,technician="Test Un"});
            await Step("save");var saved=id;
            await Step("stops");var start=stop;
            await Step("move",new{stopId=start,delta=-1});
            await Step("move",new{stopId="absent",delta=1});
            await Step("move",new{stopId=start,delta=2});
            await Step("move",new{stopId=start,delta=1});
            await Step("stops");
            await Step("stopEdit",new{stopId=start,fields=42});
            await Step("stopEdit",new{stopId="absent",fields=42});
            await Step("stopEdit",new{stopId=start,fields=new{durationMinutes=0}});
            await Step("stopEdit",new{stopId=start,fields=new{travelMinutes=-1}});
            await Step("stopEdit",new{stopId=start,fields=new{date=Day}});
            await Step("stopEdit",new{stopId=start,fields=new{earliest="10:00",latest="09:00",requiredSkills=Array.Empty<string>()}});
            await Step("stopEdit",new{stopId=start,fields=new{date=Day,technicianKey="TEST UN",durationMinutes=45,travelMinutes=22,
                earliest="10:30",latest="12:30",locked=true,notes="Matin",contact="Accueil",equipment="Écran",requiredSkills=new[]{"Réseau"}}});
            await Step("stops");
            await Step("move",new{stopId=start,delta=-1});
            await Step("proximity");
            await Step("compare",new{otherId="absent"});
            await Step("compare",new{otherId=saved});
            await Step("rebuild",new{removeCompleted=true});
            await Step("stops");
            await Step("compare",new{otherId=saved});
            await Step("stopEdit",new{stopId=start,fields=new{date=Day,technicianKey="TEST UN",durationMinutes=45,travelMinutes=22,
                earliest="10:30",latest="12:30",locked=false,notes="Matin",contact="Accueil",equipment="Écran",requiredSkills=new[]{"Réseau"}}});
            await Step("rebuild",new{removeCompleted=true});
            await Step("stops");
            await Step("compare",new{otherId=saved});
            await Step("save");
            await Step("reconciliation");
            Load(true);
            await Step("rebuild");
            await Step("rebuild",new{removeAbsent=true});
            await Step("state");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        if(planning){
            await Step("day",new{date=Day});
            Load();
            foreach(var name in new[]{"calculate","reconciliation","capacity","delay","day","stops"})
                await Step(name,role:"user");
            await Step("select",new{rows=new[]{0,1,2,4}});
            await Step("create",new{name="Matinée",date=Day,technician="Test Un"});
            await Step("stops");
            if(stop=="")throw new InvalidDataException("A route with visits was expected");
            var firstVisit=stop;
            await Step("calculate");
            await Step("calculate",new{limit=1,offset=1});
            await Step("calculate",new{limit=201});
            await Step("calculate",new{draftVersion=0});
            await Step("reconciliation");
            await Step("reconciliation",new{offset=1,limit=1});
            await Step("reconciliation",new{offset=-1});
            await Step("delay",new{stopId=firstVisit,delay=75});
            await Step("delay",new{stopId=firstVisit,delay=500});
            await Step("delay",new{stopId=firstVisit,delay=0});
            await Step("delay",new{stopId="inconnu",delay=10});
            await Step("capacity");
            await Step("capacity",new{technicians=Array.Empty<string>()});
            await Step("capacity",new{technicians=new[]{"Autre"}});
            await Step("capacity",new{technicians=new[]{"test un","TEST DEUX","Test Un"},days=2});
            await Step("capacity",new{technicians=new[]{"test un"},days=15});
            await Step("capacity",new{technicians=new[]{"test un"},limit=2,offset=1});
            await Step("save");
            await Step("day",new{date=Day,technician="Test Un"});
            await Step("day",new{date=Day,technician="Autre"});
            await Step("day",new{date="2026-03-27"});
            await Step("day",new{date="2101-11-12"});
            await Step("day",new{date=Day,limit=0});
            Load(true);
            await Step("reconciliation");
            await Step("calculate");
            await Step("stops");
            await Step("state");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
            return;
        }
        await Step("state");await Step("list");await Step("basket");await Step("save");
        Load();
        foreach(var name in new[]{"state","list","basket","select","create","open","edit","stops","save","duplicate","delete"})
            await Step(name,role:"user");
        await Step("list",new{state="archived"});await Step("list",new{date="2026-02-29"});
        await Step("list",new{limit=0});await Step("basket",new{revision=-1});await Step("basket");
        await Step("basket",new{cityId=A,allStatuses=true});await Step("basket",new{offset=1,limit=2,allStatuses=true});
        await Step("basket",new{search="beta",allStatuses=true});await Step("basket",new{technician="TEST UN"});
        await Step("select",new{rows=new[]{-1}});await Step("select",new{rows=new[]{5}});
        await Step("create",new{name="Vide",date=Day});
        await Step("select",new{rows=new[]{0,2,4,0}});await Step("select",new{rows=new[]{2},selected=false});
        await Step("basket",new{selectedOnly=true});await Step("state");
        await Step("create",new{name="Jour absent",date="2000-01-66"});
        await Step("create",new{name="Tournée A",date=Day,technician="Test Un"});
        if(id=="")throw new InvalidDataException("The disposable tour was not created: "+JsonSerializer.Serialize(calls[^1],json));
        var first=id;
        await Step("create",new{name="Nouveau",date=Day});
        await Step("open",new{id=first});await Step("save",new{draftVersion=-1});
        await Step("edit",new{fields=42});
        await Step("edit",new{fields=new{name="Alpha terrain",date=Day,startTime="09:00",endTime="16:30",technicianKey="TEST UN",timeZoneId="Europe/Paris",
            start=new{label="Départ"},end=new{label="Retour"},returnMinutes=15,notes="Exercice"}});
        await Step("stops",new{offset=1,limit=1});await Step("delete",new{confirmed=true});
        await Step("save");await Step("state");await Step("list",new{state="draft"});
        await Step("list",new{search="alpha",date=Day});await Step("list",new{date="2026-03-27"});
        await Step("open",new{id=first});await Step("duplicate",new{name="Copie B"});
        var second=id;
        await Step("open",new{id=first});await Step("save",new{},"admin");
        await Step("list",new{limit=1,offset=1});await Step("open",new{id="absente"});
        await Step("open",new{id=second});await Step("delete");await Step("delete",new{confirmed=true});
        await Step("open",new{id=second});await Step("open",new{id=first});await Step("state");
        await Step("select",new{clear=true});await Step("basket",new{selectedOnly=true});
        Load(true);await Step("state");await Step("select",new{rows=new[]{0}});
        await Step("create",new{name="Doublon",date=Day});await Step("state");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cities,sources,calls},json));
    }
}
