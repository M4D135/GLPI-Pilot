using GlpiPilot.Runtime;

/// <summary>What a first message is taken for: a question of the assistant, with the ticket whose problem it settles or that it tells (=), or a question of the way of GLPI.
/// Each line says what is expected, the ticket that the page holds, then the message. ⏎ is a new line, ⸱ a narrow space.</summary>
internal static class AssistantReadingTable
{
    private const string Lines = """
        # aide sur un ticket nommé
        4512 | - | Comment résoudre le ticket 4512 ?
        4512 | - | comment resoudre le ticket 4512
        4512 | - | COMMENT RESOUDRE LE TICKET 4512 ?
        4512 | - | Comment résoudre la demande 4512 ?
        4512 | 99 | Comment résoudre la demande 4512 ?
        4512 | 99 | Que faire pour la fiche 4512 ?
        4512 | - | Comment résoudre le ticket numéro 4512 ?
        4512 | 99 | Comment résoudre le ticket numéro 4512 ?
        4512 | 99 | Comment résoudre le ticket numero 4512
        4512 | 99 | Comment résoudre le ticket n°4512 ?
        4512 | 99 | Comment résoudre le ticket n° 4512 ?
        4512 | 99 | Que faire pour l'incident n4512
        4512 | 99 | Aide moi sur le ticket 4512 stp
        4512 | 99 | aidez-moi pour #4512
        4512 | 99 | besoin d'aide sur le 4512
        4512 | 99 | Comment je règle le 4512 ?
        4512 | - | Je fais quoi pour le ticket 4512 ?
        4512 | - | Je n'arrive pas à résoudre le ticket 4512
        4512 | - | Je bloque sur le ticket 4512
        4512 | - | Je suis coincé sur le ticket 4512, une idée ?
        4512 | - | T'as une solution pour le ticket 4512 ?
        4512 | - | Tu peux m'aider sur le ticket 4512 ?
        4512 | - | Qu'est-ce que tu proposes pour le ticket 4512 ?
        4512 | - | Comment dépanner le ticket 4512, l'imprimante du quai ?
        4512 | - | How do I fix ticket 4512?
        4512 | - | Help me with ticket 4512
        4512 | - | Trouve une solution au ticket 4512
        4512 | - | Cherche des cas similaires au ticket 4512
        4512 | - | Ticket 4512, par où commencer ?
        4512 | - | urgent !! ticket 4512 comment on fait ???
        # un problème raconté avec le numéro de son ticket
        4512 | - | Ticket 4512 : l'imprimante ne marche plus
        4512 | - | Ticket 4512 : le VPN ne fonctionne plus
        4512 | - | Ticket 4512 : imprimante en panne
        4512 | - | Ticket 4512 : clavier bloqué
        4512 | - | Ticket 4512 : plus d'Internet
        4512 | - | Ticket 4512 : Outlook plante
        4512 | - | Ticket 4512 : PC très lent
        4512 | - | Ticket 4512 : écran noir
        4512 | - | Ticket 4512 : pas de réseau
        4512 | - | Ticket 4512 : quelques postes n'accèdent plus au partage
        4512 | - | Ticket 4512 : quand je branche l'écran, rien ne s'affiche
        4512 | - | Ticket 4512 : quand j'ouvre Excel, message d'erreur mémoire
        4512 | - | Ticket 4512 : l'utilisatrice n'arrive plus à ouvrir sa session Windows
        4512 | - | #4512 : badge refusé au portillon
        4512 | 99 | Demande 4512 : l'imprimante du quai est muette
        4512 | 99 | Fiche 4512 : l'imprimante du quai est muette
        4512 | - | Demande 4512 : l'imprimante du quai est muette
        4512 | - | TICKET 4512 : IMPRIMANTE DU QUAI MUETTE
        4512 | - | Ticket 4512 - souris sans fil qui saute
        4512 | - | Ticket 4512, 2 imprimantes en panne au quai
        4512 | - | Ticket 4512 : poste #17 bloqué au démarrage Windows
        4512 | - | Écran noir au démarrage du portable, ticket 4512
        4512 | 99 | Écran noir au démarrage du portable (demande 4512)
        4512 | - | Ticket 4512 : imprimante Kyocera, bourrage papier permanent. Merci
        4512 | - | Ticket 4512 : le téléphone 01 23 45 67 89 ne sonne plus
        4512 | - | Ticket 4512 : impossible de se connecter à Teams
        4512 | - | Ticket 4512 : le dossier partagé Compta est inaccessible
        4512 | - | Ticket 4512 : Outlook demande sans cesse le mot de passe
        4512 | - | Ticket 4512 : printer in warehouse prints blank pages
        # ordres et listes, avec un numéro
        glpi | - | Ticket 4512 : ferme le ticket, le problème est réglé depuis hier
        glpi | - | Ticket 4512 : ajoute la solution, câble du quai remplacé
        glpi | - | Ticket 4512 : ajoute une note, câble du quai remplacé
        glpi | - | Ticket 4512 : affecte-le à Paul Durand
        glpi | - | Ticket 4512 : assigne à Paul Durand
        glpi | - | Ticket 4512 : mets-le en attente, j'attends le fournisseur Dell
        glpi | - | Ticket 4512 : relance le demandeur par courriel
        glpi | - | Ticket 4512 : réponds au demandeur que la pièce est commandée
        glpi | - | Ticket 4512 : transfère au niveau 2 réseau
        =4512 | - | Ticket 4512 : affiche l'historique complet des échanges
        glpi | - | Ticket 4512 : liste les suivis
        glpi | - | Ticket 4512 : donne-moi le téléphone du demandeur
        =4512 | - | Ticket 4512 : résume les échanges avec le fournisseur
        glpi | - | Ticket 4512 : clôture avec la mention câble remplacé
        glpi | - | Ticket 4512 : escalade au support Kyocera
        glpi | - | Ticket 4512 : planifie une intervention mardi matin
        glpi | - | Ticket 4512 : programme une intervention sur site jeudi
        glpi | - | Ticket 4512 : note que le toner est commandé
        glpi | - | Ticket 4512 : préviens Mme Martin du retard de livraison
        glpi | - | Ticket 4512 : c'est réglé, l'imprimante du quai remarche, merci
        glpi | - | Rappelle Mme Martin demain, ticket 4512
        glpi | - | Envoie un mail au demandeur, ticket 4512
        glpi | - | Ticket 4512 : fusionne avec le doublon Kyocera
        glpi | 99 | Ferme le ticket 4512
        glpi | 99 | Résous le ticket 4512
        glpi | 99 | Mets le ticket 4512 en attente
        glpi | 99 | Affecte le ticket 4512 à Paul
        glpi | 99 | Peux-tu clôturer le ticket 4512 ?
        glpi | - | Aide-moi à fermer le ticket 4512
        =4512 | - | Aide-moi à résumer le ticket 4512
        glpi | - | Comment faire pour clôturer le ticket 4512 ?
        glpi | - | Comment faire pour affecter le ticket 4512 à un autre groupe ?
        =4512 | - | Résume le ticket 4512, je dois faire un point avec le client
        =4512 | - | Où en est le ticket 4512 ? Je dois faire un retour au client.
        glpi | - | Je voudrais faire un suivi sur le ticket 4512
        glpi | - | Peux-tu faire un suivi sur le ticket 4512 : pièce reçue
        glpi | - | Merci pour ton aide sur le ticket 4512
        glpi | - | Merci de votre aide pour le ticket 4512, tout est réglé
        glpi | - | Quelle est la note de l'enquête de satisfaction du ticket 4512 ?
        =4512 | - | Quel est le diagnostic du ticket 4512 ?
        glpi | - | Liste les tickets liés au ticket 4512
        glpi | 99 | Qui s'occupe du ticket 4512 ?
        glpi | 99 | Quand a été ouvert le ticket 4512 ?
        # un nombre qui n’est pas un ticket
        aide | - | Que faire sur le copieur Canon qui affiche #801 ?
        aide | - | Code d'erreur affiché sur le copieur : #1003
        aide | - | Comment corriger l'erreur Excel #1004 ?
        aide | - | Que faire avec l'imprimante #3 du couloir ?
        aide | - | Que faire si le dossier 2023 a disparu du serveur ?
        aide | - | Comment corriger les droits du dossier 2024 sur le serveur ?
        aide | - | J'ai besoin d'aide pour ouvrir le dossier 2024
        aide | - | Comment récupérer le dossier 2019 effacé ?
        aide | - | Le dossier 2024 du serveur est vide, que faire ?
        aide | - | Je n'arrive plus à ouvrir le dossier 2024
        aide | - | Comment réparer une imprimante tickets 80 mm ?
        aide | - | L'imprimante à tickets 80 mm n'imprime plus
        aide | - | Que faire avec la commande #12345 bloquée dans SAP ?
        aide | - | Le ticket de caisse ne s'imprime plus, que faire ?
        aide | - | Ma carte ticket restaurant ne passe plus
        aide | - | Comment imprimer les tickets restaurant ?
        aide | - | Le téléphone 01 23 45 67 89 ne sonne plus, que faire ?
        aide | - | PC n° 4512 : écran noir au démarrage
        aide | - | Poste 4512 : écran noir au démarrage
        aide | - | Le poste PC-4512 ne démarre plus
        aide | - | N° de série 5CG1234XYZ, écran noir
        aide | - | Inventaire 4512 : portable qui chauffe
        aide | - | erreur 4512 dans Sage, que faire ?
        aide | - | Erreur #4512 dans Sage, que faire ?
        aide | - | Excel affiche #REF! et #N/A, que faire ?
        aide | - | Que faire quand Excel affiche ##### dans la colonne 12 ?
        aide | - | La salle #12 n'a plus de vidéoprojecteur, que faire ?
        aide | - | Badge #4512 refusé au portillon, comment faire ?
        aide | - | L'erreur #1045 revient à chaque connexion, que faire ?
        aide | - | Comment faire un transfert d'appel *21*0612345678# ?
        # problèmes sans numéro
        aide | - | Mon imprimante marche plus
        aide | - | limprimante marche pu
        aide | - | jarrive pas a me connecté au vpn
        aide | - | OUTLOOK NE S'OUVRE PLUS DEPUIS CE MATIN
        aide | - | slt mon pc rame grv depuis hier c abusé
        aide | - | Bonjour, je n'ai plus accès au dossier partagé de la compta. Merci d'avance. Cordialement, Julie Martin 01 23 45 67 89
        aide | - | wifi ko salle reunion
        aide | - | mdp expiré
        aide | - | J'ai oublié mon mot de passe
        aide | - | My laptop won't start this morning
        aide | - | The printer on the second floor is offline
        aide | - | Je n'arrive pas à imprimer en recto verso
        aide | - | Comment ajouter une imprimante réseau ?
        aide | - | Changer la batterie d'un Latitude 5420
        aide | - | URGENT la direction n'a plus de réseau !!!
        aide | - | Le badge du gardien est refusé au portillon
        aide | - | L'erreur 0x80070035 s'affiche quand j'ouvre le lecteur S:
        aide | - | Mettre une adresse IP fixe sur une imprimante
        aide | - | Créer un compte pour un nouvel arrivant
        aide | - | J'ai deux écrans et un seul s'allume
        99 | 99 | ça marche toujours pas
        99 | 99 | et si je change le câble ?
        glpi | 99 | Liste les tickets ouverts
        glpi | 99 | Combien de tickets en attente ?
        glpi | 99 | Ouvre un ticket pour Julie
        glpi | 99 | Mes tickets
        =99 | 99 | Résume-le
        glpi | 99 | Quel est son statut ?
        glpi | 99 | Ferme-le
        glpi | 99 | Ferme le
        glpi | 99 | Mets-le en attente
        glpi | 99 | Affecte-le à Paul
        glpi | 99 | Ajoute un suivi
        glpi | 99 | Ajoute une note : pièce commandée
        glpi | 99 | Résous-le
        glpi | 99 | Clôture
        =99 | 99 | Donne-moi l'historique
        # les pannes les plus courantes, avec le numéro de leur ticket
        4512 | - | Ticket 4512 : PC en panne
        4512 | - | Ticket 4512 : plus de réseau
        4512 | - | Ticket 4512 : pas d'Internet
        4512 | - | Ticket 4512 : le VPN ne se connecte plus
        4512 | - | Ticket 4512 : mot de passe oublié
        4512 | - | Ticket 4512 : mot de passe expiré
        4512 | - | Ticket 4512 : compte verrouillé
        4512 | - | Ticket 4512 : compte bloqué
        4512 | - | Ticket 4512 : Outlook ne s'ouvre plus
        4512 | - | Ticket 4512 : Excel plante
        4512 | - | Ticket 4512 : Teams ne marche plus
        4512 | - | Ticket 4512 : souris HS
        4512 | - | Ticket 4512 : clavier HS
        4512 | - | Ticket 4512 : écran HS
        4512 | - | Ticket 4512 : PC lent
        4512 | - | Ticket 4512 : ordinateur bloqué
        4512 | - | Ticket 4512 : imprimante bloquée
        4512 | - | Ticket 4512 : bourrage papier
        4512 | - | Ticket 4512 : le wifi ne marche pas
        4512 | - | Ticket 4512 : wifi coupé
        4512 | - | Ticket 4512 : téléphone en panne
        4512 | - | Ticket 4512 : téléphone HS
        4512 | - | Ticket 4512 : scanner en panne
        4512 | - | Ticket 4512 : session bloquée
        4512 | - | Ticket 4512 : écran cassé
        4512 | - | Ticket 4512 : badge refusé
        4512 | - | Ticket 4512 : badge perdu
        4512 | - | Ticket 4512 : accès refusé
        4512 | - | Ticket 4512 : partage inaccessible
        4512 | - | Ticket 4512 : SAP en erreur
        4512 | - | Ticket 4512 : Sage ne s'ouvre plus
        4512 | - | Ticket 4512 : batterie HS
        4512 | - | Ticket 4512 : casque HS
        4512 | - | Ticket 4512 : la webcam ne fonctionne pas
        4512 | - | Ticket 4512 : le PC ne démarre plus
        4512 | - | Ticket 4512 : l'imprimante n'imprime plus
        4512 | - | Ticket 4512 : le téléphone ne sonne plus
        4512 | - | Ticket 4512 : la souris ne marche plus
        4512 | - | Ticket 4512 : le lecteur réseau a disparu
        4512 | - | Ticket 4512 : l'écran clignote
        4512 | - | Ticket 4512 : le site est inaccessible
        4512 | - | Ticket 4512 : la douchette ne lit plus
        4512 | - | Ticket 4512 : impossible d'imprimer
        4512 | - | Ticket 4512 : impossible de se connecter
        # le numéro écrit autrement
        4512 | 99 | Le ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | Pour le ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | Sur le ticket 4512, l'imprimante du quai est muette
        4512 | 99 | Bonjour, ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | Bonjour,⏎Ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | Urgent ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | J'ai le ticket 4512 : l'imprimante du quai est muette
        4512 | 99 | Ticket n° 4 512 : l'imprimante du quai est muette
        4512 | 99 | Ticket GLPI #4512 : l'imprimante du quai est muette
        4512 | 99 | Ticket 4512 / l'imprimante du quai est muette
        4512 | 99 | Ticket 4512⏎l'imprimante du quai est muette
        4512 | 99 | Ticket 4512 l'imprimante du quai est muette
        4512 | 99 | L'imprimante du quai est muette. Ticket 4512
        4512 | 99 | L'imprimante du quai est muette : ticket 4512, merci
        4512 | 99 | L'imprimante du quai est muette (ticket 4512), merci d'avance
        4512 | 99 | Dans le ticket 4512, l'imprimante du quai est muette
        4512 | 99 | Comment résoudre le ticket 4 512 ?
        4512 | 99 | Aide-moi sur le #4 512
        4512 | 99 | Comment résoudre le ticket 4⸱512 ?
        4512 | 99 | Comment résoudre le ticket 4.512 ?
        4512 | 99 | Comment résoudre l'intervention 4512 ?
        4512 | 99 | Comment résoudre le ticket 4512, 3 postes sont touchés ?
        12345 | 99 | Que faire pour le ticket n° 12 345 ?
        # un nombre qui en désigne peut-être un autre : le ticket de la page n’est jamais lu à sa place
        aide | 99 | 4512 : l'imprimante du quai est muette
        aide | 99 | INC 4512 : l'imprimante du quai est muette
        aide | 99 | GLPI 4512 : l'imprimante du quai est muette
        aide | 99 | ticket : 4512 l'imprimante du quai est muette
        aide | 99 | Ticket id 4512 : l'imprimante du quai est muette
        aide | 99 | L'imprimante du quai est muette (4512)
        glpi | 99 | Et le 4513 ?
        glpi | 99 | Et pour le ticket 4513 ?
        glpi | 99 | Idem ticket 4513
        glpi | 99 | Que faire ? Pas le ticket 4512, l'autre
        glpi | 99 | Le ticket 4512 ressemble au ticket 4300, que faire ?
        =4512 | 99 | Comment a été réglé le ticket 4512 ?
        =4512 | 99 | Comment a-t-on réglé le ticket 4512 ?
        =4512 | 99 | Quelle solution a été appliquée au ticket 4512 ?
        =4512 | 99 | Le ticket 4512 a déjà été réglé, comment ?
        glpi | 99 | Que faire des tickets en attente ?
        glpi | 99 | Comment faire pour voir les tickets ouverts ?
        glpi | 99 | On peut faire un export du ticket 4512 ?
        glpi | 99 | Combien de temps on a mis à faire le ticket 4512 ?
        glpi | 99 | Une idée de l'état du ticket 4512 ?
        glpi | 99 | Qui peut m'aider sur le ticket 4512 ?
        # des ordres courts, sans ticket à l’écran
        glpi | - | Ferme-le
        glpi | - | Mets-le en attente
        glpi | - | Résume-le
        glpi | - | Quel est son statut ?
        glpi | - | Ajoute une note : pièce commandée
        glpi | - | Affecte-le à Paul
        # des courriels de GLPI collés
        4512 | 99 | [GLPI #0004512] Nouveau ticket Imprimante du quai muette
        4512 | 99 | TR: [GLPI #0004512] Nouveau ticket Imprimante du quai muette
        4512 | 99 | RE : [GLPI #0004512] Nouveau suivi Imprimante du quai muette
        4512 | 99 | Objet : [GLPI #0004512] Nouveau ticket Imprimante du quai muette⏎L'imprimante du quai n'imprime plus les étiquettes.
        4512 | 99 | De : GLPI <glpi@exemple.test>⏎Envoyé : lundi 3 mars 2026 08:12⏎À : Support <support@exemple.test>⏎Objet : [GLPI #0004512] Nouveau ticket Imprimante du quai muette⏎⏎Titre : Imprimante du quai muette⏎Demandeurs : Julie Martin⏎Description : L'imprimante du quai n'imprime plus les étiquettes.
        4512 | 99 | From: GLPI <glpi@exemple.test>⏎Sent: Monday⏎To: Support⏎Subject: [GLPI #0004512] New ticket Printer jam in warehouse⏎⏎The warehouse printer is jammed.
        4512 | 99 | Bonjour, peux-tu regarder ?⏎[GLPI #0004512] Nouveau ticket Imprimante du quai muette
        4512 | 99 | [GLPI #0004512] Nouveau suivi Imprimante du quai muette⏎⏎Même souci que le ticket 4300.
        4512 | 99 | [GLPI #0004512] Nouveau ticket Imprimante du quai muette⏎⏎Poste #17 concerné, étiquettes blanches.
        4512 | 99 | [GLPI #0004512] Nouveau ticket Imprimante du quai muette⏎⏎Suite à notre échange téléphonique, l'imprimante du quai n'imprime plus.
        4512 | 99 | [SUPPORT-IT #0004512] Imprimante du quai muette
        """;

    internal static int Check()
    {
        List<string> wrong = [];
        var count = 0;
        foreach (var line in (Lines + '\n' + TicketAskedTable.Lines).Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var parts = line.Split(" | ", 3);
            var question = parts[2].Replace('⏎', '\n').Replace('⸱', '\u202f');
            var held = parts[1] == "-" ? "" : parts[1];
            var told = PilotApplication.TicketToTell(question, held);
            var (served, ticket) = PilotApplication.AssistantReads(question, held);
            var seen = told.Length > 0 ? "=" + told : !served ? "glpi" : ticket.Length > 0 ? ticket : "aide";
            if (parts[0] == "-" ? told.Length > 0 : seen != parts[0]) wrong.Add($"attendu {parts[0]}, lu {seen}, ticket tenu {parts[1]} : {parts[2]}");
            count++;
        }
        return wrong.Count == 0 ? count : throw new InvalidOperationException($"{wrong.Count} message(s) sur {count} mal compris :\n" + string.Join('\n', wrong));
    }
}
