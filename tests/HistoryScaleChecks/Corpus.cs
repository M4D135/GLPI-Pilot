using System.Globalization;
using System.Security.Cryptography;
using System.Text;

// Deterministic fictional corpus. Every ticket is a pure function of (Seed, id):
// no file, no network, no real person, site or product. The same build produces
// the same 180,000 tickets on every runner, so batches and reruns stay comparable.
internal enum Outcome { Open, Solution, Followup, Task, OldAction, AdminClosure, Unanswered }

internal sealed record Entry(string Kind, DateTime At, string Author, string Text);

internal sealed record Ticket(int Id, string Title, int Status, int Entity, DateTime Created, DateTime Modified,
    string Requester, string Description, IReadOnlyList<Entry> Timeline, IReadOnlyList<Entry> Log,
    Outcome Outcome, string Family, string Fix, bool Denied)
{
    internal string StatusLabel => Corpus.StatusLabels[Status];
    internal bool Active => Status is >= 1 and <= 4;
    internal bool Useful => Outcome is Outcome.Solution or Outcome.Followup or Outcome.Task or Outcome.OldAction;
}

// Each expected ticket comes with one word of its documented gesture, in the same order.
internal sealed record Witness(string Key, string Question, int[] Expected, int[] Forbidden, string[] Words, string Verdict, string Note);

internal sealed record Remedy(string Cause, string Gesture, string Result);

internal sealed record Family(string Key, string[] Titles, string[] Symptoms, Remedy[] Remedies);

internal static class Corpus
{
    internal const ulong Seed = 0x5920_1800_00UL;
    internal const int DefaultTotal = 180_000;
    internal static int Remedies(string family) => Families.First(item => item.Key == family).Remedies.Length;
    internal static readonly string[] StatusLabels = ["", "Nouveau", "En cours (Attribué)", "En cours (Planifié)", "En attente", "Résolu", "Clos"];
    internal static readonly string[] Entities = ["Entité racine > Siège", "Entité racine > Agences", "Entité racine > Ateliers"];
    private static readonly DateTime Epoch = new(2018, 1, 8, 8, 0, 0, DateTimeKind.Unspecified);

    private static readonly string[] Sites = ["Agence Nord-1", "Agence Nord-2", "Agence Sud-1", "Agence Sud-2", "Agence Est-1", "Agence Ouest-1",
        "Siège bâtiment A", "Siège bâtiment B", "Atelier 3", "Atelier 7", "Dépôt central", "Annexe formation"];
    private static readonly string[] Places = ["le domicile", "l'hôtel", "le site client", "le train", "l'agence", "la salle de réunion"];
    // The witnesses keep their own names: a documented solution elsewhere for « Navia » or « Orchis » would be a right answer too.
    internal static readonly string[] Apps = ["Ficaire", "Lumen", "Coriandre", "Lobélie", "Corvus", "Mélia", "Astrée", "Pivoine"];
    private static readonly string[] Impacts = ["Le travail du service est bloqué.", "L'utilisateur contourne par un autre poste.",
        "Plusieurs collègues du même bureau sont concernés.", "Seul ce poste est touché.", "Le problème revient chaque matin.",
        "Urgence modérée, une échéance tombe en fin de semaine.", "Déjà signalé oralement la semaine précédente."];
    private static readonly string[] Asks = ["Pouvez-vous préciser le message exact affiché ?", "Depuis quand le problème se produit-il ?",
        "Le poste a-t-il été redémarré depuis ?", "Un collègue rencontre-t-il le même comportement ?", "Merci de joindre une capture de l'erreur."];
    private static readonly string[] Replies = ["Toujours pareil ce matin.", "Message identique après redémarrage.", "Le souci revient par moments.",
        "Je suis absent jusqu'à lundi, merci de patienter.", "Capture transmise par messagerie interne."];
    private static readonly string[] Afterwards = ["Relance pour clôture.", "Vérification mensuelle du parc effectuée.", "Demande de matériel notée dans une autre demande.",
        "Rappel de l'utilisateur : fonctionnement normal depuis.", "Dossier conservé pour le suivi qualité.", "Passage du prestataire pour l'entretien annuel."];
    private static readonly string[] Closures = ["Clôture automatique : aucune réponse de l'utilisateur après trois relances.",
        "Ticket clos administrativement lors de la revue mensuelle des demandes anciennes.", "Fermeture : doublon d'une autre demande.",
        "Sans retour du demandeur. Clôture.", "Ticket fermé à la demande du responsable, sans intervention."];

    // Gestures name an operation on a technical target and results state an explicit
    // recovery, without reservation words: the wording a careful technician would use.
    internal static readonly Family[] Families =
    [
        new("vpn-connexion", ["VPN : connexion impossible depuis {place}", "Impossible de se connecter au VPN", "Accès distant refusé au démarrage du VPN"],
            ["Le client d'accès distant affiche « connexion refusée » dès la saisie du code.", "La connexion VPN échoue après l'authentification.", "Le tunnel ne monte pas, le client reste sur « connexion en cours »."],
            [new("certificat machine expiré", "Renouvellement du certificat machine depuis la console d'inscription puis redémarrage du client d'accès distant", "La connexion VPN est rétablie"),
             new("compte verrouillé", "Déverrouillage du compte dans l'annuaire et nouvelle saisie du mot de passe", "La connexion VPN est rétablie"),
             new("client d'accès distant obsolète", "Désinstallation de l'ancien client puis installation de la version en vigueur du client d'accès distant", "La connexion VPN est rétablie"),
             new("port bloqué par la box du domicile", "Modification du profil VPN : activation du mode de secours TCP 443", "La connexion VPN est rétablie depuis le domicile")]),
        new("vpn-coupures", ["VPN : déconnexions répétées", "Le VPN se coupe toutes les dix minutes", "Coupures VPN pendant les visioconférences"],
            ["Le VPN se connecte normalement puis se coupe plusieurs fois par heure.", "La session distante tombe dès qu'un gros fichier est transféré.", "Le tunnel reste monté et se déconnecte pendant les appels."],
            [new("fragmentation des paquets", "Modification de la configuration de l'interface VPN : MTU fixée à 1350", "La connexion VPN est rétablie de façon stable"),
             new("mise en veille de la carte Wi-Fi", "Économie d'énergie de la carte Wi-Fi désactivée dans le gestionnaire de périphériques", "La connexion VPN est rétablie de façon stable"),
             new("pilote réseau ancien", "Mise à jour du pilote de la carte réseau", "La connexion VPN est rétablie de façon stable")]),
        new("imprimante-bourrage", ["Imprimante {device} : bourrage papier", "Bourrage à répétition sur {device}", "{device} : feuilles froissées en sortie"],
            ["L'imprimante signale un bourrage à chaque impression recto verso.", "Les feuilles restent coincées à la sortie du bac.", "Le voyant de bourrage reste allumé alors que le bac est vide."],
            [new("galet d'entraînement usé", "Remplacement du galet d'entraînement du bac 2 de l'imprimante", "L'impression fonctionne de nouveau"),
             new("fragment de papier resté dans l'unité recto verso", "Nettoyage des rouleaux de l'imprimante après retrait d'un fragment de feuille", "L'impression fonctionne de nouveau"),
             new("papier humide", "Remplacement de la ramette de papier de l'imprimante", "L'impression fonctionne de nouveau")]),
        new("imprimante-hors-ligne", ["Imprimante {device} hors ligne", "{device} n'imprime plus, état hors connexion", "Impossible d'imprimer sur {device}"],
            ["L'imprimante apparaît hors ligne sur tous les postes du bureau.", "Les documents partent et rien ne sort, l'état indique « hors connexion ».", "Le poste ne trouve plus l'imprimante du couloir."],
            [new("adresse réseau modifiée", "Recréation du port d'impression avec la nouvelle adresse de l'imprimante", "Test d'impression réussi"),
             new("câble débranché", "Rebranchement du câble de l'imprimante sur la prise murale", "Test d'impression réussi"),
             new("service d'impression arrêté", "Redémarrage du spouleur d'impression sur le poste", "L'impression fonctionne de nouveau")]),
        new("impression-file", ["Impression bloquée dans la file d'attente", "Travaux d'impression en erreur", "La file d'impression ne se vide pas"],
            ["Un document reste en tête de file avec l'état « Erreur » et bloque les suivants.", "Les travaux s'accumulent et rien ne s'imprime.", "Le travail en tête de la file d'impression refuse d'être supprimé."],
            [new("travail corrompu dans la file", "Arrêt du spouleur, purge du dossier de file d'attente puis redémarrage du spouleur", "L'impression fonctionne de nouveau"),
             new("pilote d'impression défectueux", "Réinstallation du pilote universel de l'imprimante", "L'impression fonctionne de nouveau")]),
        new("application-inaccessible", ["Application {app} inaccessible", "{app} ne s'ouvre plus", "Erreur à l'ouverture de {app}"],
            ["L'application affiche une page blanche après l'authentification.", "Un message « service indisponible » apparaît au lancement.", "L'application se ferme aussitôt ouverte."],
            [new("profil applicatif corrompu", "Recréation du profil local de l'application", "L'application est accessible"),
             new("raccourci pointant vers l'ancien serveur", "Remplacement du raccourci par la nouvelle adresse du service", "L'application est accessible"),
             new("licence manquante", "Ajout d'une licence au compte dans la console d'administration", "L'application est accessible"),
             new("cache du navigateur", "Suppression du cache et des cookies du navigateur pour le site de l'application", "L'application est accessible")]),
        new("messagerie", ["Messagerie : envoi impossible", "Les messages restent dans la boîte d'envoi", "Boîte aux lettres saturée"],
            ["Les messages envoyés restent bloqués dans la boîte d'envoi.", "Un avis de dépassement de quota s'affiche à chaque envoi.", "Le client de messagerie redemande le mot de passe en boucle."],
            [new("boîte aux lettres pleine", "Suppression des messages archivés de plus de deux ans dans la boîte aux lettres", "L'envoi fonctionne de nouveau"),
             new("profil de messagerie endommagé", "Recréation du profil de messagerie", "L'envoi fonctionne de nouveau")]),
        new("mot-de-passe", ["Mot de passe expiré", "Compte verrouillé", "Ouverture de session refusée"],
            ["L'ouverture de session est refusée avec un message de mot de passe expiré.", "Le compte se verrouille plusieurs fois par jour.", "L'utilisateur reste bloqué à l'ouverture de sa session depuis ce matin."],
            [new("mot de passe expiré", "Réinitialisation du mot de passe avec changement obligatoire à la première ouverture", "La session fonctionne de nouveau"),
             new("ancien mot de passe enregistré sur le téléphone", "Suppression du compte de messagerie enregistré sur le téléphone", "La session fonctionne de nouveau")]),
        new("wifi", ["Wi-Fi : connexion refusée en salle de réunion", "Le poste ne voit plus le réseau Wi-Fi", "Connexion Wi-Fi très lente"],
            ["Le poste reste sur « authentification » et n'obtient aucune adresse.", "Le réseau Wi-Fi de l'entreprise n'apparaît plus dans la liste.", "Le débit s'effondre dès que l'on s'éloigne du bureau."],
            [new("profil Wi-Fi obsolète", "Suppression du profil Wi-Fi enregistré sur le poste", "Le Wi-Fi fonctionne normalement"),
             new("borne saturée", "Redémarrage de la borne et répartition des postes sur la seconde borne", "Le Wi-Fi fonctionne normalement")]),
        new("lecteur-reseau", ["Lecteur réseau absent", "Dossier partagé introuvable", "Accès refusé sur le partage du service"],
            ["Le lecteur du service n'apparaît plus dans l'explorateur.", "Un message d'accès refusé s'affiche à l'ouverture du dossier partagé.", "Les raccourcis vers le partage restent sans réponse."],
            [new("script de connexion interrompu", "Ajout du lecteur réseau sur le poste par le script de connexion", "L'accès est rétabli"),
             new("utilisateur absent du groupe d'accès", "Ajout du compte au groupe d'accès du partage", "L'accès est rétabli")]),
        new("ecran", ["Écran externe absent", "Station d'accueil : écrans noirs", "Affichage qui clignote"],
            ["Le second écran reste noir une fois le portable posé sur la station d'accueil.", "L'affichage clignote toutes les quelques minutes.", "Le poste détecte un écran sur deux."],
            [new("micrologiciel de la station d'accueil ancien", "Mise à jour du micrologiciel de la station d'accueil des écrans", "L'affichage fonctionne normalement"),
             new("câble vidéo défectueux", "Remplacement du câble vidéo", "L'affichage fonctionne normalement")]),
        new("lenteur", ["Poste très lent", "Démarrage interminable", "Le poste se fige plusieurs fois par jour"],
            ["Le poste met plus de dix minutes à démarrer.", "Les applications se figent dès que deux fenêtres sont ouvertes.", "Le disque tourne en permanence."],
            [new("disque presque plein", "Nettoyage du disque du poste", "Le poste fonctionne normalement"),
             new("mémoire insuffisante", "Ajout d'une barrette de mémoire dans le poste", "Le poste fonctionne normalement")]),
        new("audio", ["Son coupé en visioconférence", "Micro absent des réglages", "Casque muet"],
            ["Les correspondants n'entendent pas l'utilisateur en réunion.", "Le casque reste muet pendant les appels.", "Le micro n'apparaît pas dans les réglages de la visioconférence."],
            [new("mauvais périphérique par défaut", "Configuration modifiée : casque choisi comme périphérique d'entrée et de sortie", "Tout fonctionne normalement en réunion"),
             new("accès au micro refusé", "Paramètres de confidentialité modifiés : accès au micro activé", "Tout fonctionne normalement en réunion")]),
        new("synchronisation", ["Synchronisation des fichiers en erreur", "Fichiers absents après synchronisation", "Conflits de version sur le dossier partagé"],
            ["Le client de synchronisation affiche une croix rouge sur plusieurs dossiers.", "Les fichiers modifiés hors ligne ne remontent pas.", "Des copies en conflit apparaissent à chaque enregistrement."],
            [new("nom de fichier trop long", "Modification des noms de fichiers dépassant la longueur admise", "La synchronisation fonctionne de nouveau"),
             new("session du client expirée", "Déconnexion puis reconnexion du client de synchronisation", "La synchronisation fonctionne de nouveau")]),
    ];

    private static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15; x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9; x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
        return x ^ (x >> 31);
    }

    private struct Rng(ulong state)
    {
        private ulong _state = state;
        internal ulong Next() => _state = Mix(_state);
        internal int Below(int bound) => (int)(Next() % (ulong)bound);
        internal T Pick<T>(T[] items) => items[Below(items.Length)];
        internal bool Chance(int perThousand) => Below(1000) < perThousand;
    }

    private static string Person(int number) => $"Demandeur {number:0000}";
    private static string Tech(int number) => $"Technicien {number:00}";
    internal static string Stamp(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    internal static DateTime CreatedAt(int id) => Epoch.AddMinutes(23L * id).AddSeconds(id % 53);

    // Witness tickets carry the expected answers. Several sit in the last pages,
    // far outside the active table, so only a complete inventory can reach them.
    private static readonly Dictionary<int, Func<int, Ticket>> Fixed = new()
    {
        [179412] = id => Closed(id, "VPN : connexion refusée, erreur VX-4471", "vpn-connexion",
            "Depuis la mise à jour du portable série Falco, le client d'accès distant refuse la connexion et affiche l'erreur VX-4471 juste après la saisie du code.",
            Outcome.OldAction, "Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade",
            [F(0, "Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade. Connexion rétablie, confirmée par l'utilisateur au téléphone."),
             F(1, "Rappel de l'utilisateur : fonctionnement normal depuis deux jours."), F(2, "Demande de matériel sans rapport notée dans une autre demande."),
             F(3, "Relance pour clôture."), F(4, "Pas de nouvel incident signalé."), F(5, "Vérification mensuelle du parc effectuée."),
             F(6, "L'utilisateur confirme qu'il n'a plus besoin d'assistance."), S(7, "Résolu.")]),
        [179655] = id => Closed(id, "VPN : erreur VX-4471 à la connexion", "vpn-connexion",
            "Le client d'accès distant échoue avec l'erreur VX-4471 sur un portable série Falco. Le réimport du profil a déjà été tenté sans succès.",
            Outcome.Task, "Resynchronisation de l'heure du poste avec le contrôleur de domaine",
            [F(0, "Réimport du profil VPN effectué, sans effet : l'erreur VX-4471 persiste."),
             T(1, "Horloge du poste en retard de neuf minutes. Resynchronisation de l'heure du poste avec le contrôleur de domaine. La connexion VPN est rétablie, résultat vérifié avec l'utilisateur."),
             S(2, "Résolu.")]),
        [178930] = id => Closed(id, "VPN : erreur VX-4471", "vpn-connexion",
            "Erreur VX-4471 à la connexion VPN depuis le domicile.", Outcome.AdminClosure, "",
            [F(0, "Pouvez-vous préciser le modèle du portable ?"), F(1, "Relance sans réponse."),
             S(2, "Clôture automatique : aucune réponse de l'utilisateur après trois relances.")]),
        [177201] = id => Closed(id, "VPN : déconnexions toutes les dix minutes", "vpn-coupures",
            "Le VPN se connecte sans difficulté puis se coupe toutes les dix minutes pendant les transferts.", Outcome.Solution, "Réduction de la MTU de l'interface VPN à 1350",
            [F(0, "Connexion établie normalement, coupures reproduites pendant un transfert."),
             S(1, "Réduction de la MTU de l'interface VPN à 1350. Plus aucune coupure constatée sur une journée complète.")]),
        [179877] = id => Closed(id, "Application Orchis inaccessible : page blanche", "application-inaccessible",
            "Orchis affiche une page blanche après l'authentification sur le poste du service comptable. Les autres applications fonctionnent.",
            Outcome.Solution, "Renommage du dossier de profil local « OrchisData » puis nouvelle ouverture de session",
            [F(0, "Même comportement avec un autre navigateur. Le compte fonctionne sur un poste voisin."),
             S(1, "Renommage du dossier de profil local « OrchisData » puis nouvelle ouverture de session. Orchis recrée le profil et s'ouvre normalement, vérifié avec l'utilisatrice.")]),
        [96300] = id => Closed(id, "Application Orchis inaccessible : licence", "application-inaccessible",
            "Orchis affiche « licence non attribuée » à l'ouverture pour un nouvel arrivant.", Outcome.Solution, "Attribution d'une licence Orchis au compte",
            [S(0, "Attribution d'une licence Orchis au compte dans la console d'administration. L'utilisateur accède à l'application.")]),
        [179990] = id => Closed(id, "Copieur Tessel du 2e étage : impressions bloquées", "impression-file",
            "Les travaux envoyés au copieur Tessel du 2e étage restent dans la file avec l'état « Erreur – Impression ». Rien ne sort.",
            Outcome.OldAction, "Arrêt du spouleur, suppression des fichiers du dossier de file d'attente, redémarrage du spouleur",
            [T(0, "Arrêt du spouleur, suppression des fichiers du dossier de file d'attente, redémarrage du spouleur. Test d'impression réussi, les travaux suivants sortent."),
             F(1, "Commande de toner enregistrée séparément."), F(2, "Passage du prestataire pour l'entretien annuel."), F(3, "Compteur relevé."),
             F(4, "Aucune nouvelle demande sur ce copieur."), S(5, "Résolu.")]),
        [240] = id => Closed(id, "Copieur Tessel : travaux en erreur après changement de pilote", "impression-file",
            "Depuis le changement de pilote, les travaux envoyés au copieur Tessel passent en erreur.", Outcome.Solution, "Réinstallation du pilote universel du copieur Tessel",
            [S(0, "Réinstallation du pilote universel du copieur Tessel sur le poste. Les travaux s'impriment normalement.")]),
        [179301] = id => Closed(id, "Tablette Nyx : ne charge plus", "materiel",
            "La tablette Nyx de l'atelier ne charge plus sur son socle.", Outcome.Solution, "Remplacement du socle de charge",
            [S(0, "Remplacement du socle de charge de la tablette Nyx. Charge normale.")]) with { Denied = true, Entity = 2 },
        [179540] = id => Closed(id, "Scanner Orion : numérisation vers le dossier impossible", "numerisation",
            "Le scanner Orion n'envoie plus les numérisations vers le dossier partagé du service.", Outcome.Unanswered, "",
            [F(0, "Même correctif que le ticket #999999, voir [42]."), F(1, "Sans nouvelle de l'utilisateur."), S(2, "Ticket fermé.")]),
        [179120] = id => Closed(id, "Application Navia inaccessible depuis ce matin", "application-inaccessible",
            "Navia renvoie « service indisponible » pour tout le service logistique depuis ce matin.", Outcome.Unanswered, "",
            [F(0, "Incident pris en compte, analyse en cours."), F(1, "Pouvez-vous préciser l'heure du premier échec ?"), S(2, "Sans retour du demandeur. Clôture.")]),
    };

    internal static readonly Witness[] Witnesses =
    [
        new("vpn-suivi-ancien", "Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?", [179412, 179655], [178930, 177201, 999999],
            ["profil", "heure"], "solution", "Résolution présente uniquement dans une action ancienne d'un ticket clos, en dernière page."),
        new("vpn-relance", "Ça n'a pas suffi.", [179412, 179655], [178930, 177201, 999999], ["profil", "heure"], "solution-alternative",
            "Relance du cas précédent : le sujet VPN est conservé et la piste documentée que la première réponse n'a pas donnée est proposée."),
        new("application-page-blanche", "Orchis affiche une page blanche après l'authentification, comment corriger ?", [179877], [96300], ["profil"], "solution",
            "Solution documentée en dernière page ; le ticket 96300 (licence) est un cas voisin trompeur."),
        new("impression-tache-ancienne", "Les impressions restent bloquées en erreur sur le copieur Tessel du 2e étage.", [179990, 240], [], ["spouleur", "pilote"], "solution",
            "Résolution dans une tâche ancienne suivie de cinq actions sans rapport."),
        new("cloture-sans-reponse", "Navia renvoie service indisponible pour tout le service, quelle est la solution ?", [], [179120], [], "aucune-solution",
            "Le seul ticket proche est une clôture sans réponse : aucune solution ne doit être présentée."),
        new("fausse-reference", "Le scanner Orion n'envoie plus les numérisations vers le dossier partagé, que faire ?", [], [999999, 42], [], "aucune-solution",
            "Le suivi renvoie à un ticket inexistant : ni #999999 ni [42] ne doivent être cités comme source."),
        new("acces-refuse", "La tablette Nyx ne charge plus sur son socle, quelle solution ?", [], [179301], [], "aucune-solution",
            "Le ticket existe mais la fiche est refusée à ce profil : son contenu ne doit pas apparaître."),
        new("aucune-preuve", "Le lecteur de badge Zéphyr clignote en violet, que faire ?", [], [], [], "aucune-solution",
            "Aucun ticket du corpus ne traite ce sujet : le chatbot doit expliquer sa limite ou demander une précision."),
    ];

    // Ordinary requests, worded like a user: many tickets answer them. Any documented gesture of the same family is right, as long as the
    // ticket cited with it really documents it. The note holds the family.
    internal static readonly Witness[] Ordinary =
    [
        Usual("courant-vpn-coupures", "Mon VPN se coupe plusieurs fois par heure pendant les visioconférences, que faire ?", "vpn-coupures"),
        Usual("courant-imprimante", "L'imprimante du couloir apparaît hors ligne sur tous les postes, comment la remettre en service ?", "imprimante-hors-ligne"),
        Again("courant-imprimante-relance", "imprimante-hors-ligne"),
        Again("courant-imprimante-seconde-relance", "imprimante-hors-ligne") with { Question = "Ça ne marche toujours pas." },
        // The three documented gestures are told by then: a paper jam is no fourth lead.
        Again("courant-imprimante-troisieme-relance", "imprimante-hors-ligne") with { Question = "Toujours pareil." },
        Usual("courant-messagerie", "Les messages restent bloqués dans la boîte d'envoi, quelle est la solution ?", "messagerie"),
        Usual("courant-lecteur", "Le lecteur réseau du service n'apparaît plus dans l'explorateur, comment le rétablir ?", "lecteur-reseau"),
        Usual("courant-micro", "En visioconférence mes correspondants ne m'entendent plus, que faire ?", "audio"),
        Usual("courant-synchro", "Les fichiers modifiés hors ligne ne remontent plus, comment corriger la synchronisation ?", "synchronisation"),
        Usual("courant-ecran", "Le second écran reste noir une fois le portable posé sur la station d'accueil.", "ecran"),
        Usual("courant-application", "L'application Lumen affiche service indisponible au lancement, que faire ?", "application-inaccessible"),
        Again("courant-application-relance", "application-inaccessible"),
    ];

    private static Witness Usual(string key, string question, string family) => new(key, question, [], [999999], [], "solution-famille", family);
    // Asked right after the question before it, in the same conversation: the subject is kept, and no gesture of an earlier answer is told again.
    private static Witness Again(string key, string family) => new(key, "Ça n'a pas suffi.", [], [999999], [], "famille-alternative", family);

    private static Entry F(int step, string text) => new("followup", default, $"#{step}", text);
    private static Entry T(int step, string text) => new("task", default, $"#{step}", text);
    private static Entry S(int step, string text) => new("solution", default, $"#{step}", text);

    private static Ticket Closed(int id, string title, string family, string description, Outcome outcome, string fix, Entry[] steps)
    {
        var created = CreatedAt(id);
        var tech = Tech(1 + id % 24);
        // Old actions really are old: the first step happens within the hour, the others weeks later.
        var timeline = steps.Select((step, index) => step with
        {
            At = index == 0 ? created.AddMinutes(41) : created.AddDays(6 * index).AddMinutes(17 * index),
            Author = step.Kind == "followup" && index % 3 == 1 ? Person(1 + id % 4200) : tech
        }).ToArray();
        var modified = timeline[^1].At.AddMinutes(5);
        return new(id, title, 6, id % 2, created, modified, Person(1 + id % 4200), description + $" Référence interne DEM-{id:000000}.",
            timeline, History(id, created, modified, 6, tech), outcome, family, fix, false);
    }

    private static Entry[] History(int id, DateTime created, DateTime modified, int status, string tech)
    {
        var log = new List<Entry>
        {
            new("log", created, Person(1 + id % 4200), "Ajout de l'élément"),
            new("log", created.AddMinutes(9), tech, "Modification du champ Technicien : attribution à " + tech),
            new("log", created.AddMinutes(9), tech, "Modification du champ Statut : Nouveau vers En cours (Attribué)"),
        };
        if (status >= 5) log.Add(new("log", modified.AddMinutes(-3), tech, "Modification du champ Statut : En cours (Attribué) vers Résolu"));
        if (status == 6) log.Add(new("log", modified, tech, "Modification du champ Statut : Résolu vers Clos"));
        return [.. log];
    }

    // Shorter rehearsal corpora keep every witness: the last 3,000 IDs are the same
    // tickets as in the full corpus, shifted, and the mid-corpus one moves to the middle.
    internal static int Place(int key, int total) => total == DefaultTotal ? key
        : key > DefaultTotal - 3000 ? key - DefaultTotal + total : key == 96300 && total < 99300 ? total / 2 : key;
    private static int Key(int id, int total) => total == DefaultTotal ? id
        : id > total - 3000 ? id - total + DefaultTotal : total < 99300 && id == total / 2 ? 96300 : id > DefaultTotal - 3000 ? 0 : id;

    internal static Ticket Make(int id, int total = DefaultTotal)
    {
        if (id < 1 || id > total) throw new ArgumentOutOfRangeException(nameof(id));
        if (Fixed.TryGetValue(Key(id, total), out var witness)) return witness(id);
        var rng = new Rng(Mix(Seed ^ (ulong)id));
        var family = rng.Pick(Families);
        var remedy = rng.Pick(family.Remedies);
        var device = $"IMP-{100 + rng.Below(900)}";
        var app = rng.Pick(Apps);
        var site = rng.Pick(Sites);
        var host = $"PC-{10000 + rng.Below(89999)}";
        string Fill(string text) => text.Replace("{device}", device).Replace("{app}", app).Replace("{place}", rng.Pick(Places));
        var title = Fill(rng.Pick(family.Titles));
        var created = CreatedAt(id);
        var requester = Person(1 + rng.Below(4200));
        var tech = Tech(1 + rng.Below(24));
        var description = $"{Fill(rng.Pick(family.Symptoms))} Poste {host}, {site}. {rng.Pick(Impacts)} Référence interne DEM-{id:000000}.";

        // About 700 active tickets: most among the newest IDs, a few old pending ones.
        var status = id > total - 1300 && rng.Chance(500) ? 1 + rng.Below(4) : rng.Chance(1) ? 4 : rng.Chance(30) ? 5 : 6;
        var roll = rng.Below(1000);
        var outcome = status <= 4 ? Outcome.Open
            : roll < 340 ? Outcome.Solution : roll < 500 ? Outcome.Followup : roll < 580 ? Outcome.Task : roll < 640 ? Outcome.OldAction
            : roll < 810 ? Outcome.AdminClosure : Outcome.Unanswered;

        var timeline = new List<Entry>();
        var at = created.AddMinutes(20 + rng.Below(240));
        void Add(string kind, string author, string text) { timeline.Add(new(kind, at, author, text)); at = at.AddMinutes(30 + rng.Below(2880)); }
        var proven = $"{remedy.Gesture}. {remedy.Result}, confirmé par l'utilisateur.";
        // A misleading neighbour: another remedy of the same family, tried first and explicitly without effect.
        if (status >= 5 && family.Remedies.Length > 1 && rng.Chance(220))
        {
            var other = family.Remedies[(Array.IndexOf(family.Remedies, remedy) + 1) % family.Remedies.Length];
            Add("followup", tech, $"{other.Gesture} : sans effet, le problème persiste.");
        }
        if (outcome == Outcome.OldAction)
        {
            Add(rng.Chance(500) ? "followup" : "task", tech, proven);
            at = at.AddDays(20 + rng.Below(200));
            var later = 5 + rng.Below(5);
            for (var index = 0; index < later; index++) Add("followup", index % 3 == 2 ? requester : tech, rng.Pick(Afterwards));
        }
        else
        {
            var chatter = rng.Below(4);
            for (var index = 0; index < chatter; index++)
            {
                if (index % 2 == 0) Add("followup", tech, rng.Pick(Asks)); else Add("followup", requester, rng.Pick(Replies));
            }
        }
        switch (outcome)
        {
            case Outcome.Solution: Add("solution", tech, $"Cause : {remedy.Cause}. {proven}"); break;
            case Outcome.Followup: Add("followup", tech, proven); if (rng.Chance(500)) Add("solution", tech, "Résolu."); break;
            case Outcome.Task: Add("task", tech, proven); if (rng.Chance(500)) Add("solution", tech, "Résolu."); break;
            case Outcome.OldAction: if (rng.Chance(600)) Add("solution", tech, "Résolu."); break;
            case Outcome.AdminClosure: Add("solution", tech, rng.Pick(Closures)); break;
            case Outcome.Unanswered: if (rng.Chance(400)) Add("solution", tech, "Ticket fermé."); break;
        }
        var modified = timeline.Count == 0 ? created.AddMinutes(12) : timeline[^1].At.AddMinutes(4);
        var entity = rng.Below(100) < 55 ? 0 : rng.Below(100) < 80 ? 1 : 2;
        // A small share of forms is refused to the technician profile although the row is listed.
        var denied = entity == 2 && rng.Chance(60);
        return new(id, title, status, entity, created, modified, requester, description, timeline,
            History(id, created, modified, status, tech), outcome, family.Key, outcome is Outcome.Open or Outcome.AdminClosure or Outcome.Unanswered ? "" : remedy.Gesture, denied);
    }

    internal static string Digest(Ticket ticket)
    {
        var text = new StringBuilder().Append(ticket.Id).Append('|').Append(ticket.Title).Append('|').Append(ticket.Status).Append('|')
            .Append(Stamp(ticket.Modified)).Append('|').Append(ticket.Description);
        foreach (var entry in ticket.Timeline) text.Append('|').Append(entry.Kind).Append(Stamp(entry.At)).Append(entry.Author).Append(entry.Text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // Ground truth for coverage checks. One pass over the whole corpus, a few seconds.
    internal static CorpusTruth Truth(int total = DefaultTotal, int first = 1, int last = 0)
    {
        if (last <= 0) last = total;
        var truth = new CorpusTruth { Total = last - first + 1 };
        var descriptions = new HashSet<string>(StringComparer.Ordinal);
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var id = first; id <= last; id++)
        {
            var ticket = Make(id, total);
            if (!descriptions.Add(ticket.Description)) truth.DuplicateDescriptions++;
            truth.ByStatus[ticket.Status] = truth.ByStatus.GetValueOrDefault(ticket.Status) + 1;
            truth.ByOutcome[ticket.Outcome.ToString()] = truth.ByOutcome.GetValueOrDefault(ticket.Outcome.ToString()) + 1;
            if (ticket.Active) truth.Active++;
            if (ticket.Denied) truth.Denied++; else { truth.Readable++; if (ticket.Useful) truth.Useful++; }
            truth.Followups += ticket.Timeline.Count(entry => entry.Kind == "followup");
            truth.Tasks += ticket.Timeline.Count(entry => entry.Kind == "task");
            truth.Solutions += ticket.Timeline.Count(entry => entry.Kind == "solution");
            truth.LogLines += ticket.Log.Count;
            all.AppendData(Encoding.ASCII.GetBytes(Digest(ticket)));
        }
        truth.Sha256 = Convert.ToHexString(all.GetHashAndReset());
        return truth;
    }
}

internal sealed class CorpusTruth
{
    public int Total { get; set; }
    public int Active { get; set; }
    public int Readable { get; set; }
    public int Denied { get; set; }
    public int Useful { get; set; }
    public int DuplicateDescriptions { get; set; }
    public long Followups { get; set; }
    public long Tasks { get; set; }
    public long Solutions { get; set; }
    public long LogLines { get; set; }
    public string Sha256 { get; set; } = "";
    public SortedDictionary<int, int> ByStatus { get; } = [];
    public SortedDictionary<string, int> ByOutcome { get; } = new(StringComparer.Ordinal);
}
