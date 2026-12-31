using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Details
{
    const string Home="https://details.invalid/glpi/";
    const string Insights="workplace.ticket.insights",Links="workplace.ticket.links";
    const string Compare="workplace.ticket.compare",Handover="workplace.ticket.handover";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static TicketReference Ref(string id)=>new(id,(id=="46"?Home+"other/":Home)+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketDetailSection Section(string kind,string name,string[] headers,params string[][] rows)=>new()
    {
        Kind=kind,Name=name,TabKey=kind,TabName=name,Data=new(){
            Complete=true,ExtractedAt=Stamp,Headers=headers.ToList(),Rows=rows.ToList()
        }
    };
    static TicketObservedItem Link(string identity,string path,string type="",string title="")=>new()
    {
        Kind=type==""?"document":"relation",RelatedType=type,SourceSection="Éléments liés",
        Identity=identity,Title=title==""?"Pièce "+identity:title,Url=path.StartsWith("https://",StringComparison.Ordinal)?path:Home+"front/"+path
    };
    static TicketDetailResult Detail(string id,bool full)
    {
        var detail=new TicketDetailResult{
            Ticket=Ref(id),ReadAt=id=="43"?Stamp.AddMinutes(-30):Stamp,
            Title=id=="42"?"Windows 11 23H2 · erreur 192.0.2.1":"Windows Server 2022 · GLPI 10.0.14",
            Tabs=new(){new(){Name="Aperçu",Key="overview",Loaded=true},new(){Name="Historique",Key="history",Loaded=false}}
        };
        detail.Sections.Add(Section("fields","Fiche",["Champ","Valeur"],
            ["Logiciel",id=="42"?"Chrome version 123.4":"Firefox 98.0"],
            ["Description","Échec de connexion, 192.0.2.15"],["Dernière mise à jour","16/01/2026"]));
        if(!full)return detail;
        var timeline=new[]{"Type","Date","Auteur","Contenu","Informations","Visibilité"};
        if(id=="43")
        {
            detail.Sections.Add(Section("timeline","Traitement",timeline,
                ["Suivi","12/01/2026 10:00","Lucas","Aide fournie","Privé",""],
                ["Task","13/01/2026 09:00","Émilie","Réinstaller","","Publique"],
                ["Solution","14/01/2026 14:10","Émilie","Résolu","","Ambiguë"]));
            detail.ObservedItems.Add(new(){Kind="followup",Title="Retour",Author="Émilie",AuthorRole="Technician",Date="14/01/2026 15:10"});
            detail.ObservedItems.Add(Link("22","document.send.php?docid=22"));
            return detail;
        }
        detail.Sections[0].Data.Rows.AddRange(new string[][]{
            ["Produit","Poste Windows"],["VERSION","windows 11 23H2 · build: 22631.1"],
            ["Symptôme","Réseau inaccessible"],["Matériel","WS"],["Échéance","17/01/2026"],
            ["Validation","Demandée"],["En attente","Retour prestataire"],["Logiciel","Office 365"],
            ["Catégorie","Réseau"],["Product","Ligne 7"],["Software","Ligne 8"],["Produit","Ligne 9"]
        });
        detail.Sections.Add(Section("timeline","Traitement",timeline,
            ["Suivi","inconnue","Ana","Ancien sans date","","Publique"],
            ["Tâche","15/01/2026 12:00","Ana","Vérifier le poste","","Privée"],
            ["Suivi","15/01/2026 13:15","Émile","Pièce fournie","","Publique"],
            ["Followup","15/01/2026 16:00","Ana","Assistance","Interne\nPrivé",""],
            ["Suivi","16/01/2026 08:15","Émile","Relance","","Ambiguë"],
            ["Solution","16/01/2026 09:30","Ana","Corrigé","","Publique"]));
        detail.Sections.Add(Section("table","Tâches",["ID","Titre","Responsable","État","Échéance","Début planifié","Fin planifiée","Terminé le"],
            ["91","Planifier","Ana","À faire","","17/01/2026 08:00","17/01/2026 12:00",""],
            ["92","Fait","Jo","1","12/01/2026","","","13/01/2026 09:30"],
            ["93","Fin inconnue","Sam","?","non lisible","","14/01/2026",""]));
        detail.Sections.Add(Section("table","Validations",["ID","Description","Approbateur","Statut","Date de demande"],
            ["12","Accord","Sam","En attente","15/01/2026 03:00"],
            ["13","Vérification","Jo","Acceptée","14/01/2026"],
            ["14","Enquête","","Autre","date inconnue"]));
        detail.Sections.Add(Section("table","Attente",["ID","Statut","Waiting start","Waiting end","Waiting reason"],
            ["21","Terminée","15/01/2026 08:00","15/01/2026 09:30","Matériel"],
            ["22","En attente","16/01/2026 11:00","","Prestataire"]));
        detail.ObservedItems.AddRange(new TicketObservedItem[]{
            new(){Kind="task",Identity="91",Title="Lecture antérieure",Due="11/01/2026",Status="Terminé",ObservedAt=Stamp.AddDays(-1)},
            new(){Kind="task",Identity="90",Title="Relance",Owner="Ana",Status="En cours",Due="15/01/2026 09:30",SourceSection="Traitement"},
            new(){Kind="followup",Title="Sans date",AuthorRole="Technicien",Date="inconnue"},
            new(){Kind="followup",Title="Relance",Author="Émile",AuthorRole="Demandeur",Date="16/01/2026 08:15"},
            Link("43","ticket.form.php?id=43","ticket","Ticket associé"),
            Link("1","document.send.php?docid=1"),
            Link("2","document.send.php?docid=2&tickets_id=42"),
            Link("21","computer.form.php?id=21","computer"),
            Link("3","document.send.php?docid=3&items_id=42&itemtype=Ticket"),
            Link("042","ticket.form.php?id=042","ticket"),
            Link("22","https://other.invalid/glpi/front/computer.form.php?id=22","computer"),
            Link("4","document.send.php?docid=4&tickets_id=43"),
            Link("5","document.send.php?docid=5&items_id=42"),
            Link("6","document.send.php?docid=6&docid=6"),
            Link("7","document.send.php?docid=7&"),
            Link("8","document.send.php?docid=8#note"),
            Link("9","document.send.php?docid=9","",new string('x',1998)+"😀suite"),
            Link("10","document.send.php?docid=10&extra=1"),
            Link("11","document.send.php?%64ocid=11"),
            Link("23","https://details.invalid/other/front/problem.form.php?id=23","problem"),
            Link("24","user.form.php?id=24&other=1","user"),
            Link("25","unknown.form.php?id=25","unknown"),
            Link("0","printer.form.php?id=0","printer"),
            Link("26","ticket.form.php?id=27","ticket"),
            Link("27","monitor.form.php?id=27","monitor")
        });
        detail.ObservedItems[4].ObservedAt=Stamp.AddHours(-2);
        return detail;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var now=Stamp.AddDays(2);
        // Only the age warning reads the wall clock in Analyze. All durations
        // and deadlines are measured at the dates in the captured observations.
        if(DateTimeOffset.Now<=Stamp.AddHours(1))throw new InvalidOperationException("The age warning needs a past fixture");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Details require a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            foreach(var id in new[]{"42","43","44","45","46","47"})
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),"Dossier "+id,false);
                if(id!="47")seed.OpenTicketKeys.Add(t.Key);
                t.Offline=id is "42" or "45" || id=="43"&&mode!="browser";
                if(id=="42")
                {
                    t.Notes="Diagnostic local\nComplément";
                    t.Checklist.Add(new(){Done=true,Text="Contacter"});
                    t.Checklist.Add(new(){Done=false,Text="Contrôler"});
                    t.ReminderAt=Stamp.AddDays(2);t.SnoozedUntil=Stamp.AddDays(3);
                    t.SnoozeReason="Retour prévu";
                }
            }
            seed.ActiveTicketKey=Key("42");
            var bodies=new List<TicketDetailResult>{Detail("42",mode=="browser"),Detail("43",mode=="browser")};
            WorkplaceStore.SaveOffline(cache,bodies[0]);
            if(mode!="browser")WorkplaceStore.SaveOffline(cache,bodies[1]);
            WorkplaceStore.Save(workplace,seed);
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            var portalUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode=="file"?"":portalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached")
            {
                new LastSourceCacheStore().Save(data,f.App.Settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline receipt was not restored");
            }
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            if(mode=="browser")
            {
                f.App.AcceptTicketCacheFixture(bodies[1]);
                var paged=new TicketDetailResult{Ticket=Ref("48"),Title="Pagination",ReadAt=Stamp};
                for(int n=100;n<152;n++)
                {
                    var id=n.ToString(CultureInfo.InvariantCulture);
                    paged.ObservedItems.Add(Link(id,"document.send.php?docid="+id));
                }
                f.App.AcceptTicketCacheFixture(paged);
                bodies.Add(paged);
            }
            var saved=WorkplaceStore.Load(workplace);
            var doc=new{saved.ActiveTicketKey,saved.OpenTicketKeys,tickets=saved.Tickets.Select(t=>new{
                t.Key,t.Id,t.Url,t.Title,t.Notes,t.Offline,t.Checklist,t.ReminderAt,t.SnoozedUntil,t.SnoozeReason
            }).ToArray()};
            var details=bodies.ToDictionary(d=>WorkplaceStore.TicketKey(d.Ticket),d=>new{
                d.Ticket,d.Title,d.ReadAt,d.Tabs,d.ObservedItems,sections=d.Sections.Select(s=>new{
                    s.Kind,s.Name,s.TabKey,s.TabName,data=new{s.Data.Headers,s.Data.Rows,s.Data.Complete,s.Data.ExtractedAt}
                }).ToArray()
            });
            var revision=f.App.Revision;
            var calls=new List<object>();
            string Normalized()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(string op,object input,string role="tech")
            {
                var before=Normalized();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                const string sentinel="Presse-papiers de la session fictive";
                await f.Host.SetClipboardAsync(sentinel);
                JsonElement? result=null;
                string error="";
                try{result=await f.Call(op,input);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var copied=f.Host.Clipboard!=sentinel;
                if(f.App.Revision!=revision||Normalized()!=before||f.Events.Any(e=>e.Name=="workplace.changed"))
                    throw new InvalidDataException($"{mode} {op}: unexpected change of the active dossier");
                if(copied&&(op!=Handover||error!=""||f.Host.Clipboard!=result?.GetProperty("text").GetString()))
                    throw new InvalidDataException($"{mode} {op}: unexpected test clipboard contents");
                calls.Add(new{role,op,input,error,result,copied});
            }
            var a=Key("42");var b=Key("43");
            foreach(var op in new[]{Insights,Links,Handover,Compare})
            {
                await Step(op,new{ticketKey=a,otherKey=b,kind="document",copy=true},"user");
                await Step(op,new{ticketKey=a,otherKey=b,kind="document",copy=false,revision=0});
                if(mode=="browser")
                {
                    await Step(op,new{ticketKey=Key("404"),otherKey=b,kind="document"});
                    await Step(op,new{ticketKey=new string('x',65),otherKey=b,kind="document"});
                }
            }
            if(mode=="cached"||mode=="browser")
                await Step(Compare,new{ticketKey=a,otherKey=Key("46")});
            if(mode=="browser")
            {
                await Step(Insights,new{ticketKey=b});
                await Step(Insights,new{ticketKey=Key("44")});
                await Step(Insights,new{ticketKey=Key("45")});
                await Step(Insights,new{ticketKey=Key("48")});
                await Step(Handover,new{ticketKey=b,copy=true});
                await Step(Handover,new{ticketKey=Key("44")});
                await Step(Handover,new{ticketKey=Key("45")});
                await Step(Handover,new{ticketKey=a,copy="oui"});
                await Step(Compare,new{ticketKey=b,otherKey=a});
                await Step(Compare,new{ticketKey=a,otherKey=a});
                await Step(Compare,new{ticketKey=a,otherKey=Key("44")});
                await Step(Compare,new{ticketKey=a,otherKey=Key("47")});
                await Step(Compare,new{ticketKey=a,otherKey=new string('x',2049)});
                await Step(Compare,new{ticketKey=a});
                await Step(Links,new{ticketKey=a,kind="relation",readAt=Stamp.ToUniversalTime()});
                await Step(Links,new{ticketKey=a,kind="relation",page=1,pageSize=2});
                await Step(Links,new{ticketKey=a,kind="document",page=100000,pageSize=100});
                await Step(Links,new{ticketKey=a,kind="document",page=-1});
                await Step(Links,new{ticketKey=a,kind="document",pageSize=0});
                await Step(Links,new{ticketKey=a,kind="document",pageSize=101});
                await Step(Links,new{ticketKey=a,kind="relation",readAt=Stamp.AddMilliseconds(10)});
                await Step(Links,new{ticketKey=a,kind="relation",readAt="invalide"});
                await Step(Links,new{ticketKey=a,kind="relation",readAt=(string?)null});
                await Step(Links,new{ticketKey=a,kind="document",readAt=7});
                await Step(Links,new{ticketKey=a,kind="inconnu"});
                await Step(Links,new{ticketKey=a,kind=new string('a',31)});
                await Step(Links,new{ticketKey=Key("48"),kind="document",page=1,pageSize=50});
                await Step(Links,new{ticketKey=Key("45"),kind="document"});
            }
            cases.Add(new{mode,revision,portalUrl,cached=f.App.IsCachedSource,historical=f.App.IsHistorical,
                now,localOffsetMinutes=Stamp.ToLocalTime().Offset.TotalMinutes,doc,details,calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
