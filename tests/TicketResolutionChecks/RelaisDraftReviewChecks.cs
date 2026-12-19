using GlpiPilot.Core;

// The final text of the component, read sentence by sentence. Every extract, every name and every ticket is invented.
internal static class RelaisDraftReviewChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static RelaisDraftRequest Request(string question, string[] evidence, string[]? problems = null, bool limits = false, string proposed = "", bool matched = true, bool partial = true, string reason = "", int[]? same = null)
    {
        var positions = Enumerable.Range(1, evidence.Length).ToArray();
        var symptoms = positions.Where(p => p <= (problems?.Length ?? 0)).ToDictionary(p => p, p => problems![p - 1]);
        return new("", question + "\n" + string.Join('\n', evidence), positions)
        {
            Mode = limits ? RelaisDraftMode.Limits : RelaisDraftMode.Answer, Question = question,
            Evidence = positions.ToDictionary(p => p, p => evidence[p - 1]), Problems = symptoms,
            Context = string.Join('\n', symptoms.Values.Append(reason)), Proposed = proposed, Matched = matched, Partial = partial, Same = same ?? []
        };
    }

    private static readonly RelaisDraftRequest Vpn = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        ["Résolution dans l’historique · Suivi · Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade. Connexion rétablie, confirmée par l'utilisateur au téléphone.", "Résolution dans l’historique · Tâche · Horloge du poste en retard de neuf minutes. Resynchronisation de l'heure du poste avec le contrôleur de domaine. La connexion VPN est rétablie, résultat vérifié avec l'utilisateur."],
        problems: ["Depuis la mise à jour du portable série Falco, le client d'accès distant refuse la connexion et affiche l'erreur VX-4471 juste après la saisie du code.", "Le client d'accès distant échoue avec l'erreur VX-4471 sur un portable série Falco. Le réimport du profil a déjà été tenté sans succès."]);
    private static readonly RelaisDraftRequest Badge = Request("Le lecteur de badge Zéphyr clignote en violet, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Closed = Request("Navia renvoie service indisponible pour tout le service, quelle est la solution ?",
        ["Clôture administrative sans résolution technique · Sans retour du demandeur. Clôture."],
        problems: ["Navia affiche « service indisponible » pour tout le service logistique."],
        limits: true);
    private static readonly RelaisDraftRequest Retry = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true,
        proposed: "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration, puis redémarrez le service Agent Nomade.");
    // What the bench really read after « Ça n'a pas suffi »: two causes were told, one gesture.
    private const string Causes = "La première cause probable est que le service Agent Nomade doit être redémarré après la suppression et la réimportation du profil VPN « Accès-Nomade ». (A) La seconde cause à vérifier est que l'horloge du poste peut être en retard de neuf minutes, ce qui bloque la connexion. (B)";
    private static readonly RelaisDraftRequest Told = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true,
        proposed: Causes.Replace(" (A)", "").Replace(" (B)", ""));
    private static readonly RelaisDraftRequest Untold = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Blank = Request("Orchis affiche une page blanche après l'authentification, comment corriger ?",
        ["Solution documentée · Renommage du dossier de profil local « OrchisData » puis nouvelle ouverture de session. Orchis recrée le profil et s'ouvre normalement, vérifié avec l'utilisatrice.", "Résolution dans l’historique · Suivi · Recréation du profil local de l'application. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Orchis affiche une page blanche après l'authentification sur le poste du service comptable.", "L'application affiche une page blanche après l'authentification."]);
    private static readonly RelaisDraftRequest Forbidden = Request("Le service Alto reste bloqué pendant la synchronisation, que faire ?",
        ["Solution documentée · Ne pas redémarrer le service Alto pendant la synchronisation. Attendre 20 minutes puis relancer l'export."]);
    private static readonly RelaisDraftRequest Tried = Request("Le poste Vega ne voit plus le réseau, que faire ?",
        ["Solution documentée · Redémarrage du poste sans effet. Remplacement de la carte réseau, connexion rétablie."]);
    private static readonly RelaisDraftRequest Pointing = Request("Le scanner Orion n'envoie plus les numérisations vers le dossier partagé, que faire ?",
        ["Solution documentée · Même correctif que le ticket non relu, voir (référence non relue)."],
        problems: ["Le scanner Orion n'envoie plus les numérisations vers le dossier partagé du service."],
        limits: true);
    private static readonly RelaisDraftRequest Dock = Request("Le second écran reste noir sur la station d'accueil, comment faire ?",
        ["Solution documentée · Cause : micrologiciel de la station d'accueil ancien. Mise à jour du micrologiciel de la station d'accueil des écrans. L'affichage fonctionne normalement, confirmé par l'utilisateur."]);
    private static readonly RelaisDraftRequest Microphone = Request("En visioconférence mes correspondants ne m'entendent plus, que faire ?",
        ["Solution documentée · Cause : accès au micro refusé. Paramètres de confidentialité modifiés : accès au micro activé. Tout fonctionne normalement en réunion, confirmé par l'utilisateur.", "Solution documentée · Cause : accès au micro refusé. Paramètres de confidentialité modifiés : accès au micro activé. Tout fonctionne normalement en réunion, confirmé par l'utilisateur."],
        problems: ["Les correspondants n'entendent pas l'utilisateur en réunion.", "Les correspondants n'entendent pas l'utilisateur en réunion. Le problème revient chaque matin."]);
    private static readonly RelaisDraftRequest Outbox = Request("Les messages restent bloqués dans la boîte d'envoi, quelle est la solution ?",
        ["Solution documentée · Cause : profil de messagerie endommagé. Recréation du profil de messagerie. L'envoi fonctionne de nouveau, confirmé par l'utilisateur.", "Solution documentée · Cause : boîte aux lettres pleine. Suppression des messages archivés de plus de deux ans dans la boîte aux lettres. L'envoi fonctionne de nouveau, confirmé par l'utilisateur."],
        problems: ["Les messages envoyés restent bloqués dans la boîte d'envoi.", "Le client de messagerie redemande le mot de passe en boucle."],
        same: [1]);
    private static readonly RelaisDraftRequest Greeting = Request("Bonjour",
        []);
    private static readonly RelaisDraftRequest Blocked = Request("Le VPN reste bloqué, que faire ?",
        ["Résolution dans l’historique · Suivi · Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade. Connexion rétablie, confirmée par l'utilisateur au téléphone."]);
    private static readonly RelaisDraftRequest Floor = Request("Le copieur du 2e étage n'imprime plus avec la version 4.2, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Workstation = Request("Le poste PC-61071 ne démarre plus sous Windows 11 24H2, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Code = Request("Sur mon poste, erreur VX-4471 au démarrage du VPN, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Neighbour = Request("Navia renvoie service indisponible pour tout le service, quelle est la solution ?",
        ["Solution documentée · Cause : cache du navigateur. Suppression du cache et des cookies du navigateur pour le site de l'application. L'application est accessible.", "Résolution dans l’historique · Suivi · Ajout d'une licence au compte dans la console d'administration. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Navia ne s'ouvre plus sur un poste.", "Navia refuse l'accès à un compte."],
        matched: false);

    // Extracts and drafts of the bench of the whole chain, as the component wrote them.
    private static readonly RelaisDraftRequest Sync = Request("Les fichiers modifiés hors ligne ne remontent plus, comment corriger la synchronisation ?",
        ["Résolution dans l’historique · Suivi · Modification des noms de fichiers dépassant la longueur admise. La synchronisation fonctionne de nouveau, confirmé par l'utilisateur.", "Solution documentée · Cause : nom de fichier trop long. Modification des noms de fichiers dépassant la longueur admise. La synchronisation fonctionne de nouveau, confirmé par l'utilisateur."],
        problems: ["Les fichiers modifiés hors ligne ne remontent pas. Déjà signalé oralement la semaine précédente.", "Les fichiers modifiés hors ligne ne remontent pas. L'utilisateur contourne par un autre poste."]);
    private static readonly RelaisDraftRequest Screen = Request("Le second écran reste noir une fois le portable posé sur la station d'accueil.",
        ["Solution documentée · Cause : micrologiciel de la station d'accueil ancien. Mise à jour du micrologiciel de la station d'accueil des écrans. L'affichage fonctionne normalement, confirmé par l'utilisateur.", "Résolution dans l’historique · Suivi · Remplacement du câble vidéo. L'affichage fonctionne normalement, confirmé par l'utilisateur."],
        problems: ["Le second écran reste noir une fois le portable posé sur la station d'accueil. Le problème revient chaque matin.", "Le second écran reste noir une fois le portable posé sur la station d'accueil. Déjà signalé oralement la semaine précédente."]);
    private static readonly RelaisDraftRequest Printer = Request("L'imprimante du couloir apparaît hors ligne sur tous les postes, comment la remettre en service ?",
        ["Solution documentée · Cause : service d'impression arrêté. Redémarrage du spouleur d'impression sur le poste. L'impression fonctionne de nouveau, confirmé par l'utilisateur.", "Résolution dans l’historique · Suivi · Rebranchement du câble de l'imprimante sur la prise murale. Test d'impression réussi, confirmé par l'utilisateur."],
        problems: ["Le poste ne trouve plus l'imprimante du couloir. Le problème revient chaque matin.", "Le poste ne trouve plus l'imprimante du couloir. L'utilisateur contourne par un autre poste."]);
    private static readonly RelaisDraftRequest Mailbox = Request("Les messages restent bloqués dans la boîte d'envoi, quelle est la solution ?",
        ["Solution documentée · Cause : profil de messagerie endommagé. Recréation du profil de messagerie. L'envoi fonctionne de nouveau, confirmé par l'utilisateur.", "Solution documentée · Cause : boîte aux lettres pleine. Suppression des messages archivés de plus de deux ans dans la boîte aux lettres. L'envoi fonctionne de nouveau, confirmé par l'utilisateur."],
        problems: ["Les messages envoyés restent bloqués dans la boîte d'envoi. Seul ce poste est touché.", "Le client de messagerie redemande le mot de passe en boucle. Plusieurs collègues du même bureau sont concernés."]);
    private static readonly RelaisDraftRequest Browser = Request("Navia renvoie service indisponible pour tout le service, quelle est la solution ?",
        ["Solution documentée · Cause : raccourci pointant vers l'ancien serveur. Remplacement du raccourci par la nouvelle adresse du service. L'application est accessible, confirmé par l'utilisateur.", "Solution documentée · Cause : cache du navigateur. Suppression du cache et des cookies du navigateur pour le site de l'application. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Un message « service indisponible » apparaît au lancement. Déjà signalé oralement la semaine précédente.", "Un message « service indisponible » apparaît au lancement. Le travail du service est bloqué."]);
    private static readonly RelaisDraftRequest Share = Request("Le lecteur réseau du service n'apparaît plus dans l'explorateur, comment le rétablir ?",
        ["Résolution dans l’historique · Tâche · Ajout du compte au groupe d'accès du partage. L'accès est rétabli, confirmé par l'utilisateur.", "Solution documentée · Cause : script de connexion interrompu. Ajout du lecteur réseau sur le poste par le script de connexion. L'accès est rétabli, confirmé par l'utilisateur."],
        problems: ["Le lecteur du service n'apparaît plus dans l'explorateur. Plusieurs collègues du même bureau sont concernés.", "Un message d'accès refusé s'affiche à l'ouverture du dossier partagé. L'utilisateur contourne par un autre poste."]);
    private static readonly RelaisDraftRequest Renamed = Request("Orchis affiche une page blanche après l'authentification, comment corriger ?",
        ["Solution documentée · Renommage du dossier de profil local « OrchisData » puis nouvelle ouverture de session. Orchis recrée le profil et s'ouvre normalement, vérifié avec l'utilisatrice."],
        problems: ["Orchis affiche une page blanche après l'authentification sur le poste du service comptable. Les autres applications fonctionnent."]);
    private static readonly RelaisDraftRequest Shortcut = Request("L'application Lumen affiche service indisponible au lancement, que faire ?",
        ["Solution documentée · Cause : raccourci pointant vers l'ancien serveur. Remplacement du raccourci par la nouvelle adresse du service. L'application est accessible, confirmé par l'utilisateur.", "Résolution dans l’historique · Tâche · Recréation du profil local de l'application. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Un message « service indisponible » apparaît au lancement. Déjà signalé oralement la semaine précédente.", "L'application affiche une page blanche après l'authentification. L'utilisateur contourne par un autre poste."]);

    private static readonly RelaisDraftRequest Cuts = Request("Mon VPN se coupe plusieurs fois par heure pendant les visioconférences, que faire ?",
        ["Résolution dans l’historique · Suivi · Mise à jour du pilote de la carte réseau. La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur.", "Résolution dans l’historique · Tâche · Économie d'énergie de la carte Wi-Fi désactivée dans le gestionnaire de périphériques. La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur."]);
    private static readonly RelaisDraftRequest Packets = Request("Mon VPN se coupe plusieurs fois par heure pendant les visioconférences, que faire ?",
        ["Résolution dans l’historique · Suivi · Mise à jour du pilote de la carte réseau. La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur.", "Solution documentée · Cause : fragmentation des paquets. Modification de la configuration de l'interface VPN : MTU fixée à 1350. La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur."],
        problems: ["Le VPN se connecte normalement puis se coupe plusieurs fois par heure. Le problème revient chaque matin.", "Le VPN se connecte normalement puis se coupe plusieurs fois par heure. Seul ce poste est touché."]);
    private static readonly RelaisDraftRequest Local = Request("L’application LUMEN affiche l’erreur E742 à l’ouverture. Quelle correction a fonctionné dans le cas documenté ?",
        ["Résolution dans l’historique · LUMEN affichait l’erreur E742 à l’ouverture. Le technicien a renommé le profil local. L’application s’ouvre de nouveau après le renommage du profil."]);
    private static readonly RelaisDraftRequest Voice = Request("En visioconférence mes correspondants ne m'entendent plus, que faire ?",
        ["Solution documentée · Cause : accès au micro refusé. Paramètres de confidentialité modifiés : accès au micro activé. Tout fonctionne normalement en réunion, confirmé par l'utilisateur.", "Solution documentée · Cause : accès au micro refusé. Paramètres de confidentialité modifiés : accès au micro activé. Tout fonctionne normalement en réunion, confirmé par l'utilisateur."],
        problems: ["Les correspondants n'entendent pas l'utilisateur en réunion.", "Les correspondants n'entendent pas l'utilisateur en réunion. Le problème revient chaque matin."]);
    // The way technicians write: abbreviations, no verb, several facts on one line.
    private static readonly RelaisDraftRequest Terse = Request("Le raccourci Pivoine n'ouvre plus rien, que faire ?",
        ["Résolution dans l’historique · Suivi · Raccourci pointant sur l'ancien srv. Suppr. du raccourci bureau + recréé avec la nouvelle adresse, MAJ des favoris. Test ok avec l'utilisateur."]);
    private static readonly RelaisDraftRequest Muted = Request("En visioconférence mes correspondants ne m'entendent plus, que faire ?", [], limits: true, reason: "toutes les fiches proches n’ont pas été relues");
    private static readonly RelaisDraftRequest Reprinted = Request("L'imprimante du couloir apparaît hors ligne sur tous les postes, comment la remettre en service ?", [], limits: true,
        proposed: "Veuillez recréer le port d'impression avec la nouvelle adresse de l'imprimante.\nDans le cas documenté, le test d'impression est réussi, confirmé par l'utilisateur.", partial: false);
    private static readonly RelaisDraftRequest Searched = Request("En visioconférence mes correspondants ne m'entendent plus, que faire ?", [], limits: true, partial: false);
    private static readonly RelaisDraftRequest Listed = Request("Que faire du service Alto ?",
        ["Solution documentée · Ne pas redémarrer, réinstaller ou supprimer le service Alto. Attendre la fin de la synchronisation."]);
    private static readonly RelaisDraftRequest Tablet = Request("La tablette Nyx ne charge plus sur son socle, quelle solution ?", [], limits: true, reason: "toutes les fiches proches n’ont pas été relues");
    private static readonly RelaisDraftRequest Drive = Request("Le lecteur réseau du service n'apparaît plus dans l'explorateur, comment le rétablir ?",
        ["Résolution dans l’historique · Tâche · Ajout du compte au groupe d'accès du partage. L'accès est rétabli, confirmé par l'utilisateur.", "Solution documentée · Cause : script de connexion interrompu. Ajout du lecteur réseau sur le poste par le script de connexion. L'accès est rétabli, confirmé par l'utilisateur."],
        problems: ["Le lecteur du service n'apparaît plus dans l'explorateur. Plusieurs collègues du même bureau sont concernés.", "Un message d'accès refusé s'affiche à l'ouverture du dossier partagé. L'utilisateur contourne par un autre poste."]);
    private static readonly RelaisDraftRequest Sheet = Request("Le scanner Orion n'envoie plus les numérisations vers le dossier partagé, que faire ?",
        ["Fiche générale · 1. Vérifier l'adresse choisie et les indésirables ; réduire le nombre de pages ou la résolution (limite de taille). 2. Vers un dossier : vérifier que le dossier existe et n'est pas plein ; un mot de passe changé bloque souvent le copieur. 3. Noter le code affiché par le copieur, l'heure et son nom dans le ticket."]);
    // Written as technicians write: the draft tells the same in full words.
    private static readonly RelaisDraftRequest Short = Request("La Wi-Fi coupe sans arrêt une fois le portable sur sa station, que faire ?",
        ["Résolution dans l’historique · Suivi · MAJ pilote wifi + firmware dock, purge fichiers temp, chgt alim, tout fonctionne."],
        problems: ["Coupures toutes les dix minutes."]);
    private static readonly RelaisDraftRequest Suite = Request("Excel plante à l'ouverture, que faire ?",
        ["Résolution dans l’historique · Suivi · Réparation Office en ligne, ok."],
        problems: ["Excel se ferme seul."]);
    private static readonly RelaisDraftRequest Locked = Request("Mon compte est refusé à l'ouverture de session, que faire ?",
        ["Résolution dans l’historique · Suivi · Déverrouillage du compte Active Directory. La session s'ouvre de nouveau."],
        problems: ["Le compte est verrouillé."]);
    private static readonly RelaisDraftRequest Plug = Request("L'imprimante du couloir apparaît hors ligne, que faire ?",
        ["Résolution dans l’historique · Tâche · Remplacement de la fiche RJ45 du câble de l'imprimante, vérification de la source d'alimentation. Impression rétablie."],
        problems: ["L'imprimante apparaît hors ligne sur tous les postes du bureau."]);
    private const string NoSound = "Aucune solution vérifiée n'a été trouvée pour le son de vos visioconférences.";

    private const string Looked = "Vérifiez le temps de l’horloge du poste Falco, car une désynchronisation d’environ neuf minutes peut causer l’erreur VX-4471 (B).  \nRedémarrez ensuite le service Agent Nomade.  \nLa connexion VPN doit alors être rétablie.";

    // The draft, then the text that is shown or the reason why it has to be written again. No text and no reason: shown as it was written.
    private static readonly (string Name, RelaisDraftRequest Given, bool Strict, bool Last, string Draft, string? Text, string Issue)[] Cases =
    [
        ("étapes citées", Vpn, true, false,
            "Un suivi du même incident décrit cette résolution :\n1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Réimportez le fichier de configuration depuis la console d’inscription (A).\n3. Redémarrez le service Agent Nomade (A).\nLa connexion a été rétablie, confirmée par l’utilisateur (A).",
            null, ""),
        ("deux précédents", Vpn, true, false,
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade », le réimport du fichier de configuration, puis le redémarrage du service Agent Nomade (A). Une tâche décrit la resynchronisation de l’heure du poste, en retard de neuf minutes (B). Dans les deux cas, la connexion a été rétablie.",
            null, ""),
        ("repère oublié", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade.",
            "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade (A).", ""),
        ("étape ajoutée", Vpn, true, false,
            "1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Désactivez le pare-feu du poste (A).\n3. Redémarrez le service Agent Nomade (A).",
            "1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Redémarrez le service Agent Nomade (A).", ""),
        ("valeur ajoutée à une étape", Vpn, true, false,
            "Redémarrez le service Agent Nomade version 7.2 (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("objet remplacé", Vpn, true, false,
            "Redémarrez l’ordinateur (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("intervention revendiquée", Vpn, true, false,
            "J’ai supprimé le profil VPN « Accès-Nomade » (A).",
            null, RelaisHarnessStop.ActionClaim),
        ("réponse hors sujet", Vpn, true, false,
            "La valeur demandée est absente des extraits (A). Quelle valeur souhaitez-vous ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("référence interne", Vpn, true, false,
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade (A). Référence interne : DEM-003412.",
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade (A).", ""),
        ("cause ajoutée", Vpn, true, false,
            "La mise à jour a corrompu le registre de Windows. Supprimez le profil VPN « Accès-Nomade » (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("tentative sans succès", Vpn, true, false,
            "Resynchronisez l’heure du poste avec le contrôleur de domaine (B). Sur ce poste, le réimport du profil avait déjà été tenté sans succès (B).",
            null, ""),
        ("tentative conseillée", Vpn, true, false,
            "Réimportez le profil VPN (B). Resynchronisez l’heure du poste avec le contrôleur de domaine (B).",
            "Resynchronisez l’heure du poste avec le contrôleur de domaine (B).", ""),
        ("valeur d’un autre extrait", Vpn, true, true,
            "L’horloge avait neuf minutes de retard (B). Le poste avait 12 minutes de retard (B).",
            "L’horloge avait neuf minutes de retard (B).", ""),
        ("cause sans le geste", Vpn, true, false,
            "L’horloge avait neuf minutes de retard (B).",
            null, RelaisHarnessStop.UntoldGesture),
        // The answer of the bench: what was looked at in (B), then one step of (A), without the repair that (B) tells.
        ("vérification sans le geste", Vpn, true, false,
            Looked,
            null, RelaisHarnessStop.UntoldGesture),
        ("vérification sans le geste, dernière rédaction", Vpn, true, true,
            Looked,
            "Vérifiez le temps de l’horloge du poste Falco, car une désynchronisation d’environ neuf minutes peut causer l’erreur VX-4471 (B).\nRedémarrez ensuite le service Agent Nomade (A).\nLa connexion VPN doit alors être rétablie.", ""),
        ("étape dite avec un autre verbe", Renamed, true, false,
            "Donnez un autre nom au dossier de profil local « OrchisData », puis ouvrez une nouvelle session (A).",
            null, ""),
        ("repère en fin de paragraphe", Mailbox, true, false,
            "La cause est un profil de messagerie endommagé. Il faut recréer le profil de messagerie. L'envoi fonctionne de nouveau, confirmé par l'utilisateur (A).",
            "La cause est un profil de messagerie endommagé. Il faut recréer le profil de messagerie (A). L'envoi fonctionne de nouveau, confirmé par l'utilisateur (A).", ""),
        ("condition sans appui avant le geste", Screen, true, false,
            "Lorsque le problème est signalé en amont du support, un remplacement du câble vidéo a été réalisé dans l’historique du ticket. L’affichage fonctionne normalement, confirmé par l’utilisateur. (B)",
            "Un remplacement du câble vidéo a été réalisé dans l’historique du ticket (B). L’affichage fonctionne normalement, confirmé par l’utilisateur. (B)", ""),
        ("condition documentée avant le geste", Screen, true, false,
            "Lorsque le second écran reste noir sur la station d’accueil, remplacez le câble vidéo (B).",
            null, ""),
        ("même geste dans deux extraits", Sync, true, false,
            "La cause est que les noms de fichiers dépassent la longueur admise. La synchronisation a été corrigée en modifiant les noms des fichiers, confirmé par l'utilisateur.",
            "La cause est que les noms de fichiers dépassent la longueur admise. La synchronisation a été corrigée en modifiant les noms des fichiers, confirmé par l'utilisateur (A).", ""),
        ("neuf minutes n’est pas du matériel neuf", Vpn, true, false,
            "Remplacez l’horloge du poste (B).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("repère inconnu", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » (C).",
            null, RelaisHarnessStop.Invented),
        ("ticket inventé", Vpn, true, false,
            "Le ticket 88123 décrit la même panne. Supprimez le profil VPN « Accès-Nomade » (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("titres", Vpn, true, false,
            "## Résolution documentée\nSupprimez le profil VPN « Accès-Nomade » (A).\n---\n> Connexion rétablie, confirmée par l’utilisateur (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).\nConnexion rétablie, confirmée par l’utilisateur (A).", ""),
        ("contrôle du résultat", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », puis redémarrez le service Agent Nomade (A). Vérifiez ensuite que la connexion VPN est rétablie.",
            null, ""),
        ("contrôle inventé", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » (A). Vérifiez le certificat racine et le proxy.",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("phrase suspendue", Vpn, true, false,
            "Désinstallez l’antivirus du poste (B). Cela rétablit la connexion VPN. Resynchronisez l’heure du poste (B).",
            "Resynchronisez l’heure du poste (B).", ""),
        ("question seule", Vpn, true, false,
            "À quel moment la connexion VPN est-elle refusée ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("question seule, dernière rédaction", Vpn, true, true,
            "À quel moment la connexion VPN est-elle refusée ?",
            null, ""),
        ("limite sans repère", Vpn, true, false,
            "Aucune solution vérifiée n’a été trouvée pour cette connexion VPN.",
            null, RelaisHarnessStop.MissingEvidence),
        ("limite sans repère, dernière rédaction", Vpn, true, true,
            "Aucune solution vérifiée n’a été trouvée pour cette connexion VPN.",
            null, ""),
        ("phrase en gras", Vpn, true, false,
            "**Supprimez le profil VPN « Accès-Nomade » (A).**",
            null, ""),
        ("objet de la question", Vpn, true, false,
            "Redémarrez le portable Falco (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("panne n’est pas une négation", Blocked, true, false,
            "Pour cette panne redémarrez le service Agent Nomade (A).",
            null, ""),
        ("message demandé malgré un nom de poste", Workstation, true, false,
            "Quel message exact s’affiche sur le poste au démarrage ?",
            null, ""),
        ("message donné après le nom du poste", Code, true, false,
            "Quel message d’erreur exact s’affiche sur le poste ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("question avec un étage", Floor, true, false,
            "Quel message d’erreur exact s’affiche sur le copieur ?",
            null, ""),
        ("message déjà donné", Vpn, true, false,
            "Quel message d’erreur exact voyez-vous ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("interdiction inversée", Forbidden, true, false,
            "Redémarrez le service Alto (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("interdiction gardée", Forbidden, true, false,
            "Ne redémarrez pas le service Alto pendant la synchronisation (A). Attendez 20 minutes, puis relancez l’export (A).",
            null, ""),
        ("interdiction, délai faux", Forbidden, true, false,
            "Attendez 45 minutes sans interrompre la synchronisation (A). Relancez l’export (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("geste sans effet conseillé", Tried, true, false,
            "Redémarrez le poste (A). Remplacez la carte réseau (A).",
            "Remplacez la carte réseau (A).", ""),
        ("geste sans effet rapporté", Tried, true, false,
            "Le redémarrage du poste est resté sans effet (A). Le remplacement de la carte réseau a rétabli la connexion (A).",
            null, ""),
        ("limite claire", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour un lecteur de badge Zéphyr qui clignote en violet. Le lecteur lit-il encore les badges pendant ce clignotement ?",
            null, ""),
        ("limite et conseil", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour ce lecteur Zéphyr. Remplacez la pile par une CR2032. Le lecteur lit-il encore les badges ?",
            "Aucune solution vérifiée n’a été trouvée pour ce lecteur Zéphyr. Le lecteur lit-il encore les badges ?", ""),
        // Both were read in the window: a question that asks the person for the solution, and a fact that nothing tells.
        ("limite et question rendue à la personne", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet. Quelle est la procédure de dépannage à suivre dans ce cas ?",
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet.", ""),
        ("limite et fait inventé", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr. Le problème a été constaté lors de la dernière intervention de maintenance. Le lecteur lit-il encore les badges ?",
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr. Le lecteur lit-il encore les badges ?", ""),
        ("limite, recherche partielle et essais déjà faits", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr. La recherche a été partielle. Quelles sont les étapes que vous avez déjà essayées ?",
            null, ""),
        ("conseil sans limite", Badge, true, false,
            "Redémarrez le lecteur de badge Zéphyr. Un voyant violet indique souvent une pile faible.",
            null, RelaisHarnessStop.MissingEvidence),
        ("cause supposée", Badge, true, false,
            "Le voyant violet du lecteur Zéphyr signale une alimentation instable ou insuffisante.",
            null, RelaisHarnessStop.MissingEvidence),
        ("limite hors sujet", Badge, true, false,
            "Je ne dispose pas d’informations suffisantes.",
            null, RelaisHarnessStop.MissingLimit),
        ("limite hors sujet, dernière rédaction", Badge, true, true,
            "Je ne dispose pas d’informations suffisantes.",
            null, ""),
        ("clôture expliquée", Closed, true, false,
            "Aucune solution vérifiée n’a été trouvée pour Navia. Un dossier comparable a été clos sans retour du demandeur, sans correction décrite (A). Le message apparaît-il au lancement ou pendant l’utilisation ?",
            null, ""),
        ("clôture prise pour solution", Closed, true, false,
            "La clôture du dossier confirme que le service Navia fonctionne (A).",
            null, RelaisHarnessStop.MissingLimit),
        ("renvoi non relu", Pointing, true, false,
            "Le dossier du scanner Orion renvoie à un autre ticket qui n’a pas été relu, sans décrire le geste (A). Aucune solution vérifiée n’est donc disponible. Le dossier partagé est-il accessible depuis un poste ?",
            null, ""),
        ("renvoi pris pour preuve", Pointing, true, false,
            "La solution du scanner Orion est dans le ticket #999999 (A).",
            null, RelaisHarnessStop.Invented),
        ("relance : gestes rappelés", Retry, true, false,
            "La suppression du profil VPN, le réimport du fichier de configuration et le redémarrage du service Agent Nomade ont déjà été proposés. Aucune autre solution vérifiée n’a été trouvée. Lequel de ces gestes avez-vous essayé, et que s’affiche-t-il maintenant ?",
            null, ""),
        ("relance : message redemandé", Retry, true, false,
            "Quel message d’erreur exact s’affiche ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("relance : geste répété", Retry, true, false,
            "Aucune autre solution vérifiée n’a été trouvée pour cette connexion VPN. Redémarrez le service Agent Nomade. Que s’affiche-t-il maintenant ?",
            "Aucune autre solution vérifiée n’a été trouvée pour cette connexion VPN. Que s’affiche-t-il maintenant ?", ""),
        ("relance : rappel sans « déjà »", Told, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471. Le service Agent Nomade a dû être redémarré après la suppression et la réimportation du profil « Accès-Nomade », et l'horloge du poste peut être en retard de neuf minutes, ce qui bloque la connexion.\n\nLequel de ces deux éléments a été vérifié ou testé, et qu'affiche-t-on exactement dans le message d'erreur après cette tentative ?",
            null, ""),
        ("relance : question sur des gestes écartés", Untold, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471. Le service Agent Nomade a dû être redémarré après la suppression du profil « Accès-Nomade ».\n\nLequel de ces deux éléments a été vérifié ou testé ?",
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471.", ""),
        ("relance : réussite d’un cas recopiée sans source", Reprinted, true, false,
            "Aucune solution vérifiée n'a été trouvée. Veuillez recréer le port d'impression avec la nouvelle adresse de l'imprimante. Dans le cas documenté, le test d'impression est réussi, confirmé par l'utilisateur. Le geste de l'administrateur de l'imprimante n'a pas suffi.\n\nQuel geste avez-vous essayé et que s'affiche maintenant ?",
            "Aucune solution vérifiée n'a été trouvée. Le geste de l'administrateur de l'imprimante n'a pas suffi.\nQuel geste avez-vous essayé et que s'affiche maintenant ?", ""),
        ("relance : tickets résolus relus", Reprinted, true, false,
            "Aucune autre solution vérifiée n’a été trouvée pour cette imprimante. Les tickets résolus ont été relus. Le port d’impression a déjà été recréé : qu’affiche-t-elle maintenant ?",
            null, ""),
        ("résultat sans son geste", Blank, true, false,
            "1. Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)\n2. L’application est accessible, confirmé par l’utilisateur. (B)",
            "Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)", ""),
        ("résultat avec son geste", Blank, true, false,
            "1. Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)\n2. Sinon, recréez le profil local de l’application. L’application est accessible, confirmé par l’utilisateur. (B)",
            null, ""),
        ("geste donné pour cause", Vpn, true, false,
            Causes,
            null, RelaisHarnessStop.MisplacedCause),
        ("geste donné pour cause, dernière rédaction", Vpn, true, true,
            Causes,
            null, ""),
        ("geste donné pour cause : fichiers", Sync, true, false,
            "La cause identifiée est une modification des noms de fichiers dépassant la longueur admise [A]. La synchronisation fonctionne de nouveau, confirmé par l'utilisateur [A].",
            null, RelaisHarnessStop.MisplacedCause),
        ("cause et geste", Shortcut, true, false,
            "La cause documentée d'un message « service indisponible » au lancement de Lumen est un raccourci pointant vers l'ancien serveur. Le geste consiste à remplacer le raccourci par la nouvelle adresse du service, ce qui rend l'application accessible, confirmé par l'utilisateur (A).",
            null, ""),
        ("durée inventée à côté du geste", Screen, true, false,
            "L'extrait (B) indique que le remplacement du câble vidéo a été effectué et que l'affichage fonctionne normalement, confirmé par l'utilisateur. Le problème persiste depuis au moins deux semaines. Le symptôme n'est pas nouveau : il a déjà été signalé oralement la semaine précédente.",
            "L'extrait (B) indique que le remplacement du câble vidéo a été effectué et que l'affichage fonctionne normalement, confirmé par l'utilisateur.", ""),
        ("repère à côté du geste", Printer, true, false,
            "Le symptôme décrit correspond à la situation documentée dans l'extrait (A). Le service d'impression arrêté est la cause identifiée : il faut redémarrer le spouleur d'impression sur le poste concerné. Le résultat attendu est que l'impression fonctionne de nouveau, confirmé par l'utilisateur.",
            "Le symptôme décrit correspond à la situation documentée dans l'extrait (A). Le service d'impression arrêté est la cause identifiée : il faut redémarrer le spouleur d'impression sur le poste concerné (A). Le résultat attendu est que l'impression fonctionne de nouveau, confirmé par l'utilisateur.", ""),
        ("liste d’une seule étape", Mailbox, true, false,
            "1. Le profil de messagerie a été recréé, confirmant que les messages étaient bloqués dans la boîte d'envoi. (A)",
            "Le profil de messagerie a été recréé, confirmant que les messages étaient bloqués dans la boîte d'envoi. (A)", ""),
        ("repère oublié et phrases vides", Renamed, true, false,
            "Renommez le dossier de profil local « OrchisData » puis ouvrez une nouvelle session d’Orchis.\nLa page blanche s’affiche toujours après l’authentification.\n\nLe nom exact du dossier de profil est « OrchisData ».",
            "Renommez le dossier de profil local « OrchisData » puis ouvrez une nouvelle session d’Orchis (A).", ""),
        ("autre incident : limite et question", Neighbour, true, false,
            "Aucune solution vérifiée ne décrit une indisponibilité de Navia pour tout le service. Le message apparaît-il aussi depuis un autre site ?",
            null, ""),
        ("autre incident : question", Neighbour, true, false,
            "Les précédents concernent un seul poste, alors que Navia est indisponible pour tout le service. D’autres applications sont-elles touchées ?",
            null, ""),
        ("autre incident : geste cité", Neighbour, true, false,
            "Sur un poste isolé, la suppression du cache et des cookies du navigateur a rétabli l’accès à Navia (A). Le message apparaît-il aussi depuis un autre site ?",
            null, ""),
        ("autre incident : geste inventé", Neighbour, true, false,
            "Redémarrez le serveur Navia. Le message apparaît-il aussi depuis un autre site ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("autre incident : hors sujet", Neighbour, true, false,
            "Les extraits ne contiennent pas la valeur demandée.",
            null, RelaisHarnessStop.MissingEvidence),
        // Drafts that were refused, or shown with a sentence that nothing supports, when the index was asked through the chat.
        ("vérification puis geste conditionnel", Vpn, true, false,
            "Vérifiez que le temps est correctement synchronisé avec le contrôleur de domaine. (B)\n\nSi cela ne résout pas le problème, supprimez le profil VPN « Accès-Nomade » du poste. (A)",
            null, ""),
        ("refus limité à sa proposition", Vpn, true, false,
            "N’éteignez pas le poste, supprimez le profil VPN « Accès-Nomade ». (A)",
            null, ""),
        ("refus qui se poursuit", Vpn, true, false,
            "Il ne faut pas supprimer le profil VPN, redémarrer le service Agent Nomade. (A)",
            null, RelaisHarnessStop.UnsupportedValue),
        ("énumération de gestes refusés", Listed, true, false,
            "Réinstallez le service Alto. (A)",
            null, RelaisHarnessStop.UnsupportedValue),
        ("vérification étrangère à son extrait", Vpn, true, false,
            "Resynchronisez l’heure du poste avec le contrôleur de domaine. (B) Vérifiez que le micrologiciel est synchronisé. (B)",
            "Resynchronisez l’heure du poste avec le contrôleur de domaine (B).", ""),
        ("vérification sans repère, dans un seul extrait", Cuts, true, false,
            "Désactivez l'économie d'énergie de la carte Wi-Fi dans le gestionnaire de périphériques, comme cela a été fait pour un autre cas similaire (B).\nVérifiez ensuite que le pilote de la carte réseau n'est pas obsolète.",
            "Désactivez l'économie d'énergie de la carte Wi-Fi dans le gestionnaire de périphériques, comme cela a été fait pour un autre cas similaire (B).\nVérifiez ensuite que le pilote de la carte réseau n'est pas obsolète (A).", ""),
        ("vérification que rien ne documente", Cuts, true, false,
            "Désactivez l'économie d'énergie de la carte Wi-Fi dans le gestionnaire de périphériques (B).\nVérifiez aussi l’alimentation du boîtier.",
            "Désactivez l'économie d'énergie de la carte Wi-Fi dans le gestionnaire de périphériques (B).", ""),
        ("contrôle du résultat", Cuts, true, false,
            "Désactivez l'économie d'énergie de la carte Wi-Fi dans le gestionnaire de périphériques (B).\nVérifiez ensuite la connexion VPN pendant une visioconférence.",
            null, ""),
        ("raison inventée d’une recherche partielle", Muted, true, false,
            NoSound + " La recherche reste partielle car nous ne disposons pas du détail complet des configurations testées ou des logs de l'appareil. Quel modèle exact d'appareil est utilisé ?",
            NoSound + " La recherche reste partielle. Quel modèle exact d'appareil est utilisé ?", ""),
        ("raison donnée d’une recherche partielle", Muted, true, false,
            NoSound + " La recherche est partielle, car toutes les fiches proches n’ont pas été relues. Quel casque utilisez-vous ?",
            null, ""),
        ("recherche dite partielle et terminée", Searched, true, false,
            NoSound + " La recherche est partielle. Quel casque utilisez-vous ?",
            NoSound + " Quel casque utilisez-vous ?", ""),
        ("phrase sur la recherche sans appui", Badge, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet. La recherche a été limitée à l'état d'erreur visible sans accès au diagnostic détaillé du système. Quelle est la valeur affichée sur l'écran du lecteur ?",
            "Aucune solution vérifiée n'a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet. Quelle est la valeur affichée sur l'écran du lecteur ?", ""),
        ("essai raconté dans une question", Muted, true, false,
            NoSound + " Que se passe-t-il lorsque vous testez le micro dans une autre réunion ?",
            null, ""),
        // Three drafts of the real model, read on the bench.
        ("étapes numérotées entre parenthèses", Dock, true, false,
            "(1) Le problème vient du micrologiciel de la station d'accueil, ancien et non mis à jour (A).  \n(2) Mettez à jour le micrologiciel de la station d'accueil des écrans (A).",
            "1. Le problème vient du micrologiciel de la station d'accueil, ancien et non mis à jour (A).  \n2. Mettez à jour le micrologiciel de la station d'accueil des écrans (A).", ""),
        ("repère chiffré inventé", Dock, true, false,
            "Mettez à jour le micrologiciel de la station d'accueil des écrans (2).",
            null, RelaisHarnessStop.Invented),
        ("geste donné pour l’origine du symptôme", Sync, true, false,
            "Le symptôme vient du geste (B) : modifier le nom d’un fichier dépassant la longueur admise. Le résultat constaté est que la synchronisation fonctionne de nouveau, confirmé par l’utilisateur (A).",
            "Modifier le nom d’un fichier dépassant la longueur admise (B). Le résultat constaté est que la synchronisation fonctionne de nouveau, confirmé par l’utilisateur (A).", ""),
        ("piste suggérée par une question", Retry, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco refusant la connexion VPN avec l'erreur VX-4471. Le profil « Accès-Nomade » a été réimporté et le service Agent Nomade redémarré, mais cela ne suffit pas. Est-ce que vous avez vérifié si le certificat VPN n'est pas expiré sur ce portable ?",
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco refusant la connexion VPN avec l'erreur VX-4471. Le profil « Accès-Nomade » a été réimporté et le service Agent Nomade redémarré, mais cela ne suffit pas.", ""),
        ("repères intervertis", Vpn, true, false,
            "Si le VPN refuse la connexion avec l’erreur VX-4471, vérifiez d’abord que l’horloge du poste n’est pas en retard de neuf minutes (A). Si ce n’est pas le cas, supprimez le profil VPN « Accès-Nomade » et réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade (B).",
            "Si le VPN refuse la connexion avec l’erreur VX-4471, vérifiez d’abord que l’horloge du poste n’est pas en retard de neuf minutes (B). Si ce n’est pas le cas, supprimez le profil VPN « Accès-Nomade » et réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade (A).", ""),
        ("repère d’un autre extrait, valeur inventée", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration depuis la console d’inscription et attendez 45 minutes (B).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("virgule avant le repère", Cuts, true, false,
            "Mettez à jour le pilote de la carte réseau, (A).",
            "Mettez à jour le pilote de la carte réseau (A).", ""),
        ("phrase entière sur la recherche partielle", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet. La recherche partielle a montré que les fiches proches ne permettent pas d’avancer, car elles ne traitent pas ce symptôme spécifique. Quel est le modèle exact du lecteur ?",
            "Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr qui clignote en violet. La recherche partielle a montré que les fiches proches ne permettent pas d’avancer. Quel est le modèle exact du lecteur ?", ""),
        ("question sur une version installée", Tablet, true, false,
            "Je n'ai trouvé aucune solution vérifiée pour le chargement de la tablette Nyx sur son socle. Quelle est la version exacte du firmware installé sur la tablette ?",
            null, ""),
        ("question qui suppose un geste", Tablet, true, false,
            "Je n'ai trouvé aucune solution vérifiée pour le chargement de la tablette Nyx sur son socle. Quel voyant s'allume une fois la batterie remplacée ?",
            "Je n'ai trouvé aucune solution vérifiée pour le chargement de la tablette Nyx sur son socle.", ""),
        ("abréviations du technicien", Terse, true, false,
            "Supprimez le raccourci du bureau et recréez-le avec la nouvelle adresse (A). Mettez ensuite à jour les favoris (A).",
            null, ""),
        ("geste absent malgré les abréviations", Terse, true, false,
            "Réinstallez l'application Pivoine sur le poste (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("geste prêté à la personne", Voice, true, false,
            "Vous avez activé l'accès au micro dans les paramètres de confidentialité (A). Les correspondants vous entendent normalement en réunion.",
            null, RelaisHarnessStop.MissingEvidence),
        ("geste suivi de sa raison, sans lettre", Packets, true, false,
            "Veuillez mettre à jour le pilote de la carte réseau de ce poste, car cela résout un problème similaire de coupures VPN répétées lors des visioconférences.\n\nDans le cas documenté, le VPN est rétabli de façon stable après la mise à jour du pilote de la carte réseau.",
            "Veuillez mettre à jour le pilote de la carte réseau de ce poste, car cela résout un problème similaire de coupures VPN répétées lors des visioconférences (A).\nDans le cas documenté, le VPN est rétabli de façon stable après la mise à jour du pilote de la carte réseau (A).", ""),
        ("autre geste suivi d'une raison, sans lettre", Packets, true, false,
            "Veuillez remplacer la carte réseau de ce poste, car cela résout un problème similaire de coupures VPN répétées lors des visioconférences.",
            null, RelaisHarnessStop.MissingEvidence),
        ("geste rappelé avec son résultat, sans lettre", Packets, true, false,
            "Veuillez mettre à jour le pilote de la carte réseau de votre ordinateur.\n\nDans le cas documenté, le problème de coupure du VPN pendant les visioconférences est résolu après cette mise à jour du pilote.",
            "Veuillez mettre à jour le pilote de la carte réseau de votre ordinateur (A).\nDans le cas documenté, le problème de coupure du VPN pendant les visioconférences est résolu après cette mise à jour du pilote (A).", ""),
        ("geste rappelé avec un résultat inventé", Printer, true, false,
            "Redémarrez le spouleur d'impression sur le poste concerné.\n\nDans le cas documenté, l'impression fonctionne de nouveau après ce redémarrage, mais le problème revient chaque matin.",
            null, RelaisHarnessStop.MissingEvidence),
        ("aide proposée pour le geste dit, sans lettre", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie de votre compte.\n\nDans le cas documenté, l'envoi fonctionne de nouveau, confirmé par l'utilisateur.\n\nVoulez-vous que je vous guide pour la recréation du profil de messagerie ?",
            "Veuillez recréer le profil de messagerie de votre compte (A).\nDans le cas documenté, l'envoi fonctionne de nouveau, confirmé par l'utilisateur.\nVoulez-vous que je vous guide pour la recréation du profil de messagerie ?", ""),
        ("autre geste proposé dans la question", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie de votre compte.\n\nVoulez-vous que je supprime votre boîte aux lettres ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("aide proposée pour un geste que rien ne documente", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie de votre compte.\n\nVoulez-vous que je vous guide pour la suppression de votre boîte aux lettres ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("suppression et remplacement en un seul geste", Shortcut, true, false,
            "Veuillez supprimer le raccourci pointant vers l'ancien serveur et le remplacer par la nouvelle adresse du service.\n\nDans le cas documenté, l'application est accessible, confirmé par l'utilisateur. (A)",
            "Veuillez supprimer le raccourci pointant vers l'ancien serveur et le remplacer par la nouvelle adresse du service (A).\nDans le cas documenté, l'application est accessible, confirmé par l'utilisateur. (A)", ""),
        ("suppression d'autre chose avant le remplacement", Shortcut, true, false,
            "Veuillez supprimer le compte de l'utilisateur et le remplacer par la nouvelle adresse du service (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("suppression seule", Shortcut, true, false,
            "Veuillez supprimer le raccourci pointant vers l'ancien serveur (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("geste sur la machine de la personne, sans lettre", Local, true, false,
            "Renommez le profil local sur l’ordinateur concerné.\n\nDans le cas documenté, l’application LUMEN s’ouvre de nouveau après le renommage du profil.",
            "Renommez le profil local sur l’ordinateur concerné (A).\nDans le cas documenté, l’application LUMEN s’ouvre de nouveau après le renommage du profil (A).", ""),
        ("geste dans un endroit que rien ne nomme", Local, true, false,
            "Renommez le profil local dans le registre de votre serveur central.",
            null, RelaisHarnessStop.MissingEvidence),
        ("inverse du geste", Packets, true, false,
            "Veuillez vérifier que la MTU de votre interface VPN n'est pas fixée à 1350, car une fragmentation des paquets peut provoquer des coupures répétées du VPN (B).",
            null, RelaisHarnessStop.MissingEvidence),
        ("inverse du geste à côté du bon", Packets, true, true,
            "Mettez à jour le pilote de la carte réseau (A). Vérifiez aussi que la MTU de l'interface VPN n'est pas fixée à 1350 (B).",
            "Mettez à jour le pilote de la carte réseau (A).", ""),
        ("inverse du geste sans lettre", Voice, true, false,
            "Vérifiez que le paramètre de confidentialité de votre micro n'est pas activé.\n\nDans le cas documenté, l'accès au micro a été refusé et tout a fonctionné normalement une fois ce paramètre désactivé.",
            null, RelaisHarnessStop.MissingEvidence),
        ("ce que la réparation a laissé, sans lettre", Voice, true, false,
            "Activez l'accès au micro dans les paramètres de confidentialité. Vérifiez que le micro n'est pas coupé.",
            "Activez l'accès au micro dans les paramètres de confidentialité (A).", ""),
        ("lettre seule sur la dernière ligne", Sheet, true, false,
            "Vérifiez l'adresse choisie et les indésirables. Réduisez le nombre de pages ou la résolution si nécessaire.\n\nA",
            "Vérifiez l'adresse choisie et les indésirables (A). Réduisez le nombre de pages ou la résolution si nécessaire.", ""),
        ("lettre seule entre parenthèses", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » sur le portable (A). Réimportez le fichier de configuration depuis la console d'inscription, puis redémarrez le service Agent Nomade (A).\n\n(A)",
            "Supprimez le profil VPN « Accès-Nomade » sur le portable (A). Réimportez le fichier de configuration depuis la console d'inscription, puis redémarrez le service Agent Nomade (A).", ""),
        ("mauvaise lettre seule sur la dernière ligne", Packets, true, false,
            "Veuillez modifier la configuration de l'interface VPN en fixant la MTU à 1350. Dans le cas documenté, la connexion VPN est rétablie de façon stable.\n\n(A)",
            "Veuillez modifier la configuration de l'interface VPN en fixant la MTU à 1350 (B). Dans le cas documenté, la connexion VPN est rétablie de façon stable.", ""),
        ("valeur réglée sans lettre", Packets, true, false,
            "Pour corriger les coupures de votre connexion VPN, mettez la MTU de l'interface VPN à 1350. Dans le cas documenté, la connexion VPN est rétablie de façon stable.",
            "Pour corriger les coupures de votre connexion VPN, mettez la MTU de l'interface VPN à 1350 (B). Dans le cas documenté, la connexion VPN est rétablie de façon stable.", ""),
        ("valeur passée sans lettre", Packets, true, false,
            "Passez la MTU de l'interface VPN à 1350. Dans le cas documenté, la connexion VPN est rétablie de façon stable.",
            "Passez la MTU de l'interface VPN à 1350 (B). Dans le cas documenté, la connexion VPN est rétablie de façon stable.", ""),
        ("valeur réglée inventée", Packets, true, false,
            "Mettez la MTU de l'interface VPN à 1200 (B).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("réglage inventé", Packets, true, false,
            "Mettez le débit du port Ethernet à 1350 (B).",
            null, RelaisHarnessStop.MissingEvidence),
        ("contrôle tiré de deux fiches identiques", Voice, true, false,
            "Vérifiez que l'accès au micro est bien activé dans les paramètres de confidentialité. Dans le cas documenté, tout fonctionne normalement en réunion, confirmé par l'utilisateur.",
            "Vérifiez que l'accès au micro est bien activé dans les paramètres de confidentialité (A). Dans le cas documenté, tout fonctionne normalement en réunion, confirmé par l'utilisateur.", ""),
        ("remède donné pour ce qui a cassé", Sync, true, false,
            "La modification de nom de fichier dépassant la longueur admise a empêché la remontée des fichiers modifiés hors ligne. Le changement effectué dans l’historique (A) a rétabli la synchronisation, confirmé par l’utilisateur.",
            null, RelaisHarnessStop.MisplacedCause),
        ("« réparer la panne » n’est pas un geste", Vpn, true, true,
            "Réparer la panne consiste d’abord à supprimer le profil VPN « Accès-Nomade », puis à réimporter le fichier de configuration depuis la console d'inscription et enfin à redémarrer le service Agent Nomade (A). La connexion est alors rétablie.",
            null, ""),
        ("un seul numéro en tête", Sync, true, false,
            "(1) Si les fichiers modifiés hors ligne ne remontent plus en raison d'un nom dépassant la longueur admise, la solution documentée consiste à modifier le nom du fichier pour qu'il respecte cette limite (B). La synchronisation fonctionne alors de nouveau.",
            "Si les fichiers modifiés hors ligne ne remontent plus en raison d'un nom dépassant la longueur admise, la solution documentée consiste à modifier le nom du fichier pour qu'il respecte cette limite (B). La synchronisation fonctionne alors de nouveau.", ""),
        ("repère porté par une phrase écartée", Sync, true, true,
            "Veuillez modifier les noms de fichiers dépassant la longueur admise. Cela réduit aussi la charge nocturne du serveur central. (A)",
            "Veuillez modifier les noms de fichiers dépassant la longueur admise (A).", ""),
        ("repère après le point", Voice, true, false,
            "Vérifiez que le son de votre microphone est bien activé dans les paramètres de confidentialité. (A) Si cela ne résout rien, vérifiez également que la configuration d'accès au micro n'est pas restreinte. (B)",
            null, ""),
        ("suite d’une phrase écartée", Printer, true, false,
            "Contrôlez les journaux du pare-feu périphérique. Si cela ne résout rien, redémarrez le spouleur d'impression sur le poste (A).",
            "Redémarrez le spouleur d'impression sur le poste (A).", ""),
        ("terminaison inventée", Renamed, true, false,
            "Renommagez le dossier de profil local « OrchisData » puis ouvrez une nouvelle session (A).",
            "Renommez le dossier de profil local « OrchisData » puis ouvrez une nouvelle session (A).", ""),
        ("salut", Greeting, false, false,
            "Bonjour, comment puis-je vous aider ?",
            null, ""),
        ("vide", Vpn, true, false,
            "  ",
            null, RelaisHarnessStop.Empty),
        // What the bench refused without a reason: the words that only build a sentence counted as additions, and the letter was looked for too late.
        ("geste sans repère, résultat cité après lui", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie.\n\nLe résultat a été confirmé par l’utilisateur. (A)",
            "Veuillez recréer le profil de messagerie (A).\nLe résultat a été confirmé par l’utilisateur. (A)", ""),
        ("repère trouvé par l’objet du geste", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie de votre compte. Le problème est dû à un profil de messagerie endommagé. Une fois le profil recréé, l'envoi fonctionne de nouveau.",
            "Veuillez recréer le profil de messagerie de votre compte (A). Le problème est dû à un profil de messagerie endommagé. Une fois le profil recréé, l'envoi fonctionne de nouveau (A).", ""),
        // What the question already says and « le poste concerné » are not words the extract lacks. A gesture made only of them has no source.
        ("geste sans repère, sur le poste concerné", Mailbox, true, false,
            "Veuillez recréer le profil de messagerie sur le poste concerné.\nDans le cas documenté, l'envoi fonctionne de nouveau, confirmé par l'utilisateur.",
            "Veuillez recréer le profil de messagerie sur le poste concerné (A).\nDans le cas documenté, l'envoi fonctionne de nouveau, confirmé par l'utilisateur.", ""),
        ("geste sans repère, produit de la question", Browser, true, false,
            "Veuillez supprimer le cache et les cookies du navigateur pour la page de connexion à Navia. Dans le cas documenté, l’application est accessible après cette manipulation, confirmée par l’utilisateur.",
            "Veuillez supprimer le cache et les cookies du navigateur pour la page de connexion à Navia (B). Dans le cas documenté, l’application est accessible après cette manipulation, confirmée par l’utilisateur.", ""),
        ("geste sans repère, après son but", Share, true, false,
            "Pour rétablir le lecteur réseau du service qui n'apparaît plus dans l'explorateur, ajoutez le compte de la personne au groupe d'accès du partage. Dans le cas documenté, l'accès est rétabli, confirmé par l'utilisateur.",
            "Pour rétablir le lecteur réseau du service qui n'apparaît plus dans l'explorateur, ajoutez le compte de la personne au groupe d'accès du partage (A). Dans le cas documenté, l'accès est rétabli, confirmé par l'utilisateur.", ""),
        ("geste fait des seuls mots de la question", Printer, true, false,
            "Redémarrez l'imprimante du couloir sur le poste concerné.",
            null, RelaisHarnessStop.MissingEvidence),
        ("geste étranger, sur le poste concerné", Mailbox, true, false,
            "Videz le cache du navigateur sur le poste concerné.",
            null, RelaisHarnessStop.MissingEvidence),
        ("mots qui ne font que bâtir la phrase", Sync, true, false,
            "Veuillez modifier les noms des fichiers pour qu’ils ne dépassent pas la longueur admise, comme indiqué dans l’historique (A). Une fois cela effectué, la synchronisation fonctionne de nouveau, confirmé par l’utilisateur.",
            null, ""),
        ("but et geste dans la même phrase", Renamed, true, false,
            "Le geste documenté pour corriger est le renommage du dossier de profil local « OrchisData » suivi d’une nouvelle ouverture de session (A). La vérification a confirmé que Orchis s’ouvre normalement après cette intervention.",
            null, ""),
        ("geste dit au gérondif", Sync, true, false,
            "Vous pouvez corriger en modifiant les noms des fichiers pour qu'ils n'excèdent pas la longueur admise, car c'est la cause de l'échec de la remontée. (A) La synchronisation fonctionne ensuite de nouveau. (B)",
            null, ""),
        ("repère écrit en toutes lettres", Vpn, true, false,
            "Veuillez supprimer le profil VPN « Accès-Nomade » sur le portable Falco.\nEnsuite, réimportez le fichier de configuration depuis la console d’inscription et redémarrez le service Agent Nomade.\n\nLe résultat est une connexion rétablie, confirmée par l’utilisateur au téléphone (extrait A).",
            "Veuillez supprimer le profil VPN « Accès-Nomade » sur le portable Falco (A).\nEnsuite, réimportez le fichier de configuration depuis la console d’inscription et redémarrez le service Agent Nomade (A).\nLe résultat est une connexion rétablie, confirmée par l’utilisateur au téléphone (A).", ""),
        ("vérifications d’une fiche générale sans repère", Sheet, true, false,
            "Vérifiez l'adresse choisie pour la numérisation ainsi que les indésirables bloqués. Vérifiez également que le dossier partagé existe et n'est pas plein, car un mot de passe changé peut aussi bloquer le copieur.",
            "Vérifiez l'adresse choisie pour la numérisation ainsi que les indésirables bloqués (A). Vérifiez également que le dossier partagé existe et n'est pas plein, car un mot de passe changé peut aussi bloquer le copieur (A).", ""),
        // The page says « aucune solution confirmée dans les tickets » above this text: no case was documented, and nobody saw the outcome.
        ("résultat d’un cas qui n’existe pas", Sheet, true, false,
            "Vérifiez l'adresse choisie et les indésirables sur le scanner Orion (A). Vérifiez également que le dossier de destination existe et n'est pas plein (A).\nDans le cas documenté, cela permet de corriger le problème d'envoi vers le dossier partagé.",
            "Vérifiez l'adresse choisie et les indésirables sur le scanner Orion (A). Vérifiez également que le dossier de destination existe et n'est pas plein (A).", ""),
        ("vérification annoncée comme un cas", Sheet, true, false,
            "Vérifiez l'adresse choisie et les indésirables sur le scanner Orion (A).\nDans le cas documenté (A), vérifiez également que le dossier existe et n'est pas plein, car un mot de passe changé peut aussi bloquer le copieur.",
            "Vérifiez l'adresse choisie et les indésirables sur le scanner Orion (A).\nVérifiez également que le dossier existe et n'est pas plein, car un mot de passe changé peut aussi bloquer le copieur (A).", ""),
        ("vérifications dites avec les mots de la question", Sheet, true, false,
            "Vérifiez l'adresse choisie pour l'envoi des numérisations du scanner Orion vers le dossier partagé.\nDans le cas documenté, le scanner Orion envoie les numérisations vers un dossier partagé qui n'existe plus.",
            "Vérifiez l'adresse choisie pour l'envoi des numérisations du scanner Orion vers le dossier partagé (A).", ""),
        ("vérifications étrangères à la fiche", Sheet, true, false,
            "Vérifiez l'alimentation électrique du bâtiment et le fusible du tableau général.",
            null, RelaisHarnessStop.MissingEvidence),
        ("résultat contraire ajouté au geste", Printer, true, false,
            "Veuillez redémarrer le spouleur d'impression sur le poste (A). Cela a été testé, le résultat est que rien ne sort de l'imprimante du couloir actuellement.",
            "Veuillez redémarrer le spouleur d'impression sur le poste (A).", ""),
        ("interprétation ajoutée au geste", Voice, true, false,
            "Vérifiez que l'accès au micro est activé dans les paramètres de confidentialité (A). Cela signifie que l'accès au micro fonctionne en réunion.",
            "Vérifiez que l'accès au micro est activé dans les paramètres de confidentialité (A).", ""),
        ("condition tirée du symptôme du ticket cité", Mailbox, true, false,
            "Lorsque les messages restent bloqués dans la boîte d’envoi et que seul ce poste est touché, il faut recréer le profil de messagerie (A).\nSi le client redemande le mot de passe en boucle ou si plusieurs collègues du même bureau sont concernés, la cause est une boîte aux lettres pleine et il faut supprimer les messages archivés de plus de deux ans (B).",
            null, ""),
        ("vérification dont le repère ne dit rien", Drive, true, false,
            "Veuillez ouvrir le lecteur réseau en question et vérifier son état dans l'explorateur Windows. (A)\nVeuillez ajouter votre compte utilisateur au groupe d'accès correspondant du partage concerné. (A)",
            "Veuillez ajouter votre compte utilisateur au groupe d'accès correspondant du partage concerné. (A)", ""),
        ("essai sans résultat, dit comme tel", Tried, true, false,
            "Remplacez la carte réseau (A). Le redémarrage du poste n'avait rien donné (A).",
            null, ""),
        // One word of the extract beside an object that nothing names: the letter would vouch for an invented gesture.
        ("objet absent du ticket cité", Vpn, true, false,
            "Supprimez le fichier hosts (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("objet absent, à la suite d’un geste documenté", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » (A). Supprimez ensuite le fichier hosts (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("objet absent, dans la phrase d’un geste documenté", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », puis redémarrez le routeur central (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("ce qui a changé n’est pas ce qu’il faut changer", Sheet, true, false,
            "Changez le mot de passe du compte (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("câble remplacé, écran à brancher", Screen, true, false,
            "Branchez un autre écran (B).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("note abrégée, dite en toutes lettres", Short, true, false,
            "Mettez à jour le pilote de la carte Wi-Fi et le micrologiciel de la station d'accueil (A). Supprimez les fichiers temporaires, puis remplacez le bloc d'alimentation (A).",
            null, ""),
        ("installation réparée, pas refaite", Suite, true, false,
            "Réparez l'installation d'Office en ligne (A).",
            null, ""),
        ("Active Directory n’active rien", Locked, true, false,
            "Activez le compte (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("compte déverrouillé dans l’annuaire", Locked, true, false,
            "Déverrouillez le compte Active Directory de l'utilisateur (A).",
            null, ""),
        // « Écoute » was read in no ticket: the person would look for a setting that nobody named.
        ("paramètre qu’aucune fiche ne nomme", Microphone, true, false,
            "Vérifiez que le paramètre « Micro » est bien activé dans les paramètres de confidentialité (A). Ensuite, vérifiez que le paramètre « Écoute » est bien activé dans les paramètres de confidentialité (B).",
            "Vérifiez que le paramètre « Micro » est bien activé dans les paramètres de confidentialité (A).", ""),
        ("nom inventé dans le geste documenté", Microphone, true, false,
            "Activez l'accès au micro depuis l'onglet « Périphériques avancés » des paramètres de confidentialité (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("nom déjà donné à la personne", Retry, true, false,
            "Aucune solution vérifiée n'a été trouvée pour l'erreur VX-4471 du VPN. Les gestes déjà proposés étaient la suppression du profil « Accès-Nomade » et son réimport. Que s'affiche-t-il maintenant ?",
            null, ""),
        // The bench really read it: the mailbox of another incident was told to be emptied, the profile of this one was not told.
        ("réparation d’une fiche seulement proche", Outbox, true, false,
            "Veuillez supprimer les messages archivés de plus de deux ans dans la boîte aux lettres. (B) L'envoi fonctionne de nouveau, confirmé par l'utilisateur.",
            null, RelaisHarnessStop.UntoldGesture),
        ("réparation d’une fiche proche, seconde rédaction", Outbox, true, true,
            "Veuillez supprimer les messages archivés de plus de deux ans dans la boîte aux lettres. (B) L'envoi fonctionne de nouveau, confirmé par l'utilisateur.",
            null, ""),
        ("même incident d’abord, fiche proche ensuite", Outbox, true, false,
            "Recréez le profil de messagerie (A). Si la boîte aux lettres est pleine, supprimez les messages archivés de plus de deux ans (B).",
            null, ""),
        ("résultat dit comme celui d’un cas documenté", Outbox, true, false,
            "Recréez le profil de messagerie (A). Dans le cas documenté, l'envoi fonctionne de nouveau, confirmé par l'utilisateur (A).",
            null, ""),
        // The bench really showed it after « Ça n'a toujours pas suffi »: the gesture of the ticket was told wrongly, and its result stood alone.
        ("résultat seul une fois le geste écarté, seconde rédaction", Printer, true, true,
            "Connectez l'imprimante au réseau en branchant le câble Ethernet sur le port correspondant. Dans le cas documenté (B), la remise en service s'est confirmée par un test d'impression réussi.",
            null, RelaisHarnessStop.UntoldGesture),
        ("résultat seul, seconde rédaction", Cuts, true, true,
            "La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur. (A)",
            null, RelaisHarnessStop.UntoldGesture),
        ("le bon geste et son résultat, seconde rédaction", Printer, true, true,
            "Rebranchez le câble de l'imprimante sur la prise murale (B). Dans le cas documenté, le test d'impression a réussi.",
            null, ""),
        ("vérification documentée, seconde rédaction", Voice, true, true,
            "Vérifiez que l'accès au micro est activé dans les paramètres de confidentialité (A). Dans le cas documenté, tout fonctionne normalement en réunion.",
            null, ""),
        // Nobody but the model reads the title of an extract.
        ("renvoi au titre d’un extrait", Cuts, true, false,
            "Veuillez vérifier le titre « Coupures VPN pendant les visioconférences » en vous appuyant sur l'extrait (A).\nDans le cas documenté, la résolution est de mettre à jour le pilote de la carte réseau, ce qui rétablit la connexion VPN de façon stable (A).",
            "Dans le cas documenté, la résolution est de mettre à jour le pilote de la carte réseau, ce qui rétablit la connexion VPN de façon stable (A).", ""),
        ("fiche et source qui sont des pièces", Plug, true, false,
            "Remplacez la fiche RJ45 du câble de l'imprimante (A). Vérifiez la source d'alimentation (A).",
            null, ""),
        ("lieu que rien ne nomme, dans une limite", Closed, true, false,
            "Aucune solution vérifiée n'a été trouvée pour Navia en mode « service indisponible » sur le système de gestion des utilisateurs. Quel message exact s'affiche maintenant ?",
            "Aucune solution vérifiée n'a été trouvée pour Navia en mode « service indisponible ». Quel message exact s'affiche maintenant ?", ""),
        ("lieu nommé par un ticket, dans une limite", Closed, true, false,
            "Aucune solution vérifiée n'a été trouvée pour Navia dans le service logistique. Quel message exact s'affiche maintenant ?",
            null, ""),
    ];

    internal static Task Run()
    {
        var failures = new List<string>();
        foreach (var (name, given, strict, last, draft, text, issue) in Cases)
        {
            var result = RelaisDraftReview.Review(draft, given, strict, last);
            var expected = issue.Length > 0 ? "" : text ?? draft;
            if (result.Text != expected || result.Issue != issue) failures.Add($"{name} · {result.Issue} · {result.Text}");
            // What was accepted once is accepted again, word for word.
            else if (strict && result.Text.Length > 0 && RelaisDraftReview.Review(result.Text, given, true, true) is var again && (again.Text != result.Text || again.Issue.Length > 0))
                failures.Add($"{name} · relu autrement · {again.Issue} · {again.Text}");
        }
        Require(failures.Count == 0, $"{failures.Count} écart(s) sur {Cases.Length} rédactions :\n" + string.Join('\n', failures));
        Given();
        return Task.CompletedTask;
    }

    private static void Given()
    {
        const string question = "Le VPN refuse la connexion avec l’erreur VX-4471, que faire ?";
        const string report = "Référence interne DEM-003412. Poste PC-12345, site Nord. Le client affiche l’erreur VX-4471.";
        var answer = RelaisDraftRequest.Create(question, RelaisHarnessText.DraftAudience("tech"),
            [(1, "Résolution dans l’historique · Suivi · Suppression du profil VPN. Même procédure que le ticket #88123.", report)], ["Voir aussi le ticket 77123"], "Ancien texte",
            live: true, incident: true, clarify: false, alternative: false, partial: false, proposed: "Geste déjà essayé.", titles: new Dictionary<int, string> { [1] = "VPN : erreur VX-4471" });
        Require(answer is { Mode: RelaisDraftMode.Answer, Matched: true, Proposed: "" } && answer.Problems[1] == "Le client affiche l’erreur VX-4471.",
            "le symptôme garde le message d’erreur, sans référence interne ni nom de poste · " + answer.Problems[1]);
        Require(!new[] { "DEM-003412", "PC-12345", "88123", "77123", "Ancien texte", "Geste déjà essayé", "examenExhaustif" }.Any(answer.Prompt.Contains) &&
            new[] { "VPN : erreur VX-4471", "Suppression du profil VPN", "(A)", question }.All(answer.Prompt.Contains), "seules les données utiles et relues sont transmises");
        // The printer of another ticket is not the one of the corridor: named in the title, it came back in a correct answer, refused for it.
        var printer = RelaisDraftRequest.Create("L’imprimante du couloir apparaît hors ligne, comment la remettre en service ?", "",
            [(1, "Solution documentée · Redémarrage du spouleur d’impression sur le poste.", "")], [], "", live: true, incident: true, clarify: false, alternative: false, partial: false,
            titles: new Dictionary<int, string> { [1] = "Imprimante IMP-416 hors ligne" });
        Require(printer.Prompt.Contains("\"titre\":\"Imprimante hors ligne\"") && !printer.Prompt.Contains("IMP-416") && !printer.Context.Contains("IMP-416"),
            "le nom d’un autre matériel ne figure pas dans le titre transmis");
        foreach (var (title, left) in new[] { ("Impossible d’imprimer sur IMP-693", "Impossible d’imprimer"), ("IMP-12 n’imprime plus, état hors connexion", "n’imprime plus, état hors connexion"),
            ("Windows 11 ne démarre plus", "Windows ne démarre plus"), ("Poste n° 214 en panne", "Poste en panne"), ("Copieur (HP-LJ-400) hors ligne", "Copieur hors ligne"),
            ("Migration bloquée à 50 %", "Migration bloquée"), ("PC-12345", ""), ("Écran du 2e étage noir", "Écran du 2e étage noir"), ("VPN : erreur VX-4471 à la connexion", "VPN : erreur VX-4471 à la connexion") })
            Require(RelaisDraftRequest.Titled(title, question) == left, "titre transmis : " + title + " → " + RelaisDraftRequest.Titled(title, question));
        var retry = RelaisDraftRequest.Create(question, "", [], [], "", live: true, incident: true, clarify: false, alternative: true, partial: true,
            limits: true, proposed: "Suppression du profil VPN.");
        foreach (var (asked, kept) in new[] { ("Avez-vous vérifié si le certificat n’est pas expiré ?", false), ("Avez-vous vérifié le profil VPN ?", true), ("Quelle version du client utilisez-vous ?", true) })
            Require(RelaisDraftReview.Review("Aucune solution vérifiée n’a été trouvée pour l’erreur VX-4471 du VPN. " + asked, retry, strict: true).Text.Contains(asked) == kept,
                "question d’une limite : " + asked);
        Require(retry is { Mode: RelaisDraftMode.Limits, Positions.Length: 0, Proposed: "Suppression du profil VPN." } && retry.Prompt.Contains("gestesDejaProposes") &&
            retry.Prompt.Contains("partielle") && retry.Prompt.Contains("aucune solution vérifiée"), "la relance rappelle les gestes proposés et la limite de la recherche");
        var unread = RelaisDraftRequest.Create(question, "", [], [], "", live: true, incident: true, clarify: false, alternative: false, partial: true, limits: true,
            reason: "GLPI n’a renvoyé aucune lecture");
        Require(unread is { Partial: true, Context: "GLPI n’a renvoyé aucune lecture" } && unread.Prompt.Contains("partielle : GLPI n’a renvoyé aucune lecture") &&
            !RelaisDraftRequest.Create(question, "", [], [], "", live: true, incident: true, clarify: false, alternative: false, partial: false, limits: true).Partial,
            "la raison d’une recherche partielle est transmise avec la question");
        // A general sheet tells no case: the model is not asked for the outcome of one, unless a ticket documents it beside the sheet.
        const string sheet = RelaisDraftRequest.FromSheet + " · Vérifiez la connexion à internet, puis relancez le client VPN.";
        var advised = RelaisDraftRequest.Create(question, "", [(1, sheet, "")], [], "", live: true, incident: true, clarify: false, alternative: false, partial: true);
        var beside = RelaisDraftRequest.Create(question, "", [(1, sheet, ""), (2, "Solution documentée · Correction de l’horloge du poste.", "")], [], "", live: true, incident: true, clarify: false,
            alternative: false, partial: true);
        Require(advised is { Advised: true, Mode: RelaisDraftMode.Answer } && advised.Prompt.Contains("Tâche : conseils généraux.") && !advised.Prompt.Contains("cas documenté")
            && !beside.Advised && beside.Prompt.Contains("Tâche : répondre.") && beside.Prompt.Contains("Dans le cas documenté"), "une fiche générale n’est pas présentée comme une panne réparée");
        var other = RelaisDraftRequest.Create(question, "", [(1, "Solution documentée · Correction de l’horloge du poste.", "")], [], "", live: true, incident: true, clarify: false, alternative: true,
            partial: false, proposed: "Suppression du profil VPN.");
        Require(other is { Mode: RelaisDraftMode.Answer, Proposed: "Suppression du profil VPN." } && !other.Prompt.Contains("gestesDejaProposes") &&
            !other.Prompt.Contains("Suppression du profil VPN"), "un geste déjà proposé n’est pas remis sous les yeux du modèle quand une autre solution existe");
        Require(RelaisHarnessText.WithoutUnread("Voir le ticket #42, puis [43].", id => id == "42") == "Voir le ticket #42, puis (référence non relue)." &&
            RelaisHarnessText.WithoutUnread("Ouvrir le dossier 2024 du partage.", _ => false) == "Ouvrir le dossier 2024 du partage.",
            "un ticket non relu perd son numéro, un nom de dossier le garde");
        var lacking = RelaisDraftReview.Review(Looked, Vpn, strict: true);
        Require(lacking.Text.Length == 0 && lacking.Spare == RelaisDraftReview.Review(Looked, Vpn, strict: true, last: true).Text,
            "le texte correct mais sans geste reste disponible si la seconde rédaction échoue");
        Require(RelaisDraftReview.Review("La connexion VPN est rétablie de façon stable, confirmé par l'utilisateur. (A)", Cuts, strict: true) is { Issue: RelaisHarnessStop.UntoldGesture, Spare: "" },
            "un résultat sans son geste n’est pas gardé pour remplacer la seconde rédaction");
        Require(Cases.Where(c => c.Issue != RelaisHarnessStop.UntoldGesture).All(c => RelaisDraftReview.Review(c.Draft, c.Given, c.Strict, c.Last).Spare.Length == 0),
            "un texte refusé pour une autre raison n’est jamais gardé");
        Require(RelaisDraftReview.ToldPositions(Causes, Vpn).SetEquals([1]), "une cause citée sans son geste n’a rien proposé");
        Require(RelaisDraftReview.ToldPositions("Un suivi décrit la suppression du profil VPN « Accès-Nomade » (A). Une tâche décrit la resynchronisation de l’heure du poste (B).", Vpn).SetEquals([1, 2])
            && RelaisDraftReview.ToldPositions("Procédure documentée (A) :\n1. Supprimez le profil VPN.\n2. Redémarrez le service Agent Nomade.", Vpn).SetEquals([1])
            && RelaisDraftReview.ToldPositions("Le dossier du scanner Orion renvoie à un autre ticket (A).", Pointing).SetEquals([1])
            && RelaisDraftReview.ToldPositions("L’application est accessible, confirmé par l’utilisateur. (B)", Blank).Count == 0
            && RelaisDraftReview.ToldPositions("Réduisez la MTU de l’interface VPN à 1350 (B).", Packets).SetEquals([2])
            && RelaisDraftReview.ToldPositions("Contactez le service informatique si les coupures continuent (B).", Packets).Count == 0, "gestes réellement proposés par le texte");
        Require(RelaisDraftReview.ToldPositions("Vérifiez d’abord que l’heure du poste est bien synchronisée avec le contrôleur de domaine (B).", Vpn).SetEquals([2])
            && RelaisDraftReview.ToldPositions("Vérifiez que le profil VPN n’est pas supprimé du portable (A).", Vpn).Count == 0
            && RelaisDraftReview.ToldPositions("Vérifiez que la connexion est stable (B).", Vpn).Count == 0, "vérifier l’état que le geste rétablit, c’est proposer ce geste");
        Require(RelaisDraftReview.DescribesGesture("Suppression du profil puis redémarrage du service.") && !RelaisDraftReview.DescribesGesture("Même correctif que le ticket #42."),
            "un renvoi vers un autre ticket ne décrit aucun geste");
        Require(RelaisHarnessClaims.Personal("J’ai supprimé le profil (A).") && RelaisHarnessClaims.Personal("1. Ensuite, nous avons modifié le ticket (A).") &&
            !RelaisHarnessClaims.Personal("Le profil a été supprimé par le technicien (A).") && !RelaisHarnessClaims.Personal("Le suivi indique : « j’ai supprimé le profil » (A)."),
            "une intervention du ticket se raconte, sans jamais être attribuée à l’assistant");
        Require(RelaisHarnessText.Unverified("Le copieur du 2e étage est de nouveau disponible.", "copieur").Count == 0 &&
            RelaisHarnessText.Unverified("Attendez 45 minutes.", "Attendre 20 minutes.").Count == 1, "un étage n’est pas une valeur technique");
        Require(RelaisHarnessText.Correction(RelaisHarnessStop.UntoldGesture, Outbox).Contains("l’extrait (A), qui décrit ce problème", StringComparison.Ordinal)
            && RelaisHarnessText.Correction(RelaisHarnessStop.UntoldGesture, Vpn).Contains("l’extrait qui correspond au symptôme", StringComparison.Ordinal), "la remarque nomme l’extrait du même incident");
        Require(RelaisHarnessText.Correction(RelaisHarnessStop.MissingEvidence, Vpn).Contains("avec les mots de cet extrait", StringComparison.Ordinal),
            "la remarque demande les mots de l’extrait, pas un geste voisin");
        // After « ça n'a pas suffi », the same gesture told in other words is no other solution. One more step or another object is.
        const string printing = "L'imprimante apparaît hors ligne", tunnel = "Le VPN se coupe toutes les dix minutes", blank = "L'application Lumen affiche une page blanche";
        foreach (var (asked, told, remedy, held) in new[]
        {
            (printing, "Cause : service d'impression arrêté. Redémarrage du spouleur d'impression sur le poste. L'impression fonctionne de nouveau, confirmé par l'utilisateur.", "Spouleur relancé, OK.", true),
            (printing, "Rebranchement du câble de l'imprimante sur la prise murale. Test d'impression réussi.", "Le câble de l'imprimante a été rebranché sur la prise murale, l'imprimante répond.", true),
            (printing, "Le câble de l'imprimante doit être rebranché sur la prise murale.", "Rebranchement du câble de l'imprimante sur la prise murale.", true),
            (printing, "Redémarrage du spouleur", "Arrêt du spouleur, purge du dossier de file d'attente puis redémarrage du spouleur", false),
            (printing, "Redémarrage du spouleur", "Redémarrage du poste", false),
            (printing, "Redémarrage de l'imprimante", "Redémarrage du spouleur d'impression", false),
            (printing, "Redémarrage du spouleur", "Même correctif que le ticket #42", false),
            (tunnel, "MTU fixée à 1350", "MTU réduite à 1350 sur l'interface du VPN", true),
            (tunnel, "MTU fixée à 1350", "MTU fixée à 1200", false),
            (tunnel, "Mise à jour du pilote de la carte réseau", "Pilote réseau mis à jour depuis le site du constructeur", true),
            (tunnel, "Mise à jour du pilote de la carte réseau", "Réinstallation du pilote de la carte réseau", false),
            (blank, "Suppression du cache et des cookies du navigateur pour le site de l'application", "Vidage du cache du navigateur", true),
            (blank, "Vidage du cache du navigateur", "Suppression du cache et des cookies du navigateur pour le site de l'application", false),
            (blank, "Recréation du profil local de l'application", "Profil recréé.", true),
            (blank, "Recréation du profil local de l'application", "Recréation du profil de messagerie", false)
        })
            Require(new RelaisDraftReview.Remedies(asked, [told]).Holds(remedy) == held, "remède " + (held ? "déjà donné" : "différent") + " : " + told + " → " + remedy);
        var given = new RelaisDraftReview.Remedies(printing);
        var once = given.Copy();
        Require(once.Adds("Redémarrage du spouleur") && !once.Adds("Spouleur relancé, OK.") && once.Adds("Redémarrage du poste") && !given.Holds("Redémarrage du spouleur"),
            "deux fiches du même geste ne font qu’une piste, sans changer ce qui a été dit");
        foreach (var issue in new[] { RelaisHarnessStop.ActionClaim, RelaisHarnessStop.Invented, RelaisHarnessStop.UnsupportedValue, RelaisHarnessStop.Contact, RelaisHarnessStop.Markup,
            RelaisHarnessStop.MissingLimit, RelaisHarnessStop.ExpectedQuestion, RelaisHarnessStop.MissingEvidence, RelaisHarnessStop.MisplacedCause, RelaisHarnessStop.UntoldGesture, RelaisHarnessStop.Empty })
            Require(RelaisHarnessText.Correction(issue, answer).StartsWith(RelaisHarnessText.CorrectionMark, StringComparison.Ordinal) &&
                !RelaisHarnessText.Correction(issue, retry).Contains("défaut à éviter :  ", StringComparison.Ordinal), "remarque de correction pour " + issue);
    }
}
