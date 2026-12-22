using GlpiPilot.Core;

internal static class RelaisIncidentIntentChecks
{
    private static void ReadingChecks()
    {
        var failures=new List<string>();
        void Check(bool ok,string message) { if (!ok) failures.Add(message); }
        static bool Reads(string question,string text,params int[] codes) =>
            RelaisIncidentIntent.Query(question) is { } request && request.Text==text && request.StatusCodes.SequenceEqual(codes);

        Check(Reads("Avons-nous déjà un ticket sur le clavier muet ?","clavier muet")
            && Reads("A-t-on déjà un ticket sur le clavier muet ?","clavier muet"),
            "02.1 : les inversions de la demande d’existence sont reconnues.");
        Check(Reads("Avez-vous déjà un ticket sur le clavier muet ?","clavier muet"),
            "02.1 voisin : l’inversion déjà reconnue garde son sujet.");
        Check(Reads("Des tickets ont-ils été ouverts pour le routeur muet ?","routeur muet")
            && Reads("D’autres agents ont-ils signalé un clavier muet ?","clavier muet")
            && Reads("Le routeur reste muet : cela a-t-il déjà été signalé ?","routeur reste muet")
            && Reads("Les coupures persistent : ont-elles déjà été signalées ?","coupures persistent"),
            "02.2 : les auxiliaires singuliers et pluriels gardent leur inversion.");
        Check(Reads("Un ticket a-t-il été ouvert pour le routeur muet ?","routeur muet"),
            "02.2 voisin : l’inversion singulière reste reconnue.");
        Check(Reads("Rebonjour, y a-t-il un ticket sur le clavier muet ?","clavier muet")
            && Reads("On a un ticket sur le clavier muet ? Merci.","clavier muet")
            && Reads("Rebonjour, quelqu’un a déjà signalé un clavier muet ?","clavier muet"),
            "02.3 : la courtoisie n’empêche pas de lire la question.");
        Check(RelaisIncidentIntent.Query("On a un ticket sur le clavier muet. Merci.") is null
            && Reads("Y a-t-il un ticket sur le clavier muet ?","clavier muet")
            && Reads("Quelqu’un a déjà signalé un clavier muet ?","clavier muet"),
            "02.3 voisin : une affirmation polie reste une affirmation.");
        Check(Reads("VPN HS : y a-t-il un ticket ?","vpn hs"),
            "02.4 : une description courte peut nommer l’équipement recherché.");
        Check(RelaisIncidentIntent.Query("Ça : y a-t-il un ticket ?") is null
            && Reads("Le clavier reste muet : y a-t-il un ticket ?","clavier reste muet"),
            "02.4 voisin : un sujet vague reste exclu et une description longue reste reconnue.");
        Check(Reads("Y a-t-il un ticket, s’il vous plaît, sur le VPN ?","vpn"),
            "05.1 : la politesse médiane ne devient pas un terme recherché.");
        Check(Reads("Y a-t-il un ticket sur le VPN ?","vpn"),
            "05.1 voisin : la même recherche sans politesse garde son sujet.");
        Check(Reads("Y a-t-il un ticket pour le message « Impossible de réparer le disque » ?","message « impossible de reparer le disque »")
            && Reads("Y a-t-il un ticket pour le message \"Impossible de corriger le volume\" ?","message \"impossible de corriger le volume\""),
            "02.5 : un message cité garde son contenu sans demander de procédure.");
        Check(RelaisIncidentIntent.Query("Comment corriger le message « Impossible de lire le disque » ? Y a-t-il un ticket ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket pour réparer le disque ?") is null,
            "02.5 voisin : la procédure demandée hors citation reste une procédure.");
        Check(RelaisIncidentIntent.Query("Dans quel dossier dois-je copier le pilote pour réparer l’imprimante ?") is null,
            "03.1 : une question de procédure n’est pas une liste d’incidents.");
        Check(Reads("Dans quel dossier figure l’imprimante bloquée ?","figure l’imprimante bloquee")
            && Reads("Liste les dossiers décrivant le scanner.","decrivant le scanner"),
            "03.1 voisin : la consultation d’un dossier sans procédure reste reconnue.");
        Check(RelaisIncidentIntent.Query("Un agent a signalé un clavier muet, quelles étapes suivre ?") is null
            && RelaisIncidentIntent.Query("Un agent a signalé un clavier muet, quelle manipulation effectuer ?") is null,
            "03.2 : les étapes et manipulations demandées gardent le parcours de résolution.");
        Check(Reads("Un agent signale que le clavier reste muet : y a-t-il un ticket ?","clavier reste muet"),
            "03.2 voisin : le signalement suivi d’une recherche reste un incident.");
        Check(RelaisIncidentIntent.Query("Un ticket a été ouvert pour le clavier ; je me demande comment le redémarrer.") is null
            && RelaisIncidentIntent.Query("Quelqu’un a déjà demandé un clavier ; je me demande pourquoi il reste muet.") is null,
            "03.3 : la demande personnelle de procédure n’est pas effacée par une demande rapportée.");
        Check(Reads("Quelqu’un a déjà demandé comment fusionner deux fichiers PDF ?","comment fusionner deux fichiers pdf")
            && RelaisIncidentIntent.Query("Quelqu’un a déjà demandé comment réparer l’imprimante ?") is null,
            "03.3 voisin : la demande rapportée garde son exception, sans masquer le verbe réparer.");
        Check(Reads("Liste les dossiers du projecteur qui ne sont pas résolus.","projecteur",1,2,3,4)
            && Reads("Liste les tickets qui ne sont pas résolus sur le projecteur.","projecteur",1,2,3,4)
            && Reads("Quel ticket du routeur n’est pas résolu ?","routeur",1,2,3,4),
            "06.1 : la négation du statut résolu est lue en entier.");
        Check(Reads("Liste les dossiers du projecteur qui sont résolus.","projecteur",5)
            && Reads("Liste les dossiers du projecteur non résolus.","projecteur",1,2,3,4),
            "06.1 voisin : les états résolu et non résolu déjà reconnus gardent leurs codes.");
        Check(Reads("Quels tickets sont ouverts sur le projecteur ?","projecteur",1,2,3,4)
            && Reads("Quels tickets qui sont en attente concernent le projecteur ?","projecteur",4),
            "06.2 : la copule devant le statut ne supprime pas le filtre.");
        Check(Reads("Quels tickets ouverts concernent le projecteur ?","projecteur",1,2,3,4)
            && Reads("Quels tickets en attente concernent le projecteur ?","projecteur",4),
            "06.2 voisin : les statuts sans copule restent identiques.");
        Check(Reads("Des incidents en cours sur le projecteur ?","projecteur",2,3)
            && Reads("Y a-t-il des demandes qui restent en suspens sur le projecteur ?","projecteur",4)
            && Reads("Le projecteur est muet. Existe-t-il des cas ouverts ?","projecteur est muet",1,2,3,4)
            && Reads("Donne-moi les tickets en attente sur le projecteur.","projecteur",4),
            "Le statut du dossier reste un filtre quelle que soit la formulation.");
        Check(RelaisIncidentIntent.Query("Que signifie « ticket en cours » ?") is null
            && RelaisIncidentIntent.Query("Le travail en cours est perdu ?") is null
            && RelaisIncidentIntent.Query("Mon dossier ouvert sur le partage ne répond plus ?") is null
            && RelaisIncidentIntent.Query("Je peux supprimer un dossier ouvert dans un autre programme ?") is null
            && RelaisIncidentIntent.Query("Dans ce même dossier ouvert, quel délai est indiqué ?") is null
            && RelaisIncidentIntent.Query("Des incidents en cours comme le ticket #7245 ?") is null
            && Reads("Quels tickets concernent la porte ouverte ?","porte ouverte")
            && Reads("Quels tickets concernent le port ouvert ?","port ouvert")
            && Reads("Quel ticket du projecteur, ouvert ?","projecteur",1,2,3,4),
            "Un texte cité, un symptôme ou un numéro ne lance pas une liste par statut.");
        Check(Reads("Y a-t-il un incident clôturé sur la borne ?","borne",6)
            && Reads("Y a-t-il un ticket clos sur la borne ?","borne",6),
            "06.3 : la recherche d’un ticket clos applique seulement le statut clos.");
        Check(RelaisIncidentIntent.Query("Y a-t-il un incident résolu sur la borne ?") is null
            && Reads("Liste les incidents résolus sur la borne.","borne",5),
            "06.3 voisin : la demande de solution résolue et la liste explicite gardent leurs parcours.");
        Check(RelaisIncidentIntent.Query("Liste les tickets ouverts créés ce matin sur l’imprimante.") is null
            && RelaisIncidentIntent.Query("Liste les tickets ouverts créés ce soir sur le routeur.") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket créé au cours des trois derniers jours sur la borne ?") is null
            && Reads("Y a-t-il un ticket sur l’imprimante qui est bloquée depuis hier ?","imprimante qui est bloquee depuis hier"),
            "06.4 : une période portant sur le ticket est laissée au parcours qui sait la filtrer.");
        Check(Reads("Liste les tickets ouverts sur le routeur.","routeur",1,2,3,4)
            && Reads("Ce matin, l’imprimante est bloquée : y a-t-il un ticket ?","ce matin, l’imprimante est bloquee")
            && Reads("Y a-t-il un ticket sur le routeur bloqué ce matin ?","routeur bloque ce matin")
            && RelaisIncidentIntent.Query("Liste les tickets sur le routeur qui tombe en panne, créés hier.") is null
            && RelaisIncidentIntent.Query("Quels incidents du terminal après le 12 janvier ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket sur l’imprimante depuis lundi ?") is null,
            "06.4 voisin : la circonstance d’une panne n’est pas une période de ticket.");
        Check(Reads("Y a-t-il un ticket sur l’erreur 2007 ?","erreur 2007")
            && Reads("Y a-t-il un ticket sur la version 2024 du logiciel ?","version 2024 du logiciel"),
            "27.3 : un code ou une version 20xx reste dans le sujet.");
        Check(RelaisIncidentIntent.Query("Liste les tickets créés en 2007 sur le projecteur.") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket créé en 2007 sur la borne ?") is null
            && RelaisIncidentIntent.Query("Liste les tickets créés le 14/12/2026 sur la borne.") is null
            && RelaisIncidentIntent.Query("Liste les tickets créés le 14 décembre 2026 sur la borne.") is null
            && Reads("Y a-t-il un ticket sur l’erreur 4097 ?","erreur 4097"),
            "27.3 voisin : une année contextualisée reste temporelle et un autre code reste inchangé.");
        Check(RelaisIncidentIntent.Query("Y a-t-il un dossier sur le routeur ? Et sur le projecteur ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket sur le routeur ? Je cherche aussi le ticket du scanner.") is null
            && RelaisIncidentIntent.Query("Liste les tickets sur le routeur ? Et sur le projecteur ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket sur le routeur et un autre sur le scanner ?") is null,
            "26.1 : un second sujet rend la main au lieu de disparaître.");
        Check(Reads("Y a-t-il un dossier sur le routeur muet ? L’agent est au siège.","routeur muet")
            && Reads("As-tu un ticket sur le clavier muet ? C’est pour un collègue.","clavier muet"),
            "26.1 voisin : une remarque qui suit la question ne demande rien d’autre.");
        Check(Reads("Y a-t-il un dossier sur le routeur ? Montrez le ticket correspondant.","routeur")
            && Reads("Y a-t-il un ticket pour le message « Réparer le disque ? » affiché au démarrage ?","message « reparer le disque ? » affiche au demarrage"),
            "26.1 : seules les reformulations sont retirées, pas les questions citées.");
        Check(Reads("Y a-t-il un dossier sur le routeur ? Je cherche le ticket correspondant.","routeur")
            && Reads("Y a-t-il un dossier sur le routeur ?","routeur")
            && Reads("Y a-t-il un dossier sur le routeur ??","routeur"),
            "26.1 voisin : la reformulation déjà reconnue et la demande simple gardent le sujet.");
        Check(Reads("Quelqu’un a-t-il déjà signalé que la souris se bloque, ou c’est nouveau ?","souris se bloque")
            && Reads("Y a-t-il un ticket sur un scanner qui ne numérise plus, ou est-ce nouveau ?","scanner qui ne numerise plus")
            && Reads("On a déjà eu un souci de pointeuse ou c’est la première fois ?","souci de pointeuse"),
            "« Ou c’est nouveau ? » est l’autre moitié de la question, pas un statut.");
        Check(Reads("Quels tickets nouveaux concernent le scanner ?","scanner",1)
            && Reads("Y a-t-il des tickets nouveaux sur le scanner ?","scanner",1)
            && Reads("Quelqu’un a déjà eu un souci avec un nouveau téléphone muet ?","souci avec un nouveau telephone muet"),
            "Le statut « Nouveau » demandé pour des tickets reste un filtre.");
        Check(Reads("Quelqu’un a déjà signalé une panne de vidéoprojecteur ? Je cherche à retrouver ce ticket.","panne de videoprojecteur")
            && Reads("On a déjà eu une panne de vidéoprojecteur ? J’aimerais retrouver ce dossier.","panne de videoprojecteur")
            && Reads("Je n’arrive pas à remettre la main sur l’incident du photocopieur.","photocopieur")
            && Reads("J’essaie de retrouver un ticket où l’écran restait noir.","ecran restait noir")
            && Reads("L’écran du guichet est noir. Je voudrais retrouver le ticket.","ecran du guichet est noir"),
            "Vouloir retrouver un ticket est une recherche, quelle que soit la tournure.");
        Check(RelaisIncidentIntent.Query("Je n’arrive pas à trouver le dossier partagé sur le serveur.") is null
            && RelaisIncidentIntent.Query("Je voudrais un ticket pour mon écran cassé.") is null
            && RelaisIncidentIntent.Query("Ce ticket est-il résolu ?") is null,
            "Un dossier de fichiers, une demande d’ouverture et une question sur un ticket ne sont pas des recherches.");
        Check(Reads("On a déjà eu une panne de borne ? Je cherche le ticket pour voir s’il y a une solution connue.","panne de borne")
            && RelaisIncidentIntent.Query("Quelqu’un a déjà eu une panne de borne ? Je cherche une solution.") is null
            && RelaisIncidentIntent.Query("Quelqu’un a déjà eu une panne de borne ? Quelle est la solution ?") is null,
            "Chercher un ticket pour sa solution reste une recherche ; demander la solution garde son parcours.");
        if (failures.Count>0) throw new InvalidOperationException(string.Join(Environment.NewLine,failures));
    }

    // The answer to « refuse-t-il la connexion, ou se connecte-t-il sans donner accès ? » keeps the VPN of the question.
    private static void DiagnosticReplies()
    {
        const string question="Problème de VPN";
        var thread=(RelaisIncidentIntent.Clarification(question,false,diagnoseVpn:true)
            ?? throw new InvalidOperationException("Une panne VPN sans symptôme demande une précision.")).Thread;
        string[] replies=["Il ne se connecte pas","Oui, il refuse","Non, il se connecte","Impossible de me connecter","La connexion est refusée","Il ne se connecte plus depuis ce matin","Refus de connexion"];
        var lost=replies.Where(reply=>RelaisIncidentIntent.ContinueDiagnostic(thread,reply)!=question+" — "+reply).ToArray();
        if (lost.Length>0) throw new InvalidOperationException("Réponses détachées du VPN : "+string.Join(" | ",lost));
        string[] others=["Regarde le ticket #91","Crée un ticket","Bourrage papier de l’imprimante Atlas","Combien de tickets ouverts aujourd’hui ?"];
        var kept=others.Where(reply=>RelaisIncidentIntent.ContinueDiagnostic(thread,reply) is not null).ToArray();
        if (kept.Length>0) throw new InvalidOperationException("Nouvelles demandes rattachées au VPN : "+string.Join(" | ",kept));
        // Asking whether an incident is under way is a search, not a report to be detailed.
        foreach (var asked in new[]{"Y a-t-il une panne VPN aujourd’hui ?","Y a-t-il un problème de VPN ?"})
            if (RelaisIncidentIntent.Clarification(asked,false,diagnoseVpn:true) is not null) throw new InvalidOperationException("Recherche transformée en question : "+asked);
    }

    private static void Precedents()
    {
        var failures=new List<string>();
        void Check(bool ok,string message) { if (!ok) failures.Add(message); }
        static bool Conflict(string query,string evidence)=>RelaisPrecedentEvidence.ConflictingEnvironment(query,evidence);
        Check(!Conflict("Partage réseau inaccessible depuis Windows 11","Le service SMB du serveur Windows Server 2022 a été redémarré."),"Le système d’un serveur n’écarte pas la solution d’un poste.");
        Check(!Conflict("Outlook plante sur Windows 11","Outlook plante sur Windows 10"),"Windows 10 et Windows 11 restent comparables.");
        Check(Conflict("VPN inaccessible sur Windows 11","Le DNS du VPN a été modifié sous macOS"),"Un autre système de poste écarte le précédent.");
        Check(!Conflict("VPN inaccessible","Le DNS du VPN a été modifié sous macOS"),"Une question sans système n’écarte rien.");
        static RelaisLiveHit Hit(string created,string modified)=>new("1","VPN","Clos","https://glpi.example.test/front/ticket.form.php?id=1"){Created=created,LastModifiedRaw=modified};
        Check(RelaisPrecedentEvidence.CandidateDate(Hit("2026-07-01 08:00","2026-12-20 09:12"))==new DateTime(2026,12,20,9,12,0),"La dernière modification de GLPI, même sans fuseau, prime sur l’ouverture.");
        Check(RelaisPrecedentEvidence.CandidateDate(Hit("2026-07-01 08:00",""))==new DateTime(2026,7,1,8,0,0),"Sans modification lisible, l’ouverture sert de repère.");
        var utc=new DateTime(2026,12,21);
        Check(RelaisPrecedentEvidence.Window(new DateTime(2026,12,22,0,10,0),utc)==2,"Après minuit à Paris, un ticket du jour n’est pas une date future.");
        Check(RelaisPrecedentEvidence.Window(new DateTime(2026,12,23),utc)==0 && RelaisPrecedentEvidence.Window(new DateTime(2026,11,25),utc)==2
            && RelaisPrecedentEvidence.Window(new DateTime(2026,10,1),utc)==1 && RelaisPrecedentEvidence.Window(new DateTime(2026,7,1),utc)==0,"Fenêtres de 30 et 90 jours, date future ignorée.");
        if (failures.Count>0) throw new InvalidOperationException(string.Join("\n",failures));
    }

    internal static async Task RunAsync(string root)
    {
        static void Check(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
        ReadingChecks();
        DiagnosticReplies();
        Precedents();
        var store=new TicketLibraryStore(Path.Combine(root,"recherche-incidents.db"));
        var site="https://atelier.example.test/glpi";
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        async Task Add(string host,string id,int code,string title,string description,string solution="")
        {
            var date=new DateTimeOffset(2026,1,1,9,0,0,TimeSpan.Zero);
            var seed=new TicketLibrarySeed{Ticket=new(id,host+"/front/ticket.form.php?id="+id),Title=title,StatusCode=code,Status=code==6?"Clos":"En attente",Category="Atelier",LastModifiedRaw="2026-01-01 09:00:00",LastModifiedAt=date,LastModifiedReliable=true,LastModifiedPrecision="seconds",ObservedAt=date.AddHours(1)};
            await store.SaveDetailAsync(seed,new TicketDetailResult{Ticket=seed.Ticket,Title=title,ReadAt=date.AddHours(1),Tabs=[new(){Key="timeline",Name="Traitement",Loaded=true}],Sections=[new(){Name="Traitement",Kind="timeline",TabKey="timeline",Data=new(){Headers=["Type","Date","Auteur","Contenu","Informations","Visibilité"],Rows=solution.Length==0 ? [["Description initiale","","",description,"",""]] : [["Description initiale","","",description,"",""],["Solution","","",solution,"",""]],Complete=true}}]},new(){Complete=true,TabsLoaded=1,TabsDiscovered=1},"synthetique");
        }
        CheckDescriptionContext();
        CheckUnbrokenDescription();
        CheckDescriptionPhrases();
        await CheckRepeatedDescriptionsAsync(root,site);
        await CheckMentionsAsync(root,site);
        Subject();
        ShortProcedure();
        await OpenEvidenceAsync(root);
        await PendingAlternativeAsync(root);
        await SecondReadingAsync(root);
        await OriginalDescriptionAsync(root);
        await ProcedureTitleAsync(root);
        await ProcedureSymptomAsync(root);
        await CheckChangedAsync(root,site);
        await CheckActiveTicketsAsync(root,site);
        await VerifierLecturesParTitreAsync(root,site);
        await VerifierEcartsDesTicketsReconnusAsync(root,site);
        await VerifierSolutionReconnueAsync(root);
        await Add(site,"9201",4,"Cartouche du traceur cassée","Le traceur signale une cartouche vide à chaque démarrage.");
        await Add(site,"9202",6,"Cartouche du traceur épuisée","Le traceur affiche le voyant de cartouche.");
        await Add("https://autre-atelier.example.test/glpi","9203",4,"Cartouche du traceur bloquée","Le traceur refuse sa cartouche.");
        // Without a ticket reader, routing and selection must work without calling the writer.
        var forbid=new RelaisTalk { Reads=false, Write=(_,_,_,_)=>throw new Exception("Le routage déterministe a lancé un modèle.") };
        const string q="Liste les dossiers encore ouverts sur la cartouche du traceur.";
        var open=await TicketLibraryRelaisAssistant.AskAsync(store,installation,q,"",default,talk:forbid);
        Check(open.Mode=="incidents" && open.Similar.Count==1 && open.Similar[0].Ticket.Id=="9201"
            && open.Similar[0].Passages.Any(p=>p.Section=="Description du ticket" && p.Texte.Contains("cartouche vide",StringComparison.Ordinal))
            && open.Sources.Count==0 && open.Points.Count==0,"Les dossiers ouverts et les passages de symptômes doivent rester dans leur installation.");
        var any=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Quels incidents concernent la cartouche du traceur ?","",default,talk:forbid);
        Check(any.Similar.Select(m=>m.Ticket.Id).ToHashSet().SetEquals(["9201","9202"]),"La recherche doit couvrir les statuts ouverts et clos.");
        var closed=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Liste les dossiers clos sur la cartouche du traceur.","",default,talk:forbid);
        Check(closed.Similar.Count==1 && closed.Similar[0].Ticket.Id=="9202","Une recherche explicitement limitée aux tickets clos doit le rester.");
        Check(RelaisIncidentIntent.Query("Quels dossiers résolus concernent le traceur ?")?.StatusCodes.SequenceEqual([5]) == true
            && RelaisIncidentIntent.Query("Liste les incidents du traceur, en cours.")?.StatusCodes.SequenceEqual([2,3]) == true
            && RelaisIncidentIntent.Query("Liste les incidents du traceur, en attente.")?.StatusCodes.SequenceEqual([4]) == true
            && RelaisIncidentIntent.Query("Liste les incidents du traceur, encore ouverts.")?.StatusCodes.SequenceEqual([1,2,3,4]) == true
            && RelaisIncidentIntent.Query("Liste les dossiers du groupe de réparation hier.") is null,
            "Les états en début ou fin de demande et les filtres de la session doivent garder leur sens.");
        await Add(site,"9301",2,"Terminal indisponible","Le terminal reste muet. Un redémarrage du terminal a été tenté sans succès.");
        await Add(site,"9302",2,"Chariot pour terminal","Apportez le chariot où se trouve leur terminal.");
        var symptom=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Montre-moi les incidents de terminal après le redémarrage.","",default,talk:forbid);
        Check(symptom.Mode=="incidents" && symptom.Similar.Count==1 && symptom.Similar[0].Ticket.Id=="9301"
            && symptom.Similar[0].Passages[0].Texte.Contains("redémarrage"),"Le contenu du dossier doit décrire l’événement demandé sur le bon équipement.");
        await Add(site,"9311",2,"Boîte des notifications","Nous ne recevons pas de messages lors de la réinitialisation de la messagerie.");
        await Add(site,"9312",2,"Messagerie du groupe","Leur messagerie les accompagne sur leur téléphone.");
        var changedWords=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Dans quels dossiers les utilisateurs ne recevaient-ils rien par courriel pour réinitialiser leur compte ?","",default,talk:forbid);
        Check(changedWords.Similar.Count==1 && changedWords.Similar[0].Ticket.Id=="9311"
            && changedWords.Similar[0].Passages[0].Texte.Contains("réinitialisation"),"Une famille lexicale doit entrer avant la troncature des candidats, un possessif n’est pas une preuve de panne.");
        Check(RelaisIncidentIntent.Query("Quels tickets clos parlent de l’imprimante ?")?.Text=="imprimante"
            && RelaisIncidentIntent.Query("Quels tickets clos parlent de l'imprimante ?")?.Text=="imprimante"
            && RelaisIncidentIntent.Query("Quels tickets parlent de L'Isle ?")?.Text=="l'isle"
            && RelaisIncidentIntent.Query("Quels incidents du terminal après le 12 janvier ?") is null,
            "La recherche live doit enlever l’article élidé d’un nom commun, préserver le nom propre et laisser les dates au filtre dédié.");
        Check(RelaisIncidentIntent.Query("Quelles demandes en attente concernent la carte d’un agent restée dans le lecteur ?")?.StatusCodes.SequenceEqual([4]) == true
            && RelaisIncidentIntent.Query("Quelle demande concerne le badge du laboratoire ?") is not null,
            "« Quelle » et « Quelles » ouvrent une recherche comme « Quel » et « Quels ».");
        await Add(site,"9401",2,"Équipement audio","Mon casque téléphonique est cassé, j'ai besoin d'un autre casque.");
        await Add(site,"9403",2,"Restitution","L'agent signale la restitution de son matériel : casque et souris.");
        await Add(site,"9402",2,"Poste de travail","Un agent demande un second écran pour son bureau.");
        var trailing=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Un agent signale que son casque téléphonique ne fonctionne plus et en demande un autre : retrouvez ce dossier.","",default,talk:forbid);
        Check(trailing.Mode=="incidents" && trailing.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9401"]),
            "Une recherche formulée en fin de phrase vise le sujet qui la précède, pas un dossier précédent.");
        await Add(site,"9404",2,"Téléphone ancien","Mon vieux téléphone portable ne tient presque plus la charge.");
        await Add(site,"9405",4,"Bureau à distance","Les applications sont bien visibles sur le bureau mais impossible de s'y connecter.");
        foreach (var (asked,id) in new[] {
            ("Un collègue a un vieux téléphone portable qui ne tient presque plus la charge : y a-t-il un ticket ouvert à ce sujet ?","9404"),
            ("Des applications apparaissent bien sur le bureau mais impossible de s’y connecter : quel ticket en parle ?","9405"),
            ("Y a-t-il un ticket sur le vieux téléphone portable qui ne tient plus la charge ?","9404"),
            ("Quelqu’un a-t-il déjà signalé que les applications du bureau refusent la connexion ?","9405"),
            ("Est-ce qu’une demande a déjà été ouverte pour un téléphone portable qui ne tient plus la charge ?","9404"),
            ("Le téléphone portable ne tient plus la charge depuis hier, existe-t-il un dossier là-dessus ?","9404") })
        {
            var found=await TicketLibraryRelaisAssistant.AskAsync(store,installation,asked,"",default,talk:forbid);
            Check(found.Mode=="incidents" && found.Similar.Count>0 && found.Similar[0].Ticket.Id==id,
                "« "+asked+" » cherche le dossier qu’elle décrit, où que soit la demande dans la phrase.");
        }
        Check(RelaisIncidentIntent.Query("Un collègue a un vieux téléphone portable qui ne tient plus la charge : y a-t-il un ticket ouvert à ce sujet ?") is { } owned
            && owned.Text.StartsWith("vieux telephone",StringComparison.Ordinal) && owned.StatusCodes.SequenceEqual([1,2,3,4]),
            "La personne qui possède l’appareil n’est pas le sujet ; « ouvert » limite aux dossiers non résolus.");
        Check(RelaisIncidentIntent.Query("Comment réparer le téléphone qui ne charge plus ? Y a-t-il un ticket ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket résolu sur le téléphone qui ne charge plus ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket du technicien de garde sur le téléphone ?") is null
            && RelaisIncidentIntent.Query("Le téléphone ne charge plus, il y a un ticket en attente.") is null
            && RelaisIncidentIntent.Query("J’ai ouvert un ticket hier pour mon écran, que faire en attendant ?") is null,
            "Une procédure, un ticket résolu cherché pour sa solution, un filtre de session ou une remarque gardent leur parcours.");
        // A device that no ticket mentions does not bring back the tickets that only share its place,
        // which a real library names in many requests.
        for (var i = 1; i <= 16; i++) await Add(site,$"{9600+i}",2,$"Chaises de l’accueil {i}",$"Demande de chaises pour l’accueil, lot {i}.");
        await Add(site,"9406",2,"Porte de l’accueil","La porte de l’accueil reste ouverte le soir.");
        await Add(site,"9407",4,"Badge de l’accueil","Le lecteur de badge de l’accueil ne répond plus.");
        var absent=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Est-ce qu’un ticket a déjà été ouvert pour la plastifieuse de l’accueil qui ne chauffe plus ?","",default,talk:forbid);
        Check(absent.Mode=="incidents" && absent.Similar.Count==0 && absent.Message.Contains("« plastifieuse »",StringComparison.Ordinal),
            "Un appareil qu’aucun ticket ne mentionne ne ramène pas les tickets qui partagent seulement le lieu : "+absent.Message);
        await Add(site,"9408",2,"Imprimante de l’accueil","L’imprimante de l’accueil bourre à chaque impression.");
        await Add(site,"9409",2,"Copieur du deuxième étage","Le copieur du deuxième étage affiche une erreur.");
        var otherwise=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le copieur de l’accueil qui bourre ?","",default,talk:forbid);
        Check(otherwise.Mode=="incidents" && otherwise.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9408"]),
            "Une recherche garde la description la mieux appuyée, même quand elle nomme l’appareil autrement.");
        var trainee=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le lecteur de badge du stagiaire à l’accueil ?","",default,talk:forbid);
        Check(trainee.Mode=="incidents" && trainee.Similar.Count>0 && trainee.Similar[0].Ticket.Id=="9407",
            "Un mot inconnu de la bibliothèque n’écarte pas le ticket qui partage un autre mot distinctif.");
        // Whatever its wording, a question without verified solution finds the tickets that describe the problem.
        var reported=await RelaisIncidentIntent.ReportedAsync(store,installation,"Est-ce qu’on a déjà eu des retours sur un vieux téléphone portable qui ne tient plus la charge ?",default);
        Check(reported is { Mode:"incidents" } && reported.Similar.Count>0 && reported.Similar[0].Ticket.Id=="9404",
            "Le repli retrouve le ticket ouvert qui décrit le problème, sans dépendre de la tournure.");
        Check(await RelaisIncidentIntent.ReportedAsync(store,installation,"La plastifieuse de l’accueil ne chauffe plus, que faire ?",default) is null,
            "Sans ticket qui parle de l’appareil, le repli ne montre rien.");
        // The repair asked for is not the subject, and a device no ticket mentions does not borrow another one in the same place.
        await Add(site,"9410",2,"Relieuse de la reprographie","La relieuse de la reprographie perce mal les feuilles.");
        await Add(site,"9411",2,"Écran du standard","Ce réglage de luminosité a été appliqué à l’écran du standard.");
        var setting=await RelaisIncidentIntent.ReportedAsync(store,installation,"Quel réglage a corrigé la relieuse ?",default);
        Check(setting is not null && setting.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9410"]),"Le repli cherche l’appareil, pas le réglage demandé.");
        Check(await RelaisIncidentIntent.ReportedAsync(store,installation,"Quel réglage a corrigé le massicot de la reprographie qui perce mal ?",default) is null,
            "Un appareil qu’aucun ticket ne mentionne n’emprunte pas le ticket d’un autre appareil du même lieu.");
        await Add(site,"9321",6,"Module Atlas","Installer le module Atlas dans le logiciel de réservation.");
        foreach (var listing in new[] {"Je cherche la demande pour installer le module Atlas.", "Retrouve le signalement au sujet du module Atlas."})
        {
            var requested=await TicketLibraryRelaisAssistant.AskAsync(store,installation,listing,"",default,talk:forbid);
            Check(requested.Mode=="incidents" && requested.Similar.Single().Ticket.Id=="9321" && requested.Sources.Count==0
                && requested.Similar[0].Passages[0].Section=="Description du ticket","Chercher une demande ou un signalement doit présenter sa description.");
        }
        Check(RelaisIncidentIntent.Query("Comment faire une demande pour installer Atlas ?") is null,
            "Une demande d’assistance sans recherche explicite garde son parcours de résolution.");
        await Add(site,"9322",4,"Évolution","Installer la nouvelle version du module. L’ancienne version est toujours présente.");
        await Add(site,"9323",4,"Affectation","Installer le logiciel sur la nouvelle machine déjà disponible.");
        var versions=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Retrouve la demande pour installer une version récente du logiciel à côté de l’ancienne version.","",default,talk:forbid);
        Check(versions.Similar.Count==1 && versions.Similar[0].Ticket.Id=="9322"
            && versions.Similar[0].Passages[0].Texte.Contains("ancienne version"),"Le changement de version doit être visible, une installation sur une machine neuve ne suffit pas.");
        for (int i = 1; i <= 6; i++)
            await Add(site, "94" + i + "0", 4, "Signalement annexe", "Le voyant sur la borne fonctionne. Un câble cuivre est disponible dans la réserve.");
        await Add(site, "9499", 4, "Borne cuivre voyant", "Borne cuivre voyant. Le voyant de la borne cuivre reste éteint.");
        var literal = await store.SearchAsync(new() { Installation = installation, Text = "borne cuivre voyant", Limit = 1 });
        var cards = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Quels tickets concernent borne cuivre voyant ?", "", default, talk: forbid);
        Check(literal.Rows[0].Ticket.Id == "9499" && cards.Similar[0].Ticket.Id == "9499" && cards.Similar[0].Passages.Count > 0,
            "À preuves descriptives comparables, l’ordre des identifiants ne doit pas masquer le meilleur résultat textuel.");
        // An absent device does not list a ticket that shares only one other distinctive word.
        await Add(site,"9501",2,"Portillon de l’accueil","Le portillon de l’accueil se bloque parfois.");
        var shredder=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le broyeur de l’accueil qui se bloque ?","",default,talk:forbid);
        Check(shredder.Mode=="incidents" && shredder.Similar.Count==0 && shredder.Message.Contains("« broyeur »",StringComparison.Ordinal),
            "Un appareil absent de la bibliothèque n’emprunte pas un ticket qui ne partage qu’un mot distinctif : "+shredder.Message);
        await Add(site,"9510",2,"Encarteuse du sous-sol","Livraison des cartons au sous-sol.");
        await Add(site,"9511",2,"Machine du courrier","La machine du service courrier déchire les enveloppes épaisses.");
        await Add(site,"9512",2,"Plieuse de la reprographie","La plieuse froisse les enveloppes fines au départ.");
        await Add(site,"9513",2,"Balance du guichet","La balance pèse mal les enveloppes larges.");
        const string sharedOne="Quel réglage a corrigé l’encarteuse pour les enveloppes ?";
        Check(await RelaisIncidentIntent.ReportedAsync(store,installation,sharedOne,default) is null,
            "Sans reclasseur, le repli n’offre pas un ticket qui ne partage qu’un mot distinctif sans le premier.");
        var recalled=await RelaisIncidentIntent.ReportedAsync(store,installation,sharedOne,default,RankOn("courrier"));
        Check(recalled is { Mode:"incidents" } && recalled.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9511"]),
            "Avec le reclasseur, un ticket qui partage un mot distinctif et reçoit un score haut est offert.");
        Check(await RelaisIncidentIntent.ReportedAsync(store,installation,sharedOne,default,RankOn("introuvable")) is null,
            "Un ticket noté bas par le reclasseur n’est pas offert ; s’il n’en reste aucun, le repli rend null.");
        var rankCalls=0;
        var countedRank=(Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>>)((_,passages,_)=>
        {
            rankCalls++;
            return Task.FromResult<float[]?>(passages.Select(_=>-6f).ToArray());
        });
        var standing=await RelaisIncidentIntent.ReportedAsync(store,installation,"Quel réglage a corrigé la plieuse pour les enveloppes ?",default,countedRank);
        Check(standing is not null && standing.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9512"]) && rankCalls>0,
            "Le reclasseur n’ordonne que le lot que les mots seuls placent : un ticket qui nomme l’appareil reste offert, ses scores ne le retirent pas.");
        const string unknownDevice="Quel réglage a corrigé la timbreuse pour les enveloppes ?";
        Check(await RelaisIncidentIntent.ReportedAsync(store,installation,unknownDevice,default) is null,
            "Sans reclasseur, un mot inconnu dans la demande écarte toujours le repli.");
        var rescued=await RelaisIncidentIntent.ReportedAsync(store,installation,unknownDevice,default,RankOn("courrier"));
        Check(rescued is { Mode:"incidents" } && rescued.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9511"]),
            "Avec le reclasseur, un mot inconnu n’empêche pas d’offrir le ticket noté haut.");
        const string lexicalFolder="Quel réglage a corrigé la plieuse pour les enveloppes ?";
        var baseline=await RelaisIncidentIntent.ReportedAsync(store,installation,lexicalFolder,default);
        var nullRanked=await RelaisIncidentIntent.ReportedAsync(store,installation,lexicalFolder,default,(_,_,_)=>Task.FromResult<float[]?>(null));
        var faultedRanked=await RelaisIncidentIntent.ReportedAsync(store,installation,lexicalFolder,default,(_,_,_)=>throw new InvalidOperationException("panne"));
        Check(baseline is not null && baseline.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9512"])
            && nullRanked is not null && nullRanked.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9512"])
            && faultedRanked is not null && faultedRanked.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9512"])
            && await RelaisIncidentIntent.ReportedAsync(store,installation,unknownDevice,default,(_,_,_)=>Task.FromResult<float[]?>(null)) is null
            && await RelaisIncidentIntent.ReportedAsync(store,installation,unknownDevice,default,(_,_,_)=>throw new InvalidOperationException("panne")) is null,
            "Un reclasseur qui rend null ou lève une exception redonne exactement le résultat sans reclasseur.");
        var ordered=await RelaisIncidentIntent.ReportedAsync(store,installation,sharedOne,default,
            (_,passages,_)=>Task.FromResult<float[]?>(passages.Select(p=>p.Contains("guichet",StringComparison.Ordinal)?7f
                :p.Contains("courrier",StringComparison.Ordinal)?7f-RelaisThresholds.DescribedBehind+.5f:7f-RelaisThresholds.DescribedBehind-.5f).ToArray()));
        Check(ordered is not null && ordered.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9513","9511"]),
            "Les tickets retenus sortent par score décroissant et celui à plus de DescribedBehind derrière le meilleur est écarté.");
        var rankedSearch=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur la timbreuse qui abîme les enveloppes ?","",default,
            talk:forbid with { Rank=RankOn("froisse") });
        Check(rankedSearch.Mode=="incidents" && rankedSearch.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9512"]),
            "La recherche directe d’incidents transmet aussi le reclasseur du tour.");
        foreach (var aside in new[] {
            "par le passé","à votre connaissance","à ta connaissance","à ma connaissance","quelque part",
            "récemment","dans la base","dans la bibliothèque","dans GLPI","dans l'historique","dans l’historique",
            "dans les tickets","dans nos tickets","déjà","encore","aussi","également","jamais" })
        {
            Check(RelaisIncidentIntent.Query($"Est-ce qu’il y a déjà eu {aside} un ticket sur l’imprimante ?")?.Text=="imprimante"
                && RelaisIncidentIntent.Query($"Y a-t-il, {aside}, un ticket sur l’imprimante ?")?.Text=="imprimante",
                $"L’incise fermée « {aside} » doit être reconnue avec ou sans virgules.");
        }
        Check(RelaisIncidentIntent.Query("Est-ce qu’il y a, à votre connaissance, déjà eu, par le passé, un ticket sur l’imprimante ?")?.Text=="imprimante"
            && RelaisIncidentIntent.Query("Est-ce qu’il y a quelqu’un pour traiter une demande de badge ?") is null
            && RelaisIncidentIntent.Query("Il y a un ticket sur l’imprimante.") is null
            && RelaisIncidentIntent.Query("Est-ce qu’il y a franchement un ticket sur l’imprimante ?") is null,
            "Plusieurs incises fermées se combinent ; un mot libre ou une affirmation sans point d’interrogation restent exclus.");
        // Other ways to ask whether a request exists. Who reported, asked for or met the incident frames it, its date included;
        // a group is a filter only where a determiner names it; what follows the question mark frames the search.
        foreach (var (asked,text) in new (string,string?)[] {
            ("Est-ce qu’on a déjà eu un ticket pour l’imprimante qui bourre ?","imprimante qui bourre"),
            ("Est-ce qu’on a déjà un ticket pour l’imprimante qui bourre ?","imprimante qui bourre"),
            ("Quelqu’un a-t-il déjà demandé un accès au logiciel de paie ? Je cherche le ticket correspondant.","acces au logiciel de paie"),
            ("Est-ce qu’on a déjà eu un retour d’utilisateur sur le lecteur de badge cassé ?","lecteur de badge casse"),
            ("Quelqu’un a une demande de carte d’accès pour le parking ?",null),
            ("Est-ce qu’on a déjà eu une demande pour une licence achetée en lot groupé ?",null),
            ("Quelqu’un a déjà signalé une coupure du réseau au deuxième étage il y a plus d’un mois ?",null),
            ("Quelqu’un a déjà demandé comment fusionner deux fichiers PDF ?",null),
            ("Est-ce que quelqu’un a déjà rencontré un écran qui clignote après la mise à jour ?",null) })
            Check(RelaisIncidentIntent.Query(asked) is { } wanted && (text is null || wanted.Text==text),
                "« "+asked+" » cherche un ticket : "+RelaisIncidentIntent.Query(asked)?.Text);
        Check(RelaisIncidentIntent.Query("Y a-t-il un ticket du groupe réseau sur l’imprimante ?") is null
            && RelaisIncidentIntent.Query("Y a-t-il un ticket sur l’imprimante depuis lundi ?") is null
            && RelaisIncidentIntent.Query("Quelqu’un a-t-il ouvert un ticket sur l’imprimante depuis lundi ?") is null
            && RelaisIncidentIntent.Query("Quelqu’un a déjà eu ce problème ?") is null
            && RelaisIncidentIntent.Query("Quelqu’un a déjà demandé comment réparer l’imprimante ?") is null
            && RelaisIncidentIntent.Query("Est-ce qu’on a une procédure pour l’imprimante ?") is null
            && RelaisIncidentIntent.Query("Avez-vous un retour sur ma demande ?") is null
            && RelaisIncidentIntent.Query("Est-ce qu’on a eu un retour de l’utilisateur ?") is null,
            "Un groupe nommé, la date d’un ticket, une reprise de la conversation, une réparation ou une procédure gardent leur parcours.");
        // A follow-up on the ticket named just before stays on it, even worded as a search.
        var named=RelaisThread.After(null,"","Le ticket #9404 signale-t-il qu’un agent a constaté une amélioration ?","…",[]);
        const string again="Un agent a-t-il constaté une amélioration ?";
        Check(RelaisIncidentIntent.Query(again) is not null && RelaisReading.ContinuedTicket(again,named)=="9404",
            "Prémisse : la relance a la forme d’une recherche et suit le ticket nommé.");
        string followed;
        try { followed=(await TicketLibraryRelaisAssistant.AskAsync(store,installation,again,"",default,talk:forbid with { Thread=named })).Mode; }
        catch (Exception e) when (e.Message.Contains("routage déterministe",StringComparison.Ordinal)) { followed="modèle"; }
        Check(followed!="incidents","Une relance sur le ticket nommé garde le parcours du dossier, pas la recherche de tickets : "+followed);
        // An address typed at sign-in does not make the request about the mail service.
        await Add(site,"9481",2,"Connexion au portail","La redirection vers le portail échoue après la saisie de l’identifiant sur le poste filaire.");
        await Add(site,"9482",2,"Messagerie bloquée","La messagerie refuse les mails entrants depuis la mise à jour.");
        var signin=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur la redirection vers le portail qui échoue après la saisie de l’adresse mail ?","",default,talk:forbid);
        Check(signin.Mode=="incidents" && signin.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9481"]),
            "Une adresse mail saisie n’oblige pas le ticket à parler de messagerie : "+string.Join(",",signin.Similar.Select(m=>m.Ticket.Id)));
        // One word that the library does not hold leaves a description that says nearly everything else, not one that shares a little.
        await Add(site,"9483",2,"Anomalie de badge","Le tourniquet du parking refuse les badges visiteurs après minuit.");
        var led=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le tourniquet du parking xylotron qui refuse les badges visiteurs après minuit ?","",default,talk:forbid);
        Check(led.Mode=="incidents" && led.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9483"]),
            "Un mot inconnu ne cache pas la description qui porte presque tous les autres : "+string.Join(",",led.Similar.Select(m=>m.Ticket.Id)));
        var little=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le xylotron du parking qui ne chauffe plus ?","",default,talk:forbid);
        Check(little.Mode=="incidents" && little.Similar.Count==0 && little.Message.Contains("xylotron",StringComparison.Ordinal),
            "Un appareil inconnu reste annoncé comme absent quand un ticket ne partage que le lieu : "+little.Message);
        // The first full-text result stays beside a ticket that shares one more word in its description.
        await Add(site,"9484",2,"Gyrophare orange muet","Le gyrophare orange reste éteint.");
        await Add(site,"9485",2,"Alarme du quai","Le gyrophare orange du quai reste éteint pendant les livraisons de palettes, et le responsable du site demande un passage rapide avant la reprise.");
        var beside=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le gyrophare orange muet éteint pendant les livraisons ?","",default,talk:forbid);
        Check(beside.Mode=="incidents" && beside.Similar.Any(m=>m.Ticket.Id=="9484") && beside.Similar.All(m=>m.Ticket.Id is "9484" or "9485"),
            "Le premier résultat plein texte reste montré à un mot près : "+string.Join(",",beside.Similar.Select(m=>m.Ticket.Id)));
        // The meaning finds an open ticket worded otherwise, and the reranker alone decides: neither adds a card it does not confirm.
        await Add(site,"9486",2,"Vidéoprojecteur muet","Aucune image au mur dans l’amphithéâtre depuis la coupure.");
        Task<byte[][]?> Seen(IReadOnlyList<string> texts,CancellationToken _)=>Task.FromResult<byte[][]?>(texts.Select(t=>
            t.Contains("amphithéâtre",StringComparison.Ordinal)||t.Contains("beamer",StringComparison.Ordinal) ? new byte[]{127,1} : new byte[]{1,127}).ToArray());
        Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>> Judge(float right)=>(_,passages,_)=>
            Task.FromResult<float[]?>(passages.Select(p=>p.Contains("amphithéâtre",StringComparison.Ordinal) ? right : -8f).ToArray());
        const string beamer="Y a-t-il un ticket sur le beamer noir en salle de conférence ?";
        Task<RelaisLocalAnswer> Meant(Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>>? judge,bool vectors=true)=>
            TicketLibraryRelaisAssistant.AskAsync(store,installation,beamer,"",default,talk:forbid with { Rank=judge, Vectors=vectors ? Seen : null });
        var before=await Meant(Judge(4f));
        Check(before.Similar.All(m=>m.Ticket.Id!="9486"),"Sans index des descriptions, la recherche reste celle des mots.");
        var described=new RelaisVectorIndex(()=>store,Seen) { Sheets=()=>[] };
        described.Wake();
        for (var tries=0;described.Working && tries<1200;tries++) await Task.Delay(50);
        Check(described.Problem.Length==0 && (await store.RelaisDescriptionsWantedAsync(RelaisVectors.Model,default)).Count==0,
            "Chaque ticket confirmé a le vecteur de sa description, ouvert ou non.");
        var meant=await Meant(Judge(4f));
        Check(meant.Mode=="incidents" && meant.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9486"]) && meant.Similar[0].Passages.Count==1,
            "Le sens trouve un ticket ouvert dit avec d’autres mots : "+string.Join(",",meant.Similar.Select(m=>m.Ticket.Id)));
        Check((await Meant(Judge(-6f))).Similar.All(m=>m.Ticket.Id!="9486") && (await Meant(null)).Similar.All(m=>m.Ticket.Id!="9486")
            && (await Meant(Judge(4f),vectors:false)).Similar.All(m=>m.Ticket.Id!="9486")
            && (await Meant((_,_,_)=>throw new IOException("moteur arrêté"))).Similar.All(m=>m.Ticket.Id!="9486"),
            "Un ticket proche que le reclasseur ne confirme pas n’est jamais montré ; sans lui, sans vecteurs ou en panne, les mots seuls décident.");
        // What the words place stays when the reranker confirms nothing, unless it finds it foreign to the request.
        await Add(site,"9487",2,"Hotte du labo","La hotte aspirante du laboratoire vibre fort au démarrage.");
        described.Wake();
        for (var tries=0;described.Working && tries<1200;tries++) await Task.Delay(50);
        const string hood="Y a-t-il un ticket sur la hotte aspirante du laboratoire qui vibre au démarrage ?";
        Task<RelaisLocalAnswer> Worded(Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>>? rank)=>
            TicketLibraryRelaisAssistant.AskAsync(store,installation,hood,"",default,talk:forbid with { Rank=rank, Vectors=Seen });
        Check((await Worded(null)).Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9487"]),
            "Prémisse : sans reclasseur, les mots seuls retiennent bien le ticket de la hotte.");
        Check((await Worded((_,passages,_)=>Task.FromResult<float[]?>(passages.Select(_=>-6f).ToArray()))).Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9487"]),
            "Score -6 pour tous : le ticket retenu par les mots reste montré.");
        var lowered=await Worded((_,passages,_)=>Task.FromResult<float[]?>(passages.Select(_=>-7f).ToArray()));
        Check(lowered.Mode=="incidents" && lowered.Similar.Count==0 && !lowered.Message.StartsWith("Voici",StringComparison.Ordinal),
            "Score -7 pour tous : mode incidents, aucune carte, et le message ne prétend pas avoir trouvé de ticket.");
        Check((await Worded((_,_,_)=>throw new IOException("moteur arrêté"))).Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9487"]),
            "Reclasseur en panne : le ticket retenu par les mots reste montré.");
        // The model reads the tickets found: it keeps the problem asked about, refuses the others, and brings back what the reranker doubts.
        var reads=new List<bool>();
        RelaisWriter Reader(Func<string,bool,string> says)=>(writing,text,_,_)=>
        {
            if (!RelaisPrompts.IsSameProblem(writing)) throw new Exception("Le routage déterministe a lancé un modèle.");
            reads.Add(writing==RelaisPrompts.SameProblemAgain);
            return Task.FromResult(says(text,reads[^1]));
        };
        async Task<string> Read(string question,Func<string,bool,string> says,Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>>? rank,
            Func<IReadOnlyList<string>,CancellationToken,Task<byte[][]?>>? vectors=null)
        {
            reads.Clear();
            var answer=await TicketLibraryRelaisAssistant.AskAsync(store,installation,question,"",default,talk:new RelaisTalk { Write=Reader(says), Rank=rank, Vectors=rank is null ? null : vectors ?? Seen });
            Check(answer.Mode=="incidents" && answer.Message.StartsWith("Voici",StringComparison.Ordinal)==(answer.Similar.Count>0),"Le message ne dit avoir trouvé des tickets que s’il en montre.");
            return string.Join(",",answer.Similar.Select(m=>m.Ticket.Id))+" "+string.Concat(reads.Select(second=>second ? '2' : '1'));
        }
        string Projector(string text,bool second)=>!second && text.StartsWith("Ticket :\n",StringComparison.Ordinal) && text.EndsWith("Question : "+beamer,StringComparison.Ordinal)
            && text.Contains("amphithéâtre",StringComparison.Ordinal) ? "oui" : "non";
        foreach (var score in new[]{4f,-5f,-7.5f})
        {
            var kept=await Read(beamer,Projector,Judge(score));
            var refused=await Read(beamer,(_,_)=>"non",Judge(score));
            Check(kept=="9486 111" && refused==" 11111111","Trois lectures, puis cinq si tous sont refusés, même avec une note extrême : "+kept+" | "+refused);
        }
        var answered=0;
        var partial=await Read(beamer,(_,_)=>answered++<2 ? "non" : throw new IOException("modèle arrêté"),(_,passages,_)=>
            Task.FromResult<float[]?>(passages.Select(p=>p.Contains("amphithéâtre",StringComparison.Ordinal) ? 4f : 3.5f).ToArray()));
        Check(partial==" 111","Après deux refus et une panne, aucun ticket n’est proposé.");
        Check(await Read(beamer,(_,_)=>"peut-être",Judge(4f))==" 1","Une réponse invalide ne confirme aucun ticket.");
        answered=0;
        var halted=await Read(beamer,(_,_)=>answered++>0 ? throw new IOException("modèle arrêté") : "non",Judge(4f));
        Check(halted==" 11","Un refus puis une panne ne rétablissent aucun ticket.");
        answered=0;
        var lower=await Read(beamer,(_,_)=>answered++<2 ? "non" : throw new IOException("modèle arrêté"),(_,passages,_)=>
            Task.FromResult<float[]?>(passages.Select(p=>p.Contains("amphithéâtre",StringComparison.Ordinal) ? 4f : 1.5f).ToArray()));
        Check(lower==partial,"Une autre note ne remplace pas un oui.");
        Check(await Read(hood,(_,_)=>"non",null)==" 1" && await Read(hood,(_,_)=>"oui",null)=="9487 1" && await Read(hood,(_,_)=>"",null)==" 1",
            "Sans reclasseur, seul un oui valide confirme le ticket.");
        // The reranker turned off or absent: the meaning still finds a ticket worded otherwise, and the model still judges it.
        foreach (var (says,expected) in new (Func<string,bool,string>,string)[]{(Projector,"9486"),((_,_)=>"non","")})
        {
            var unranked=await TicketLibraryRelaisAssistant.AskAsync(store,installation,beamer,"",default,talk:new RelaisTalk { Write=Reader(says), Vectors=Seen });
            Check(string.Join(",",unranked.Similar.Select(m=>m.Ticket.Id))==expected,"Sans reclasseur, le sens propose et le modèle décide : "+string.Join(",",unranked.Similar.Select(m=>m.Ticket.Id)));
        }
        // A solved ticket that the model recognises also shows the solution recorded in it; a formula of closure is none.
        const string fuse="Le fusible de la commande du rideau a été remplacé, puis la course recalibrée.";
        await Add(site,"9521",5,"Rideau de scène bloqué","Le rideau motorisé de la scène reste coincé à mi-hauteur.",fuse);
        await Add(site,"9522",6,"Rideau de scène sans réponse","Le rideau motorisé de la scène ne répond plus à la télécommande.","Bonjour, suite à votre accord, nous clôturons votre ticket.");
        Task<RelaisLocalAnswer> Curtain(RelaisTalk talk)=>TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur le rideau motorisé de la scène ?","",default,talk:talk);
        var curtain=await Curtain(new() { Write=Reader((_,_)=>"oui") });
        var solved=curtain.Similar.ToDictionary(m=>m.Ticket.Id,m=>m.Passages);
        Check(solved.Count==2 && solved["9521"].Count==2 && solved["9521"][0].Section=="Description du ticket" && solved["9521"][1]==new RelaisMentionPassage("Rubrique Solution",fuse)
            && solved["9522"].Single().Section=="Description du ticket" && curtain.Sources.Count==0 && curtain.Message.Contains("solution enregistrée",StringComparison.Ordinal),
            "Ticket résolu reconnu par le modèle : sa solution est citée mot pour mot, une formule de clôture ne l’est pas.");
        var unread=await Curtain(forbid);
        Check(unread.Similar.Count==2 && unread.Similar.All(m=>m.Passages.Single().Section=="Description du ticket") && !unread.Message.Contains("solution enregistrée",StringComparison.Ordinal),
            "Sans lecture du modèle, un ticket retenu par les mots ne montre que sa description.");
        foreach (var twin in new[]{"9531","9532"}) await Add(site,twin,2,"Store de la verrière cassé","Le store de la verrière est cassé et pend dans le vide.");
        var twins=await Read("Y a-t-il un ticket sur le store cassé de la verrière ?",(_,_)=>"oui",null);
        Check(twins is "9531,9532 1" or "9532,9531 1","Deux tickets au même texte sont tous deux montrés après une seule lecture : "+twins);
        // None of the nearest is the problem asked about: the meaning then brings more.
        for (var n=0;n<8;n++) await Add(site,"949"+n,2,"Clé de régie "+n,"Demande de clé pour la régie, armoire "+n+".");
        await Add(site,"9498",2,"Console muette","Le pupitre de la salle de spectacle ne sort plus aucun son.");
        Task<byte[][]?> Staged(IReadOnlyList<string> texts,CancellationToken _)=>Task.FromResult<byte[][]?>(texts.Select(t=>
            t.Contains("gie",StringComparison.Ordinal) ? new byte[]{127,1} : t.Contains("pupitre",StringComparison.Ordinal) ? new byte[]{120,60} : new byte[]{1,127}).ToArray());
        var staged=new RelaisVectorIndex(()=>store,Staged) { Sheets=()=>[] };
        staged.Wake();
        for (var tries=0;staged.Working && tries<1200;tries++) await Task.Delay(50);
        Task<float[]?> Doubt(string _,IReadOnlyList<string> passages,CancellationToken __)=>Task.FromResult<float[]?>(passages.Select(p=>
            p.Contains("régie",StringComparison.Ordinal) ? -1f : p.Contains("pupitre",StringComparison.Ordinal) ? -.5f : -9f).ToArray());
        string Muted(string text,bool _)=>text.Contains("pupitre",StringComparison.Ordinal) ? "oui" : "non";
        var stage="Y a-t-il un ticket sur la régie qui n’a plus de son ?";
        var widened=await Read(stage,Muted,Doubt,Staged);
        // The nearest by meaning is outside the first three. Five more follow the four refusals.
        Check(widened=="9498 111111111","Aucun des premiers n’est confirmé : la recherche s’élargit et lit aussi ceux qui restaient : "+widened);
        var single=await Read("Y a-t-il un ticket sur la clé de la régie ?",(_,_)=>"oui",Doubt,Staged);
        var listed=await Read("Quels tickets parlent de la clé de la régie ?",(_,_)=>"oui",Doubt,Staged);
        Check(single.Split(',').Length==4 && single.EndsWith(",9486 1111",StringComparison.Ordinal) && listed==single,
            "Les trois premiers et le plus proche par le sens sont lus pour un problème et pour une liste : "+single+" | "+listed);
        // The reranker turned off: eight tickets are closer by meaning than the one that the words find, which is read all the same.
        reads.Clear();
        var behind=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Y a-t-il un ticket sur la hotte aspirante du laboratoire de la régie qui vibre au démarrage ?","",default,
            talk:new RelaisTalk { Write=Reader((text,_)=>text.Contains("aspirante du laboratoire vibre",StringComparison.Ordinal) ? "oui" : "non"), Vectors=Staged });
        Check(string.Join(",",behind.Similar.Select(m=>m.Ticket.Id))=="9487" && reads.Count==3,
            "Sans reclasseur, le ticket trouvé par les mots est lu parmi les premiers : "+string.Join(",",behind.Similar.Select(m=>m.Ticket.Id))+" "+reads.Count);
        var gaps=new[]{6d,7d,4d,-6d};
        var prompts=new List<string>();
        var ranked=await Read("Quels tickets parlent de la clé de la régie ?",(text,_)=>
        {
            RelaisGenerationSettings.TicketReading.Current!.Preference=gaps[prompts.Count];
            prompts.Add(text);
            return gaps[prompts.Count-1]>0 ? "oui" : "non";
        },Doubt,Staged);
        var ids=listed.Split(' ')[0].Split(',');
        Check(ranked==ids[1]+","+ids[0]+" 1111" && prompts.Count==4
            && prompts.All(text=>text.StartsWith("Ticket :\n",StringComparison.Ordinal) && text.EndsWith("\n\nQuestion : Quels tickets parlent de la clé de la régie ?",StringComparison.Ordinal)),
            "Le ticket le mieux reconnu et celui qui l’est presque autant restent proposés, par marge décroissante ; un « oui » plus étroit est écarté : "+ranked);
        Task<byte[]?> Stage(string text,CancellationToken _)=>Task.FromResult<byte[]?>([127,1]);
        RelaisIncidentIntent.Confirmation Say(bool yes)=>(_,ticket,_,_,_)=>Task.FromResult(new RelaisIncidentIntent.Opinion(yes && ticket.Contains("pupitre",StringComparison.Ordinal)));
        var offered=await RelaisIncidentIntent.ReportedAsync(store,installation,"La régie n’a plus de son, que faire ?",default,Doubt,Stage,Say(true));
        Check(offered?.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["9498"])==true
            && await RelaisIncidentIntent.ReportedAsync(store,installation,"La régie n’a plus de son, que faire ?",default,Doubt,Stage,Say(false)) is null
            && await RelaisIncidentIntent.ReportedAsync(store,installation,"La régie n’a plus de son, que faire ?",default,Doubt,Stage) is null,
            "Sans solution vérifiée, un ticket mal noté n’est proposé que si le modèle le confirme.");
        // A solved ticket that the search of solutions places first is read whatever its place here, so long as this search finds it too.
        Task<float[]?> Behind(string _,IReadOnlyList<string> passages,CancellationToken __)=>Task.FromResult<float[]?>(passages.Select(p=>p.Contains("pupitre",StringComparison.Ordinal) ? -6f : -1f).ToArray());
        async Task<string> Led(string question,bool yes,params string[] leading)=>string.Join(",",(await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,Behind,Stage,
            (_,ticket,_,_,_)=>Task.FromResult(new RelaisIncidentIntent.Opinion(yes || !ticket.Contains("pupitre",StringComparison.Ordinal))),leading))!.Similar.Select(m=>m.Ticket.Id));
        const string desk="Le pupitre de la régie n’a plus de son, que faire ?";
        var console=offered!.Similar[0].Key;
        var unled=await Led(desk,true);
        Check(unled.Split(',').Length==3 && !unled.Contains("9498",StringComparison.Ordinal) && await Led(desk,true,console)==unled+",9498" && await Led(desk,false,console)==unled
            && await Led("La régie n’a plus de son, que faire ?",true,console)==unled,
            "Un ticket réglé en tête des solutions est lu s’il est aussi parmi les descriptions trouvées, et montré seulement si le modèle le confirme : "+unled);
        using (var stopped=new CancellationTokenSource())
        {
            var cancelled=false;
            try { await RelaisIncidentIntent.ReportedAsync(store,installation,"La régie n’a plus de son, que faire ?",stopped.Token,Doubt,Stage,(_,_,_,_,ct)=>{ stopped.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(new RelaisIncidentIntent.Opinion(true)); }); }
            catch (OperationCanceledException) { cancelled=true; }
            Check(cancelled,"Une question annulée pendant la lecture s’arrête au lieu de rendre la décision au reclasseur.");
        }
        var noScope=await TicketLibraryRelaisAssistant.AskAsync(store,"",q,"",default,talk:forbid);
        Check(noScope.Similar.Count==0,"L’installation est obligatoire.");
        var vague=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Ça bloque encore, comment faire ?","",default,talk:forbid);
        Check(vague.Mode=="describe" && vague.Similar.Count==0 && vague.Points.Count==0,"Une demande vague attend une précision.");
        Check(RelaisIncidentIntent.Clarification("Ça bloque encore, comment faire ?",true) is null
            && RelaisIncidentIntent.Clarification("Le terminal signale E401, comment faire ?",false) is null
            && RelaisIncidentIntent.Query("Dans le ticket #9201, quelle réparation a été documentée ?") is null
            && RelaisIncidentIntent.Query("Comment réparer le traceur ?") is null,"Un dossier précis, une suite et une demande de procédure gardent leur chemin.");
        using var policy=RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default,"user"));
        var limited=await TicketLibraryRelaisAssistant.AskAsync(store,installation,q,"",default,publicOnly:true);
        Check(limited.Sources.Count==0 && limited.Similar.Count==0,"La recherche de tickets internes reste inaccessible au profil utilisateur.");
    }

    private static void Require(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }

    private static void CheckDescriptionContext()
    {
        const string description="Depuis plusieurs jours, lors des essais réalisés à différentes heures sur la connexion distante, le VPN reste inutilisable, même après vérification des câbles, de la liaison de secours, des identifiants saisis et du profil de connexion ; le même message s’affiche sur plusieurs postes et empêche tout accès aux applications internes après le redémarrage.";
        var keys=new HashSet<string>(["vpn","redemarr"],StringComparer.Ordinal);
        var body=RelaisIncidentDescriptions.Best(description,keys);
        Require(body.Keys.SetEquals(keys) && body.Text.Length<=320 && description.Contains(body.Text,StringComparison.Ordinal)
            && body.Text.Contains("VPN",StringComparison.Ordinal) && body.Text.Contains("redémarrage",StringComparison.Ordinal),
            "23.1 : le contexte ne doit pas évincer des occurrences complètes qui tiennent ensemble dans 320 caractères.");
        const string shortDescription="Le VPN reste indisponible après le redémarrage.";
        var nearby=RelaisIncidentDescriptions.Best(shortDescription,keys);
        Require(nearby.Text==shortDescription && nearby.Keys.SetEquals(keys),
            "23.1 voisin : une description courte reste reproduite intégralement.");
    }

    private static void CheckUnbrokenDescription()
    {
        var keys=new HashSet<string>(["vpn"],StringComparer.Ordinal);
        var description="VPN/"+new string('x',400);
        var body=RelaisIncidentDescriptions.Best(description,keys);
        Require(body.Keys.SetEquals(keys) && body.Text.StartsWith("VPN/",StringComparison.Ordinal)
            && body.Text.Length is > 0 and <=320 && description.Contains(body.Text,StringComparison.Ordinal),
            "23.3 : une chaîne sans espace ne doit pas effacer le mot trouvé.");
        const string shortDescription="VPN/xxxxxxxx";
        var nearby=RelaisIncidentDescriptions.Best(shortDescription,keys);
        Require(nearby.Text==shortDescription && nearby.Keys.SetEquals(keys),
            "23.3 voisin : un bloc court sans espace reste entier.");
        var absent=RelaisIncidentDescriptions.Best(new string('x',400),keys);
        Require(absent.Text.Length==0 && absent.Keys.Count==0,"23.3 voisin : un bloc sans occurrence reste sans extrait.");
    }

    private static void CheckDescriptionPhrases()
    {
        var keys=new HashSet<string>(["vpn","mot-de-passe"],StringComparer.Ordinal);
        var description="VPN "+string.Concat(Enumerable.Repeat("en ",103))+"mot de passe expiré.";
        var body=RelaisIncidentDescriptions.Best(description,keys);
        var shown=TicketLibraryResolutionService.RelaisPositions(body.Text).Select(p=>RelaisIncidentDescriptions.Key(p.Key))
            .Where(keys.Contains).ToHashSet(StringComparer.Ordinal);
        Require(body.Keys.Count==1 && body.Keys.SetEquals(shown) && body.Text.Length<=320
            && description.Contains(body.Text,StringComparison.Ordinal),
            "23.4 : une expression partiellement affichée ne compte pas comme une occurrence complète.");
        var shortDescription="VPN "+string.Concat(Enumerable.Repeat("en ",98))+"mot de passe expiré.";
        var nearby=RelaisIncidentDescriptions.Best(shortDescription,keys);
        Require(nearby.Text==shortDescription && nearby.Keys.SetEquals(keys),
            "23.4 voisin : les deux occurrences complètes restent retenues lorsqu’elles tiennent ensemble.");
        const string multiline="Le mot\nde\npasse est expiré.";
        var split=RelaisIncidentDescriptions.Best(multiline,new HashSet<string>(["mot-de-passe"],StringComparer.Ordinal));
        Require(split.Text==multiline && split.Keys.SetEquals(["mot-de-passe"]),
            "23.4 voisin : les sauts de ligne internes à une expression ne la tronquent pas.");
    }

    private static async Task<TicketLibraryDocument> SaveIncidentAsync(TicketLibraryStore store,string site,string id,string title,string description,
        int? code=2,string status="En cours",params string[][] rows)
    {
        var date=new DateTimeOffset(2026,1,1,9,0,0,TimeSpan.Zero);
        var seed=new TicketLibrarySeed{Ticket=new(id,site+"/front/ticket.form.php?id="+id),Title=title,StatusCode=code,Status=status,
            LastModifiedRaw="2026-01-01 09:00:00",LastModifiedAt=date,LastModifiedReliable=true,LastModifiedPrecision="seconds",ObservedAt=date.AddHours(1)};
        await store.SaveDetailAsync(seed,new TicketDetailResult{Ticket=seed.Ticket,Title=title,ReadAt=date.AddHours(1),
            Tabs=[new(){Key="timeline",Name="Traitement",Loaded=true}],Sections=[new(){Name="Traitement",Kind="timeline",TabKey="timeline",
                Data=new(){Headers=["Type","Date","Auteur","Contenu","Informations","Visibilité"],Rows=[["Description initiale","","",description,"",""],..rows],Complete=true}}]},
            new(){Complete=true,TabsLoaded=1,TabsDiscovered=1},"synthetique");
        var doc=await store.GetAsync(TicketLibraryRules.Key(seed.Ticket),default) ?? throw new InvalidOperationException("Ticket synthétique absent.");
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[127,1])],default);
        return doc;
    }

    private static Func<string,IReadOnlyList<string>,CancellationToken,Task<float[]?>> RankOn(string word,float hit=6f,float miss=-6f) =>
        (_,passages,_)=>Task.FromResult<float[]?>(passages.Select(p=>p.Contains(word,StringComparison.Ordinal)?hit:miss).ToArray());

    private static void Subject()
    {
        Require(RelaisIncidentIntent.Query("Quel dossier encore ouvert parle de pages blanches après impression ?") is { Text: "pages blanches apres impression" },
            "Le verbe au singulier ne fait pas partie du symptôme.");
    }

    private static void ShortProcedure()
    {
        Require(RelaisAdministrativeClosure.RequestsProcedure("Quelle manip a permis de retrouver la barre de menu ?")
            && !RelaisAdministrativeClosure.RequestsProcedure("Quel ticket signale une mauvaise manip ?"),
            "Une manip demandée est une procédure, un ticket demandé reste un dossier.");
    }

    private const string Workshop="https://atelier.example.test/glpi";
    private static async Task OpenEvidenceAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"preuves-ouvert.db"));
        const string description="En lecture, le flux est continu. Le son saute si on reprend le flux enregistré. Le témoin reste bleu.";
        const string first="Après inversion des canaux, le défaut est toujours présent.", last="Journal transmis au support.";
        var doc=await SaveIncidentAsync(store,Workshop,"7811","Micro du pupitre",description,2,"En cours",
            ["Suivi","02/01/2026 10:00","",last,"",""],["Suivi","01/01/2026 09:00","",first,"",""]);
        var answer=await RelaisIncidentIntent.FindAsync(store,doc.Installation,new("témoin bleu",[]),"Le témoin est bleu ?",default,
            confirm:(_,_,_,_,_)=>Task.FromResult(new RelaisIncidentIntent.Opinion(true,5)));
        Require(answer.Similar.Single().Passages.SequenceEqual([new("Description du ticket",description),new("Suivi du 01/01/2026",first),
            new("Suivi du 02/01/2026",last)]),"La carte conserve les deux aspects du symptôme, le constat daté et le dernier suivi.");
    }

    private static async Task PendingAlternativeAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"ecart-etat.db"));
        var doc=await SaveIncidentAsync(store,Workshop,"7821","Molette bloquée","Le bouton ne tourne plus au froid.",4,"En attente");
        await SaveIncidentAsync(store,Workshop,"7822","Verrou cassé","La porte n’ouvre plus.");
        var gap=5d; var accepted="Molette";
        Task<RelaisLocalAnswer> Ask(string question)=>RelaisIncidentIntent.FindAsync(store,doc.Installation,
            RelaisIncidentIntent.Query(question)!,question,default,RankOn("Molette"),(_,_)=>Task.FromResult<byte[]?>([127,1]),
            (_,text,_,_,_)=>Task.FromResult(text.Contains(accepted) ? new RelaisIncidentIntent.Opinion(true,gap) : new(false,-8)));
        const string ask="Quel dossier en cours parle du bouton qui ne tourne plus au froid ?";
        var alternate=await Ask(ask);
        Require(alternate.Similar is [{Ticket.Id:"7821",State:"En attente"}] && alternate.Message.Contains("en cours")
            && alternate.Message.Contains("En attente") && alternate.Message.Contains("Aucun") && alternate.Sources.Count==0,
            "Si le seul dossier reconnu est en attente, indiquer clairement que rien ne correspond au statut demandé.");
        Require((await Ask("Quels dossiers en cours parlent du bouton qui ne tourne plus au froid ?")).Similar.Count==0
            && (await Ask("Quel dossier en cours uniquement parle du bouton qui ne tourne plus au froid ?")).Similar.Count==0,
            "Une liste ou une contrainte explicite ne montre aucun dossier hors filtre.");
        gap=1;
        Require((await Ask(ask)).Similar.Count==0,"Une ressemblance incertaine ne justifie jamais un autre statut.");
        gap=5; accepted="Verrou";
        Require((await Ask(ask)).Similar is [{Ticket.Id:"7822"}],"Le statut demandé reste prioritaire.");
    }

    private static async Task OriginalDescriptionAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"classement-initial.db"));
        for(int i=0;i<9;i++) await SaveIncidentAsync(store,Workshop,"785"+i,"Appareil "+i,"Un autre défaut.");
        var doc=await SaveIncidentAsync(store,Workshop,"7860","Lecteur figé","Très lent après validation.",2,"En cours",
            ["Suivi","03/01/2026 10:00","","Transmission à l'équipe de garde.","",""]);
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[1,127])],default);
        var answer=await RelaisIncidentIntent.FindAsync(store,doc.Installation,new("blocage après le scan",[]),"Quel dossier parle d'un blocage après le scan ?",default,
            (_,texts,_)=>Task.FromResult<float[]?>(texts.Select(t=>t==RelaisIncidentIntent.ReadText(doc)?6f:-6f).ToArray()),
            (_,_)=>Task.FromResult<byte[]?>([127,1]),(_,text,_,_,_)=>Task.FromResult(
                text.Contains("Lecteur figé") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8)));
        Require(answer.Similar is [{Ticket.Id:"7860"}],"Un transfert sans rapport ne doit pas diluer une description au second classement.");
    }

    private static async Task ProcedureSymptomAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"procedure-symptome.db"));
        for(int i=0;i<7;i++) await SaveIncidentAsync(store,Workshop,"790"+i,"Imprimante "+i,"Un autre défaut.");
        var doc=await SaveIncidentAsync(store,Workshop,"7910","Débit faible","Le transfert ralentit.",6,"Clos",
            ["Solution","03/01/2026 10:00","","Redémarrer le boîtier.","",""]);
        var unrelated=await SaveIncidentAsync(store,Workshop,"7911","Badge égaré","Le badge a disparu.",2,"En cours",
            ["Suivi","02/01/2026 12:00","","Bureau situé près du routeur.","",""]);
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(unrelated.Key,false,unrelated.ContentHash,[1,127])],default);
        var answer=await RelaisIncidentIntent.ReportedAsync(store,doc.Installation,"Comment réparer le routeur ?",default,
            (_,texts,_)=>Task.FromResult<float[]?>(texts.Select(t=>t.Contains("routeur") || t.Contains("Imprimante") ? 6f : t.Contains("Débit faible") ? 1f : -8f).ToArray()),
            (_,_)=>Task.FromResult<byte[]?>([127,1]),(_,text,_,_,_)=>Task.FromResult(
                text.Contains("Débit faible") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8)),mayCite:true);
        Require(answer is not null && (answer.Sources.Count>0 || answer.Similar is [{Ticket.Id:"7910"}]),
            "En dépannage, une mention en passant dans un suivi ne doit pas déclasser le symptôme initial.");
        var reads=new List<string>();
        var incidents=await RelaisIncidentIntent.FindAsync(store,doc.Installation,new("routeur",[]),"Quel incident concerne le routeur ?",default,
            (_,texts,_)=>Task.FromResult<float[]?>(texts.Select(t=>t.Contains("routeur") || t.Contains("Imprimante") ? 6f : t.Contains("Débit faible") ? 1f : -8f).ToArray()),
            (_,_)=>Task.FromResult<byte[]?>([127,1]),(_,text,_,_,_)=>
            {
                reads.Add(text);
                return Task.FromResult(text.Contains("Débit faible") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8));
            });
        Require(incidents.Similar is [{Ticket.Id:"7910"}] && !reads.Any(t=>t.Contains("Badge égaré")),
            "Une mention incidente dans un suivi ne déplace aucun dossier et ne déclenche pas de lecture quand le symptôme a été reconnu.");
    }

    private static async Task ProcedureTitleAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"procedure-titre.db"));
        for(int i=0;i<10;i++) await SaveIncidentAsync(store,Workshop,"787"+i,"Armoire "+i,"Une autre panne.");
        var doc=await SaveIncidentAsync(store,Workshop,"7880","Portillon","La gâche ne se déverrouille plus.",6,"Clos",
            ["Solution","03/01/2026 10:00","","Réaligner le capteur du badge puis contrôler la fermeture.","",""]);
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[1,127])],default);
        await store.RelaisSaveVectorsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[127,1])],default);
        const string question="Quelle manipulation a rétabli l'accès aux bureaux ?";
        Task<RelaisLocalAnswer?> Ask(bool exclude) => RelaisIncidentIntent.ReportedAsync(store,doc.Installation,question,default,RankOn("Armoire"),
            (_,_)=>Task.FromResult<byte[]?>([127,1]),(asked,text,_,_,_)=>Task.FromResult(
                asked==question && text.Contains("Portillon") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8)),
            title:_=>Task.FromResult("Problème de badge d'accès"),excluded:exclude ? new HashSet<string>{doc.Key} : null,mayCite:true);
        var answer=await Ask(false);
        Require(answer is not null && (answer.Sources.Count>0 || answer.Similar is [{Ticket.Id:"7880"}]),
            "Après refus, chercher aussi le titre du problème parmi les solutions et faire confirmer le dossier sur la question originale.");
        Require(await Ask(true) is null,"Un ticket écarté ne réapparaît pas par le titre de sa solution.");

        // The title can also match the description of the incident better than its solution.
        for(int i=0;i<2;i++)
        {
            var other=await SaveIncidentAsync(store,Workshop,"789"+i,"Autre panne "+i,"Défaut indépendant.",6,"Clos",
                ["Solution","03/01/2026 10:00","","Remplacer la lampe.","",""]);
            await store.RelaisSaveVectorsAsync(RelaisVectors.Model,[new(other.Key,false,other.ContentHash,[1,127])],default);
        }
        var described=await RelaisIncidentIntent.ReportedAsync(store,doc.Installation,question,default,RankOn("Armoire"),
            (text,_)=>Task.FromResult<byte[]?>(text=="Accès bloqué" ? [1,127] : [127,1]),
            (_,text,_,_,_)=>Task.FromResult(text.Contains("Portillon") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8)),
            title:_=>Task.FromResult("Accès bloqué"),mayCite:true);
        Require(described is not null && (described.Sources.Count>0 || described.Similar is [{Ticket.Id:"7880"}]),
            "Une solution proche du titre ne doit pas évincer la description qui explique réellement le problème.");
    }

    private static async Task SecondReadingAsync(string root)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"classement-suivis.db"));
        for(int i=0;i<9;i++) await SaveIncidentAsync(store,Workshop,"783"+i,"Appareil "+i,"Un autre défaut.");
        var doc=await SaveIncidentAsync(store,Workshop,"7840","Transport bloqué","Les rouleaux vibrent.",4,"En attente",
            ["Suivi","03/01/2026 10:00","","L’essai sur les deux supports confirme une feuille froissée.","",""]);
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[1,127])],default);
        var answer=await RelaisIncidentIntent.FindAsync(store,doc.Installation,new("feuille froissée",[]),"Quel ticket parle de deux supports ?",default,
            RankOn("deux supports"),(_,_)=>Task.FromResult<byte[]?>([127,1]),(_,text,_,_,_)=>Task.FromResult(
                text.Contains("deux supports") ? new RelaisIncidentIntent.Opinion(true,5) : new(false,-8)));
        Require(answer.Similar is [{Ticket.Id:"7840"}],"Le classement du second tour doit trouver le symptôme précisé dans un suivi.");
    }

    private static async Task CheckActiveTicketsAsync(string root,string site)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"incidents-statut.db"));
        var active=await SaveIncidentAsync(store,site,"7602","Lecteur en panne","Le badge est rejeté.");
        await SaveIncidentAsync(store,site,"7604","Lecteur en réparation","Le badge est rejeté.",4,"En attente");
        foreach (var code in new[] {5,6})
            await SaveIncidentAsync(store,site,"760"+code,"Lecteur réparé","Le badge est rejeté.",code,code==5 ? "Résolu" : "Clos",
                ["Solution","","","Remplacez le lecteur de badge.","",""]);
        foreach (var (question,expected) in new (string,string[])[]
        {
            ("Vous voyez des tickets en cours sur le lecteur de badge ?",["7602"]),
            ("Un incident en attente concernant le lecteur de badge ?",["7604"]),
            ("Quel signalement en suspens concerne le lecteur de badge ?",["7604"]),
            ("Quelles demandes restent ouvertes sur le lecteur de badge ?",["7602","7604"])
        })
        {
            var read=new List<string>();
            var answer=await TicketLibraryRelaisAssistant.AskAsync(store,active.Installation,question,"",default,talk:new()
            {
                Write=(writing,text,_,_)=>
                {
                    if (RelaisPrompts.IsUnderstanding(writing)) return Task.FromResult("recherche | lecteur | Badge rejeté");
                    if (RelaisPrompts.IsSameProblem(writing)) read.Add(text);
                    return Task.FromResult("oui");
                }
            });
            Require(read.Count==expected.Length && read.All(t=>!t.Contains("Lecteur réparé")) && answer.Sources.Count==0
                && answer.Similar.Select(t=>t.Ticket.Id).ToHashSet().SetEquals(expected),
                "Seuls les dossiers du statut demandé sont lus et montrés.");
        }
        var titles=0;
        var readings=new List<string>();
        var refused=await TicketLibraryRelaisAssistant.AskAsync(store,active.Installation,"Des tickets en cours sur le badge ?","",default,talk:new()
        {
            Rank=RankOn("Lecteur"),
            Vectors=(texts,_)=>Task.FromResult<byte[][]?>(texts.Select(_=>new byte[]{127,1}).ToArray()),
            Write=(writing,text,_,_)=>
            {
                if (RelaisPrompts.IsUnderstanding(writing)) { titles++; return Task.FromResult("recherche | lecteur | Badge rejeté"); }
                if (RelaisPrompts.IsSameProblem(writing)) readings.Add(text);
                return Task.FromResult("non");
            }
        });
        Require(titles==1 && readings.Count>0 && readings.All(t=>t.Contains(active.Seed.Title)) && refused.Similar.Count==0,
            "Un titre sans statut ne rouvre pas les autres dossiers après un refus.");
    }

    private static async Task VerifierLecturesParTitreAsync(string root,string site)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"incidents-titre.db"));
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        const string question="La porte du local reste fermée malgré mon badge.",title="Lecteur de badges en panne";
        // Three refusals, then five more, all ranked ahead of the three closest to the title.
        var cabinets=Enumerable.Range(0,8).Select(n=>"Armoire "+n).ToList();
        for (var i=0;i<cabinets.Count;i++)
            await SaveIncidentAsync(store,site,"730"+i,cabinets[i],"La serrure de l’armoire "+i+" coince.");
        var first=await SaveIncidentAsync(store,site,"7311","Lecteur éteint","Le voyant du lecteur ne s’allume plus.");
        var second=await SaveIncidentAsync(store,site,"7312","Accès refusé","Le lecteur refuse les cartes du personnel.");
        var third=await SaveIncidentAsync(store,site,"7313","Portillon bloqué","Le portillon ne pivote plus.");
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[
            new(first.Key,false,first.ContentHash,[1,127]),
            new(second.Key,false,second.ContentHash,[30,127]),
            new(third.Key,false,third.ContentHash,[60,127])],default);
        Task<byte[]?> Meaning(string text,CancellationToken _)=>Task.FromResult<byte[]?>(text==title ? [1,127] : [127,1]);
        var read=new List<string>();
        RelaisIncidentIntent.Confirmation confirm=(_,ticket,_,_,_)=>
        {
            var name=ticket.Split('\n')[0];
            read.Add(name);
            return Task.FromResult(new RelaisIncidentIntent.Opinion(name==second.Seed.Title));
        };
        var rank=RankOn("Armoire");
        var without=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,confirm);
        Require(without is null && read.Count==8 && read.ToHashSet().SetEquals(cabinets),
            "Sans titre, seuls les trois premiers tickets puis les cinq suivants sont lus.");
        var queries=new List<string>();
        await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,
            (text,ct)=>{ queries.Add(text); return Meaning(text,ct); },confirm,title:_=>Task.FromResult(question));
        Require(queries.Count==1,"Un titre identique à la question ne relance pas le calcul du sens.");
        read.Clear();
        var offered=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,confirm,title:_=>Task.FromResult(title));
        Require(read.Count==10 && read.ToHashSet().SetEquals([..cabinets,first.Seed.Title,second.Seed.Title])
            && offered?.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["7312"])==true,
            "Au second tour, les deux plus proches du titre sont lus au-delà du cinquième rang, le troisième est ignoré et seul le ticket reconnu est montré.");

        var direct=0;
        var thoughts=0;
        var widened=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,(_,_,again,think,_)=>
        {
            if (think) thoughts++;
            else if (!again) direct++;
            var gap=think || again ? -8 : direct switch { 1=>.6, 4=>7, _=>-8 };
            return Task.FromResult(new RelaisIncidentIntent.Opinion(gap>0,gap,think));
        });
        Require(direct==4 && thoughts==1 && widened?.Similar.Count==1,
            "Un oui écarté par réflexion laisse lire le quatrième ticket.");
        direct=thoughts=0;
        var exhausted=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,(_,_,_,think,_)=>
        {
            if (think) thoughts++;
            else direct++;
            return Task.FromResult(think ? new RelaisIncidentIntent.Opinion(false,-8,true) : new(true,1));
        });
        Require(direct==8 && thoughts==2 && exhausted is null,
            "Les deux tours partagent les deux réflexions sans rétablir les oui écartés.");
        direct=thoughts=0;
        var interrupted=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,(_,_,_,think,_)=>
        {
            if (think) { thoughts++; return Task.FromResult(new RelaisIncidentIntent.Opinion(false,-8,true)); }
            if (++direct==5) throw new IOException("Lecture interrompue");
            return Task.FromResult(new RelaisIncidentIntent.Opinion(true,.5));
        });
        Require(direct==5 && thoughts==2 && interrupted is null,
            "Budget épuisé, une panne ne valide pas un oui incertain.");

        // The fourth reading starts the second round. A list still needs the remaining tickets.
        RelaisIncidentIntent.Confirmation clear=(_,ticket,_,_,_)=>
        {
            read.Add(ticket);
            return Task.FromResult(new RelaisIncidentIntent.Opinion(read.Count>=4,read.Count>=4 ? 6 : -6));
        };
        read.Clear();
        var stopped=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,clear);
        Require(read.Count==4 && stopped?.Similar.Count==1,"Au second tour aussi, un oui à six points suffit pour un problème décrit.");
        read.Clear();
        var listed=await RelaisIncidentIntent.FindAsync(store,installation,new("badge",[]),question,default,rank,Meaning,clear);
        Require(read.Count==8 && listed.Similar.Count==5,"Une liste poursuit les cinq lectures du second tour.");

        foreach (var throws in new[]{false,true})
        {
            read.Clear();
            var rankings=0;
            Task<float[]?> Interrupted(string query,IReadOnlyList<string> texts,CancellationToken ct)=>
                ++rankings==1 ? rank(query,texts,ct) : throws ? throw new IOException() : Task.FromResult<float[]?>(null);
            var result=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,Interrupted,Meaning,confirm,title:_=>Task.FromResult(title));
            Require(rankings==2 && read.Count==10 && read.ToHashSet().SetEquals([..cabinets,first.Seed.Title,second.Seed.Title])
                && result?.Similar is [var kept] && kept.Key==second.Key,
                "Les deux voisins du titre restent lus sans second classement.");
        }
        read.Clear();
        await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,confirm,
            title:_=>Task.FromResult(title),excluded:new HashSet<string>{first.Key});
        Require(read.Count==10 && read.ToHashSet().SetEquals([..cabinets,second.Seed.Title,third.Seed.Title]),
            "Un dossier exclu ne prend pas la place d’un voisin du titre.");

        var calls=new List<RelaisWriting>();
        var talk=new RelaisTalk
        {
            Rank=rank,
            Vectors=(texts,_)=>Task.FromResult<byte[][]?>(texts.Select(t=>t==title ? new byte[]{1,127} : [127,1]).ToArray()),
            Write=(writing,text,_,_)=>
            {
                calls.Add(writing);
                return Task.FromResult(writing==RelaisPrompts.Understand ? "recherche | badge | "+title
                    : text.Contains(second.Seed.Title,StringComparison.Ordinal) ? "oui" : "non");
            }
        };
        var local=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Quels tickets parlent du badge ?","",default,talk:talk);
        Require(calls.IndexOf(RelaisPrompts.Understand)==3 && calls.Count(w=>w==RelaisPrompts.Understand)==1
            && local.Similar is [var match] && match.Key==second.Key,"La liste demande un titre au modèle seulement après les premiers refus.");
        calls.Clear();
        var expired=await TicketLibraryRelaisAssistant.AskAsync(store,installation,"Quels tickets parlent du badge ?","",default,talk:talk with
        {
            Write=(writing,_,_,_)=>
            {
                calls.Add(writing);
                return writing==RelaisPrompts.Understand ? throw new TimeoutException() : Task.FromResult("non");
            }
        });
        Require(calls.Count==4 && calls[^1]==RelaisPrompts.Understand && expired.Similar.Count==0,
            "Après expiration du titre, le modèle ne lit plus de ticket.");
        calls.Clear();
        var fallback=await RelaisAnswer.AskAsync(store,installation,question,talk,false,default,null);
        Require(calls.Count(w=>w==RelaisPrompts.Understand)==1 && fallback.Similar is [var found] && found.Key==second.Key,
            "Le repli réutilise le titre de la première lecture.");

        for (var i=0;i<22;i++) await SaveIncidentAsync(store,site,(7350+i).ToString(),"Casier "+i,"La clé du casier "+i+" tourne mal.");
        var journal=new RelaisJournal();
        using (RelaisJournal.Use(journal))
            await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,confirm,title:_=>Task.FromResult(title));
        Require(journal.Steps().Where(s=>s!["parSens"] is not null).Select(s=>s!["parSens"]!.AsArray().Count).SequenceEqual([32,32]),
            "La question et le titre cherchent chacun les 32 descriptions les plus proches.");
    }

    private static async Task VerifierEcartsDesTicketsReconnusAsync(string root,string site)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"incidents-ecarts.db"));
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        await SaveIncidentAsync(store,site,"7401","Borne nord","La borne nord ne délivre plus de reçu.");
        await SaveIncidentAsync(store,site,"7402","Borne sud","La borne sud imprime des reçus blancs.");
        const string question="La borne n’imprime plus les reçus.";
        var rank=RankOn("nord");
        Task<byte[]?> Meaning(string text,CancellationToken _)=>Task.FromResult<byte[]?>([127,1]);
        RelaisIncidentIntent.Confirmation Recognise(double? north,double? south)=>(_,ticket,_,_,_)=>
            Task.FromResult(new RelaisIncidentIntent.Opinion(true,ticket.Contains("nord",StringComparison.Ordinal) ? north : south));
        async Task<string[]> Reported(double? north,double? south)=>
            (await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,Recognise(north,south)))!
                .Similar.Select(m=>m.Ticket.Id).ToArray();
        Require((await Reported(6,1)).SequenceEqual(["7401"]),"Pour un problème décrit, seul le premier ticket reste avec des écarts de 6 et 1.");
        Require((await Reported(6,7)).SequenceEqual(["7401"]),"À six points exactement, le second dossier n’est plus lu.");
        Require((await Reported(5.9,7)).SequenceEqual(["7402","7401"]),"Sous six points, le suivant peut encore passer devant.");
        Require((await Reported(5,3)).SequenceEqual(["7401"]),"Une différence de deux points exclut déjà le second ticket.");
        Require((await Reported(5,3.5)).SequenceEqual(["7401","7402"]),"À moins de deux points du premier, le second ticket reste proposé.");
        Require((await Reported(6.5,6)).SequenceEqual(["7401"]),"Un problème décrit reconnu nettement dès le premier ticket ne fait pas lire le suivant.");
        Require((await Reported(null,null)).SequenceEqual(["7401","7402"]),"Sans écart mesuré, les deux tickets reconnus restent proposés.");
        Require((await Reported(5,null)).SequenceEqual(["7401"]),"Un avis sans marge ne rejoint pas un oui mesuré.");
        async Task<string[]> Requested(double north,double south)=>
            (await RelaisIncidentIntent.FindAsync(store,installation,new("borne",[]),"Quels tickets parlent de la borne ?",default,rank,Meaning,Recognise(north,south)))
                .Similar.Select(m=>m.Ticket.Id).ToArray();
        Require((await Reported(3,1.5)).SequenceEqual(["7401"]),"Le repli écarte le voisin incertain à 1,5 point.");
        Require((await Reported(3,2)).SequenceEqual(["7401","7402"]),"Le repli garde le voisin dès deux points de marge.");
        Require((await Requested(3,1.5)).SequenceEqual(["7401"]),"Une demande de tickets écarte le voisin incertain à 1,5 point.");
        Require((await Requested(3,2)).SequenceEqual(["7401","7402"]),"Une demande de tickets garde le voisin dès deux points de marge.");
        Task<RelaisLocalAnswer> Exists(string text,double? north,double? south)=>
            RelaisIncidentIntent.FindAsync(store,installation,RelaisIncidentIntent.Query(text)!,text,default,rank,Meaning,Recognise(north,south));
        const string example="La borne ne donne plus de reçu, on a un cas ouvert ?";
        var single=await Exists(example,3,2);
        Require(single.Similar is [{ Ticket.Id:"7401" }] && single.SimilarCount==1 && single.Thread?.Shown.Count==1
            && single.Sources.Count==0,"Pour un seul exemple, le ticket le mieux reconnu suffit sans son voisin.");
        Require((await Exists("Y a-t-il un ticket en cours sur la borne ?",2,3)).Similar is [{ Ticket.Id:"7402" }],
            "Le meilleur avis peut arriver après le premier dossier.");
        Require((await Exists("La borne ne donne plus de reçu, on a des cas ouverts ?",3,2)).Similar.Count==2
            && (await Exists(example,3,3)).Similar.Count==2 && (await Exists(example,null,null)).Similar.Count==2,
            "Une liste, une égalité ou des avis sans écart ne départagent pas les tickets reconnus.");
        foreach (var vectors in new[]{true,false})
        {
            var calls=0;
            var firstTitle="";
            var interrupted=await RelaisIncidentIntent.FindAsync(store,installation,new("borne",[]),question,default,RankOn("Borne"),vectors ? Meaning : null,
                (_,ticket,_,_,_)=>
                {
                    if (++calls>1) throw new IOException();
                    firstTitle=ticket.Split('\n')[0];
                    return Task.FromResult(new RelaisIncidentIntent.Opinion(true,7));
                });
            Require(calls==2 && interrupted.SimilarCount==1 && interrupted.Similar is [var seen] && seen.Title==firstTitle,
                "Seul le ticket reconnu avant la panne reste proposé.");
        }
        foreach (var accepted in new[]{false,true})
        {
            var reflections=0;
            var unmeasured=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,rank,Meaning,(_,ticket,_,think,_)=>
            {
                if (think) reflections++;
                return Task.FromResult(think ? new RelaisIncidentIntent.Opinion(accepted,null,true)
                    : ticket.Contains("nord",StringComparison.Ordinal) ? new(true) : new(false,-.5));
            });
            Require(reflections==1 && unmeasured?.Similar.Count==(accepted ? 2 : 1) && unmeasured.Similar.Any(m=>m.Ticket.Id=="7401"),
                "La réflexion sur un autre ticket préserve le oui sans écart.");
        }
        var found=await RelaisIncidentIntent.FindAsync(store,installation,new("borne",[]),"Quels tickets parlent de la borne ?",default,rank,Meaning,Recognise(6,1));
        Require(found.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["7401"]),
            "Une demande explicite de tickets suit la même règle : avec des écarts de 6 et 1, seul le premier reste.");
        var all=await RelaisIncidentIntent.FindAsync(store,installation,new("borne",[]),"Quels tickets parlent de la borne ?",default,rank,Meaning,Recognise(6.5,6));
        Require(all.Similar.Select(m=>m.Ticket.Id).SequenceEqual(["7401","7402"]),
            "Une demande explicite de tickets les lit tous, même après un ticket reconnu nettement.");
        var refused=await RelaisIncidentIntent.FindAsync(store,installation,new("horodateur",[]),question,default,rank,Meaning,
            (_,_,_,_,_)=>Task.FromResult(new RelaisIncidentIntent.Opinion(false)));
        Require(refused.Similar.Count==0 && refused.Message.Contains("résultats examinés",StringComparison.Ordinal),
            "Après lecture, un mot absent ne prouve pas l’absence du problème.");

        var reads=0;
        var eighthTitle="";
        for (var n=0;n<9;n++) await SaveIncidentAsync(store,site,(7410+n).ToString(),"Compteur "+n,"Le compteur clignote dans la salle "+n+".");
        var words=await RelaisIncidentIntent.FindAsync(store,installation,new("compteur",[]),"Quels tickets parlent du compteur ?",default,
            confirm:(_,ticket,_,_,_)=>
            {
                if (++reads==8) eighthTitle=ticket.Split('\n')[0];
                return Task.FromResult(new RelaisIncidentIntent.Opinion(true,reads==8 ? 8 : 3));
            });
        Require(reads==8 && words.SimilarCount==1 && words.Similar is [var best] && best.Title==eighthTitle,
            "Par les mots seuls, le huitième dossier, mieux reconnu, reste seul.");
        reads=0;
        var described=await RelaisIncidentIntent.ReportedAsync(store,installation,"Le compteur clignote.",default,
            confirm:(_,_,_,_,_)=>Task.FromResult(new RelaisIncidentIntent.Opinion(++reads==1,6)));
        Require(reads==1 && described?.Similar.Count==1,
            "Même sans vecteurs, un oui net arrête la lecture du problème décrit.");
    }

    private static async Task VerifierSolutionReconnueAsync(string root)
    {
        using var policy=RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default,"technical"));
        using var setting=RelaisGenerationSettings.Use(new("off"));
        var path=Path.Combine(root,"incidents-solution");
        const string question="Quel dépannage a supprimé les vibrations de la trieuse à vide ?";
        const string repair="Remplacer le ressort. Vérifier la trieuse à vide.";
        const string other="Changer le rouleau.";
        var target=new RelaisQualityChecks.Ticket("7602","","Trieuse","Atelier","La trieuse vibre à vide.",[],repair,1);
        var neighbour=target with { Id="7601", Description="La trieuse vibre en charge.", Solution=other };
        var (store,installation)=await RelaisQualityChecks.OpenAsync(path,new([neighbour,target],[]));
        var solved=(await store.GetAsync(ObjectIdentity.Key(installation,"Ticket",target.Id)))!;
        async Task Index()
        {
            foreach (var id in new[]{neighbour.Id,target.Id})
            {
                var doc=(await store.GetAsync(ObjectIdentity.Key(installation,"Ticket",id)))!;
                await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model,[new(doc.Key,false,doc.ContentHash,[127,1])],default);
            }
        }
        await Index();
        var reads=0;
        double? first=1,second=4;
        var talk=new RelaisTalk
        {
            Rank=RankOn("en charge"), Vectors=(texts,_)=>Task.FromResult<byte[][]?>(texts.Select(_=>new byte[]{127,1}).ToArray()),
            Write=(writing,text,_,_)=>
            {
                Require(RelaisPrompts.IsSameProblem(writing),"La citation ne demande aucune rédaction.");
                reads++;
                var gap=text.Contains(other) ? first : second;
                RelaisGenerationSettings.TicketReading.Current!.Preference=gap;
                return Task.FromResult(gap<0 ? "non" : "oui");
            }
        };
        Task<RelaisLocalAnswer> Ask(string text)=>TicketLibraryRelaisAssistant.AskAsync(store,installation,text,"",default,talk:talk);
        var answer=await Ask(question);
        Require(reads==2 && answer.Mode=="written" && answer.Sources.Single().Key==solved.Key && answer.Points.Single().SourceKey==solved.Key
            && answer.Message.Contains("[1]") && answer.Message.Contains("Remplacer le ressort.") && answer.Message.Contains("Vérifier la trieuse à vide.")
            && !answer.Message.Contains(other) && answer.Similar.Count==0 && answer.Thread!.Cited.SequenceEqual([solved.Key]),
            "Seul le dossier nettement reconnu fournit sa solution.");
        foreach (var listing in new[]{"Quel dossier décrit les vibrations de la trieuse ?","Liste les dépannages sur la trieuse.","Quels dépannages sur la trieuse ?","Quels tickets clos parlent de la trieuse ?"})
            Require(await Ask(listing) is { Mode:"incidents", Sources.Count:0, Similar.Count:1 },"Une recherche de dossiers reste une liste.");
        Require(RelaisIncidentIntent.Query("Quel dépannage a été fait dans le dossier 7601 ?") is null
            && RelaisIncidentIntent.Query("Quel dépannage a été fait dans ce dossier ?") is null,"Le dossier désigné reste prioritaire.");
        first=3;
        Require(await Ask(question) is { Sources.Count:0, Similar.Count:2 },"Deux dossiers proches empêchent la citation.");
        first=-8;
        foreach (var gap in new double?[]{null,1.9,-8})
        {
            second=gap;
            Require((await Ask(question)).Sources.Count==0,"Un avis absent, faible ou négatif ne suffit pas.");
        }
        second=2;
        Require((await Ask(question)).Sources.Single().Key==solved.Key,"Au seuil, la solution unique est citée.");
        var request=RelaisIncidentIntent.Query(question)!;
        Task<byte[]?> Meaning(string _,CancellationToken ct)=>Task.FromResult<byte[]?>([127,1]);
        var unconfirmed=await RelaisIncidentIntent.FindAsync(store,installation,request,question,default,talk.Rank,Meaning);
        Require(unconfirmed.Sources.Count==0,"Le reclassement seul ne permet aucune citation.");
        var tried=RelaisThread.After(null,question,question,"Déjà essayé.",[solved.Key]);
        var blocked=await TicketLibraryRelaisAssistant.AskAsync(store,installation,question,"",default,talk:talk with { Thread=tried });
        Require(blocked.Sources.Count==0,"Une solution déjà essayée ne revient pas en citation.");
        var failed=await RelaisIncidentIntent.FindAsync(store,installation,request,question,default,talk.Rank,Meaning,
            (_,text,_,_,_)=>text.Contains(other) ? Task.FromResult(new RelaisIncidentIntent.Opinion(false,-8)) : throw new IOException("Lecture interrompue"));
        Require(failed.Sources.Count==0 && failed.Similar.Count==0,"Un dossier non lu reste sans citation.");
        var interrupted=await RelaisIncidentIntent.FindAsync(store,installation,request,question,default,RankOn("à vide"),Meaning,
            (_,text,_,_,_)=>text.Contains(other) ? throw new IOException("Lecture interrompue") : Task.FromResult(new RelaisIncidentIntent.Opinion(true,5)));
        Require(interrupted.Sources.Count==0 && interrupted.Similar is [var seen] && seen.Key==solved.Key,
            "Une interruption empêche de conclure à un seul dossier reconnu.");
        var excluded=await RelaisIncidentIntent.FindAsync(store,installation,request,question,default,talk.Rank,Meaning,
            RelaisAnswer.Confirmation(talk),excluded:new HashSet<string>{solved.Key});
        Require(excluded.Sources.Count==0 && excluded.Similar.Count==0,"Le reclassement ne reprend pas une solution exclue.");
        const string remedy="Quelle intervention a marché pour les vibrations de la trieuse ?";
        Task<RelaisLocalAnswer?> Report(string text)=>RelaisIncidentIntent.ReportedAsync(store,installation,text,default,
            talk.Rank,Meaning,RelaisAnswer.Confirmation(talk),mayCite:true);
        Require((await Report(remedy))?.Sources is [var source] && source.Key==solved.Key,
            "Une demande d’intervention peut citer le dossier unique.");
        foreach (var mention in new[]{"dans le dossier 7601","sauf le dossier 7602","sauf #7602"})
            Require((await Report(remedy.TrimEnd('?',' ')+" "+mention+" ?"))?.Sources.Count==0,"Une référence explicite ou exclue garde la priorité.");
        var changed=await RelaisIncidentIntent.FindAsync(store,installation,request,question,default,talk.Rank,Meaning,
            async (_,text,_,_,_)=>
            {
                if (text.Contains(other)) return new(false,-8);
                await RelaisQualityChecks.OpenAsync(path,new([target with { Jour=2, Solution="Remplacer le moteur." }],[]));
                return new(true,5);
            });
        Require(changed is { Mode:"changed", Sources.Count:0 },"Une solution modifiée après lecture ne peut être citée.");
        await RelaisQualityChecks.OpenAsync(path,new([target with { Jour=3, Solution="Nous clôturons votre ticket." }],[]));
        await Index();
        Require(await Ask(question) is { Sources.Count:0, Similar.Count:1 },"La clôture administrative reste sans citation.");
    }

    private static async Task CheckChangedAsync(string root,string site)
    {
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        const string question="La trieuse froisse les feuilles.";
        foreach (bool reported in new[]{false,true})
        {
            var store=new TicketLibraryStore(Path.Combine(root,"incident-modifie-"+reported+".db"));
            var before=await SaveIncidentAsync(store,site,"7251","Trieuse bloquée",question,5,"Résolu",
                [reported ? "Suivi" : "Solution","","","Le rouleau de la trieuse a été remplacé.","",""]);
            bool changed=false;
            async Task<string> Write(RelaisWriting writing,string text,CancellationToken ct,Action<string>? written)
            {
                if (RelaisPrompts.IsUnderstanding(writing)) return "recherche | trieuse | Trieuse bloquée";
                if (!RelaisPrompts.IsSameProblem(writing)) throw new Exception("Lecture de ticket attendue.");
                before.Seed.LastModifiedAt=before.Seed.LastModifiedAt?.AddMinutes(1);
                before.Seed.LastModifiedRaw="2026-01-01 09:01:00";
                before.Detail!.Sections[0].Data.Rows[1][0]="Solution";
                before.Detail.Sections[0].Data.Rows[1][3]="Le câble vidéo du moniteur a été remplacé.";
                await store.SaveDetailAsync(before.Seed,before.Detail,before.Coverage,before.ReaderSignature,ct:ct);
                var after=await store.GetAsync(before.Key,ct);
                changed=text.Contains(question,StringComparison.Ordinal) && after is { DetailsCurrent:true } && before.ContentHash!=after.ContentHash;
                return "oui";
            }
            var answer=await TicketLibraryRelaisAssistant.AskAsync(store,installation,
                reported ? question : "Y a-t-il un ticket sur la trieuse ?","",default,talk:new(){ Write=Write });
            Require(changed,"Le dossier doit changer après sa lecture.");
            Require(answer is { Mode:"changed", Similar.Count:0, Sources.Count:0 },
                "Une solution remplacée après la lecture ne doit pas être montrée.");
        }
    }

    private static async Task CheckMentionsAsync(string root,string site)
    {
        var store=new TicketLibraryStore(Path.Combine(root,"incidents-suivis.db"));
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        static string[] Row(string kind,string date,string text)=>[kind,date,"",text,"",""];
        const string description="La trieuse froisse les feuilles.",last="Essai <b>prévu</b> demain.";
        var pending=await SaveIncidentAsync(store,site,"7201","Trieuse bloquée",description,4,"",
            Row("Suivi","01/01/2026 08:00",last),Row("Suivi","31/12/2025 16:00","La trieuse sera examinée."),
            Row("Tâche","","Vérifier le câble."));
        var calls=new List<(string Question,string Text,bool Again)>();
        RelaisIncidentIntent.Confirmation confirm=(question,text,again,_,_)=>{ calls.Add((question,text,again)); return Task.FromResult(new RelaisIncidentIntent.Opinion(true)); };
        async Task<RelaisLocalAnswer> Find(string text,params int[] codes)
        {
            calls.Clear();
            return await RelaisIncidentIntent.FindAsync(store,installation,new(text,codes),text,default,confirm:confirm);
        }
        const string lead="Voici le ticket qui décrit ce problème : #7201. Au relevé du 01/01/2026, il n’est pas résolu : il est « En attente ».";
        const string pendingText="Trieuse bloquée\n"+description+"\nTâche : Vérifier le câble.\nSuivi : La trieuse sera examinée.\nSuivi : "+last;
        const string solvedText="Trieuse lente\nLa trieuse ralentit.\nTâche : "+last;
        var waiting=await Find("trieuse",4);
        Require(waiting.Message==lead && waiting.Similar.Single() is { State:"En attente" } ticket && ticket.Observed==pending.Seed.ObservedAt
            && ticket.Date==pending.Seed.LastModifiedAt && ticket.Passages.SequenceEqual([new("Description du ticket",description),new("Suivi du 01/01/2026",last)])
            && calls.SequenceEqual([("trieuse",pendingText,false)]),"Le modèle lit le dossier entier, seul le dernier suivi daté est affiché : "+waiting.Message);
        calls.Clear();
        const string question="Le papier se chiffonne.";
        var offered=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,(_,_,_)=>Task.FromResult<float[]?>([4f]),
            (_,_)=>Task.FromResult<byte[]?>([127,1]),confirm);
        Require(offered?.Message==lead && offered.Similar.Single().Passages.SequenceEqual(waiting.Similar.Single().Passages)
            && calls.SequenceEqual([(question,pendingText,false)]),"Le ticket retrouvé par le sens garde le même suivi, avec une seule lecture.");
        await SaveIncidentAsync(store,site,"7202","Trieuse lente","La trieuse ralentit.",5,"Résolu",Row("Tâche","01/01/2026 08:00",last));
        var solved=await Find("trieuse",5);
        Require(solved.Message=="Voici le ticket qui décrit ce problème : #7202. Au relevé du 01/01/2026, il est « Résolu »."
            && solved.Similar.Single() is { State:"Résolu", Passages.Count:1 } && calls.SequenceEqual([("trieuse",solvedText,false)]),
            "Un ticket résolu ne reprend pas la tâche.");
        var both=await Find("trieuse");
        Require(both.Message=="Voici les tickets retrouvés dans la bibliothèque. Les passages ci-dessous décrivent les incidents signalés."
            && both.Similar.Select(m=>m.State).ToHashSet().SetEquals(["En attente","Résolu"]) && calls.Count==2
            && calls.Select(c=>c.Text).SequenceEqual(both.Similar.Select(m=>m.Ticket.Id=="7201" ? pendingText : solvedText)),"Deux tickets gardent le message collectif et leur ordre de lecture.");
        await SaveIncidentAsync(store,site,"7203","Minuteur","Le minuteur s’arrête.",null,"");
        var unknown=await Find("minuteur");
        Require(unknown.Similar.Single() is { State:"",Observed:null,Passages.Count:1 } && unknown.Message=="Voici le ticket qui décrit ce problème : #7203."
            && calls.SequenceEqual([("minuteur","Minuteur\nLe minuteur s’arrête.",false)]),"Sans état connu, aucun relevé ni conclusion sur la solution.");
        await SaveIncidentAsync(store,site,"7204","Calibreuse","La calibreuse vibre.",2,"En cours (Attribué)",
            Row("Suivi","01/01/2026 07:00","Premier essai."),Row("Tâche","01/01/2026 08:00","La calibreuse vibre."));
        var duplicate=await Find("calibreuse");
        Require(duplicate.Similar.Single() is { State:"En cours (Attribué)",Passages.Count:1 }
            && calls.SequenceEqual([("calibreuse","Calibreuse\nLa calibreuse vibre.\nSuivi : Premier essai.\nTâche : La calibreuse vibre.",false)]),"Une tâche identique à la description ne la répète pas.");
        var longDescription="La bobine grince."+new string('d',1400);
        var solution="Remplacer le ressort."+new string('s',800);
        await SaveIncidentAsync(store,site,"7205","Bobine",longDescription,5,"Résolu",
            Row("Solution","04/01/2026",solution),Row("Suivi","02/01/2026",new string('a',800)),
            Row("Suivi","01/01/2026","Ancien suivi."),Row("Tâche","03/01/2026","Contrôle\ndu ressort."));
        var ranked=new List<string>();
        calls.Clear();
        var result=await RelaisIncidentIntent.FindAsync(store,installation,new("bobine",[5]),"bobine",default,(_,texts,_)=>
        {
            ranked.AddRange(texts);
            return Task.FromResult<float[]?>(texts.Select(t=>t.StartsWith("Bobine",StringComparison.Ordinal) ? 5f : 0f).ToArray());
        },(_,_)=>Task.FromResult<byte[]?>([127,1]),confirm);
        var dossier=calls.Single(c=>c.Text.StartsWith("Bobine",StringComparison.Ordinal)).Text;
        Require(result.Similar[0].Ticket.Id=="7205" && calls.Count==2 && calls.All(c=>!c.Again)
            && ranked.Single(t=>t.StartsWith("Bobine",StringComparison.Ordinal))==("Bobine\n"+longDescription)[..1200]
            && dossier.Length==2400 && dossier.StartsWith("Bobine\n"+longDescription[..1200]+"\nSuivi : aaa",StringComparison.Ordinal)
            && !dossier.Contains("Ancien suivi",StringComparison.Ordinal)
            && dossier.EndsWith("\nTâche : Contrôle du ressort.\nSolution : "+solution[..600],StringComparison.Ordinal),
            "Le dossier long réserve la solution et les derniers événements, le reclasseur lit le début de la description.");
        var older=await SaveIncidentAsync(store,site,"7206","Mécanisme",longDescription,5,"Résolu",
            Row("Solution","01/01/2026",solution),Row("Suivi","02/01/2026",new string('x',1500)));
        Require(RelaisIncidentIntent.TicketText(older).Contains("\nSolution : "+solution[..600]+"\nSuivi : ",StringComparison.Ordinal),
            "Une solution ancienne garde sa place avant un suivi récent trop long.");
        pending.ConfirmationPending=true;
        var excerpt=new RelaisMentionPassage("Description du ticket",description);
        Require(RelaisNamedTickets.Mention(pending,new HashSet<string>(),excerpt).Passages.SequenceEqual([excerpt]),
            "Un contenu non confirmé n’ajoute aucun suivi.");
    }

    private static async Task CheckRepeatedDescriptionsAsync(string root,string site)
    {
        const string question="Le traceur signale une cartouche vide au démarrage.";
        var installation=ObjectIdentity.Installation(site+"/front/ticket.form.php?id=1");
        var serial=0;
        async Task<RelaisLocalAnswer?> Search(params (string Description,float Score)[] rows)
        {
            var store=new TicketLibraryStore(Path.Combine(root,"incidents-doublons-"+(serial++)+".db"));
            for (var i=0;i<rows.Length;i++) await SaveIncidentAsync(store,site,(7101+i).ToString(System.Globalization.CultureInfo.InvariantCulture),"Incident "+i,rows[i].Description);
            var calls=0;
            var answer=await RelaisIncidentIntent.ReportedAsync(store,installation,question,default,(_,passages,_)=>
            {
                calls++;
                return Task.FromResult<float[]?>(passages.Select(p=>rows[Enumerable.Range(0,rows.Length)
                    .Single(i=>p.StartsWith("Incident "+i+"\n",StringComparison.Ordinal))].Score).ToArray());
            },(_,_)=>Task.FromResult<byte[]?>([127,1]));
            Require(calls==1,"04 : le contrôle doit passer par les descriptions vectorisées et le reclasseur.");
            return answer;
        }
        Require(await Search((question,-1f)) is { Similar.Count: >0 },"04 voisin : un candidat unique confirmé à -1 reste proposé.");
        Require(await Search((question,-1f),(question,-1f)) is { Similar.Count: >0 },
            "04 : ajouter une description identique ne doit pas faire disparaître l’incident proposé.");
        var repeated=await Search((question,-1f),("  LE TRACEUR\tSIGNALE UNE CARTOUCHE VIDE AU DÉMARRAGE.  ",-1f),("Le clavier reste bloqué.",-6f));
        Require(repeated is { Similar.Count: >0 } && repeated.Similar.All(m=>m.Ticket.Id is "7101" or "7102"),
            "04 : l’avance se mesure sur la première description différente, en ignorant casse et blancs.");
        Require(await Search((question,-1f),("Le traceur signale une cartouche vide après le nettoyage.",-1f)) is null,
            "04 voisin : deux descriptions différentes à scores proches restent ambiguës.");
        foreach (var other in new[] {question.Replace("démarrage","demarrage",StringComparison.Ordinal),question.Replace(".","!",StringComparison.Ordinal)})
            Require(await Search((question,-1f),(other,-1f)) is null,
                "04 voisin : les accents et la ponctuation distinguent toujours les descriptions.");
        Require(await Search((question,-5f),(question,-5f)) is null,
            "04 voisin : les doublons ne relèvent pas un score inférieur au seuil d’accord.");
    }
}
