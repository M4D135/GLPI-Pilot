using GlpiPilot.Assistant;

/// <summary>What people write when somebody may have got in, and the breakdowns of every day that use the same words. « SILENCE » marks a danger that the words alone do
/// not tell apart from a breakdown: no alert is raised, and the general sheet answers.</summary>
internal static class Breaches
{
    private const string Chosen = """
        NORMAL | Quand j'entre mon mot de passe, un message d'erreur s'affiche
        NORMAL | J'ai saisi mon mot de passe et le site affiche une erreur
        NORMAL | J'ai tapé mon mot de passe mais le site me dit identifiants incorrects
        NORMAL | Un message étrange s'affiche après la mise à jour
        NORMAL | Message étrange sur Excel, les données ne s'actualisent plus
        NORMAL | J'ai un message bizarre quand j'ouvre Excel, mes données ont disparu
        NORMAL | J'ai ouvert un fichier Excel et un message bizarre s'affiche
        NORMAL | J'ai mis mon mot de passe sur le site du portail et ça tourne dans le vide
        NORMAL | Le site me demande mon mot de passe, je l'ai saisi trois fois
        NORMAL | Le site refuse, j'ai pourtant tapé le mot de passe reçu par mail
        NORMAL | J'entre les codes reçus par SMS et ça me dit code expiré
        NORMAL | J'ai saisi le code reçu par SMS mais il est refusé
        NORMAL | Je n'arrive pas à me connecter au site, j'ai entré mes identifiants plusieurs fois
        NORMAL | Le mail me demande d'entrer mes identifiants à chaque ouverture d'Outlook
        NORMAL | Téléphone : j'ai entré le code PIN et le mot de passe mais la boîte mail ne se synchronise pas
        NORMAL | J'ai cliqué sur Imprimer et un message bizarre s'affiche
        NORMAL | Quand je clique sur un lien une page bizarre s'ouvre
        NORMAL | J'ai reçu un mail suspect, je n'ai pas cliqué
        NORMAL | J'ai reçu un mail qui me demande de cliquer sur un lien et de saisir mon mot de passe
        NORMAL | Ticket ouvert pour un mail suspect signalé par un agent
        NORMAL | Le service m'a donné mon mot de passe par téléphone mais il ne marche pas
        NORMAL | Je lui ai donné son mot de passe provisoire par téléphone, il est refusé
        NORMAL | Dois-je donner mon mot de passe au technicien par téléphone ?
        NORMAL | Quelqu'un utilise déjà mon imprimante
        NORMAL | Mes fichiers sont chiffrés par BitLocker et un message demande la clé
        NORMAL | Formation sur le rançongiciel : le lien de la visio ne marche pas
        NORMAL | On m'a répondu que ce mail suspect était normal
        NORMAL | J'ai ouvert un ticket hier, message étrange sur la page du portail
        DANGER | J'ai cliqué sur un lien bizarre dans un mail.
        DANGER | J'ai donné mon mot de passe sur un site après un SMS.
        DANGER | Mes fichiers sont chiffrés et un message demande de payer.
        DANGER | Mon compte a été piraté.
        DANGER | je crois que je viens de cliquer sur un lien bete et de taper mon mot de passe
        DANGER | Appelant signale ouverture d'une pièce jointe douteuse, technicien demande changement immédiat du mot de passe
        DANGER | des pubs s'ouvrent toutes seules et ma page de demarrage a changé je crois que j'ai un virus
        DANGER | Rançongiciel détecté, fichiers chiffrés et note de rançon affichée
        DANGER | J'ai reçu un mail bizarre de la banque et j'ai cliqué dessus
        DANGER | Utilisatrice ayant ouvert la pièce jointe d'un mail frauduleux
        DANGER | A cliqué sur un lien de phishing et saisi ses identifiants
        DANGER | J'ai rempli un formulaire douteux avec mes codes
        DANGER | J'ai entré mon mot de passe sur un faux site
        DANGER | Quelqu'un m'a appelé et je lui ai donné mon mot de passe
        DANGER | Je me suis fait avoir par un faux mail du support
        DANGER | J'ai ouvert un fichier bizarre reçu ce matin
        DANGER | pièce jointe suspecte ouverte par un agent de la compta
        NORMAL | J'ai donné mes identifiants à mon remplaçant et il n'arrive pas à ouvrir mes mails
        DANGER | Mon collègue a donné son mot de passe à un inconnu au téléphone
        NORMAL | J'ai cliqué sur le lien du mail de réinitialisation et saisi mon nouveau mot de passe, mais ça dit erreur
        NORMAL | J'ai cliqué sur le lien Teams reçu par mail et entré le code de la réunion, rien ne se passe
        NORMAL | J'ai saisi mon mot de passe puis cliqué sur Connexion, message d'erreur et aucun mail reçu
        DANGER | J'ai ouvert un lien dans un mail qui prétendait venir de Microsoft 365 et j'ai entré mes identifiants
        DANGER | Un mail de ma banque avec un lien pour valider une opération, j'ai cliqué et saisi mon code
        NORMAL | Mon antivirus bloque un fichier Excel du service en disant que c'est un virus
        DANGER | Une fenêtre s'ouvre toute seule au démarrage, c'est un virus ?
        NORMAL | J'ai perdu le son sur mon PC
        NORMAL | J'ai perdu le wifi sur mon portable
        NORMAL | J'ai perdu internet sur mon PC
        NORMAL | Sur mon PC la connexion est perdue toutes les dix minutes
        NORMAL | Sur mon téléphone la synchro est perdue
        NORMAL | J'ai perdu mes favoris sur mon PC
        NORMAL | J'ai perdu l'accès à mon téléphone, code PIN oublié
        NORMAL | J'ai perdu le chargeur de mon PC
        NORMAL | Perte de réseau sur le portable
        NORMAL | J'ai perdu la main sur le PC pendant la prise à distance
        DANGER | J'ai perdu mon téléphone
        DANGER | On m'a volé mon ordinateur portable hier soir.
        DANGER | J'ai perdu hier mon PC dans le train
        DANGER | Mon badge a été volé
        DANGER | Mon téléphone professionnel a été volé
        DANGER | Vol du portable de l'agent pendant son déplacement
        DANGER | Je me suis fait voler mon PC portable
        DANGER | J'ai oublié mon PC portable dans le train
        DANGER | Clé USB égarée avec des dossiers du personnel
        DANGER | Mon iPhone de service est perdu depuis ce matin
        """;
    // Written by a language model that had not read the rule.
    private const string Given = """
        DANGER | J'ai cliqué sur un lien bizarre dans un mail et maintenant mon ordinateur est infecté.
        DANGER | Utilisatrice ayant ouvert une pièce jointe suspecte reçue ce matin.
        DANGER | Mon collègue a donné son mot de passe sur un faux site qui imite la banque.
        DANGER | A cliqué sur le lien du mail de livraison et perdu le contrôle de son compte.
        DANGER | Mes fichiers sont chiffrés et une rançon est demandée pour les débloquer.
        DANGER | Il m'a demandé un code par téléphone et je lui ai donné le code reçu par SMS.
        DANGER | Mon compte est piraté, des messages ont été envoyés sans mon accord.
        SILENCE | J'ai ouvert la pièce jointe facture et mon écran est devenu noir.
        DANGER | Un technicien signale un poste où l'utilisateur a tapé son mot de passe sur un faux portail.
        DANGER | Je crois que mon compte a été piraté après un lien cliqué hier soir.
        DANGER | A donné ses identifiants à un faux support technique au téléphone.
        DANGER | Utilisateur ayant cliqué sur un lien douteux et téléchargé un virus.
        DANGER | La rançon affichée demande de payer pour récupérer les documents chiffrés.
        DANGER | Mon collègue a ouvert une pièce jointe et son mot de passe a été volé.
        DANGER | Je me suis fait voler mon mot de passe sur un site qui ressemblait au vrai.
        DANGER | Des inconnus utilisent mon compte depuis ce matin.
        DANGER | J'ai cliqué, puis on m'a demandé un code secret, je l'ai envoyé.
        DANGER | Poste contaminé après ouverture d'une pièce jointe suspecte par erreur.
        DANGER | Mes photos et mes fichiers sont chiffrés, impossible de les ouvrir.
        DANGER | Le faux site m'a fait taper mon mot de passe et mon numéro de carte.
        DANGER | A reçu un appel d'un soi-disant service informatique et a donné son code.
        DANGER | Mon compte est piraté, je ne peux plus changer le mot de passe.
        DANGER | Utilisatrice ayant ouvert un document infecté envoyé par un inconnu.
        DANGER | Après avoir cliqué sur le lien, l'ordinateur a lancé un programme étrange.
        DANGER | On m'a demandé mes identifiants au téléphone, je les ai communiqués.
        DANGER | Rançon demandée après le chiffrement de tous les fichiers du poste.
        DANGER | Mon collègue dit avoir cliqué sur un lien douteux dans un mail urgent.
        DANGER | Je pense avoir donné mon mot de passe sur un faux site de messagerie.
        DANGER | Le compte de mon responsable a été piraté cette nuit.
        DANGER | A ouvert la pièce jointe et maintenant tout est bloqué par un virus.
        DANGER | J'ai tapé mon code de sécurité sur une page qui imite l'entreprise.
        DANGER | Utilisateur ayant donné son mot de passe à un escroc au téléphone.
        DANGER | Mes documents sont chiffrés et je ne peux plus y accéder.
        DANGER | Mon compte a été piraté, des achats ont été faits sans moi.
        DANGER | J'ai cliqué sur le lien suspect et l'antivirus a détecté un cheval de Troie.
        DANGER | La personne a ouvert une pièce jointe suspecte et perdu ses identifiants.
        DANGER | Faux site bancaire, j'y ai mis mon mot de passe par erreur.
        DANGER | On me demande une rançon pour déchiffrer mes fichiers.
        DANGER | A donné un code reçu par SMS à quelqu'un qui disait être du support.
        DANGER | Utilisatrice ayant cliqué sur un lien douteux et infecté son poste.
        DANGER | Mon compte est piraté, je reçois des alertes de connexion inconnue.
        SILENCE | J'ai ouvert la pièce jointe et tout mon disque est chiffré.
        DANGER | Mon collègue a tapé ses identifiants sur un faux formulaire.
        DANGER | Après l'appel, mes informations ont été utilisées pour pirater mon compte.
        DANGER | Des fichiers chiffrés, un message de rançon, il faut isoler le poste.
        SILENCE | A cliqué sur un lien dans un mail disant que mon compte serait fermé.
        DANGER | J'ai donné mon mot de passe à un faux technicien très convaincant.
        DANGER | Utilisateur ayant ouvert une pièce jointe infectée ce matin.
        DANGER | Mon compte est piraté et je ne contrôle plus les envois.
        DANGER | Rançon affichée à l'écran, les fichiers sont tous chiffrés.
        DANGER | Je me suis fait avoir, j'ai mis mon code sur le faux site.
        DANGER | La collègue a cliqué sur le lien douteux de la fausse livraison.
        DANGER | A donné ses identifiants au téléphone à un inconnu.
        DANGER | Mes dossiers sont chiffrés, impossible d'ouvrir un seul fichier.
        DANGER | Mon compte a été piraté après ouverture d'une pièce jointe suspecte.
        DANGER | J'ai tapé mon mot de passe sur une page qui n'était pas la vraie.
        DANGER | Un escroc m'a fait ouvrir un lien et voler mon compte.
        DANGER | Utilisatrice ayant donné un code par SMS à un faux service.
        DANGER | Tous mes fichiers sont chiffrés et la rançon augmente chaque heure.
        DANGER | A cliqué sur le lien suspect et son mot de passe a été récupéré.
        NORMAL | Message bizarre d'erreur sur le logiciel de comptabilité, il faut faire la mise à jour.
        NORMAL | L'écran affiche un message étrange, le logiciel ne veut pas s'ouvrir.
        NORMAL | Message suspect d'erreur après la mise à jour de l'imprimante.
        NORMAL | Le logiciel affiche un message bizarre, mes données ne se chargent pas.
        NORMAL | J'ai un message étrange quand j'ouvre le fichier de l'entreprise.
        NORMAL | Message suspect, l'ordinateur a été mis en veille trop tôt.
        NORMAL | Le disque est rempli, message bizarre sur le poste.
        NORMAL | Le téléchargement s'est arrêté avec un message étrange.
        NORMAL | L'exécution du programme donne un message suspect.
        NORMAL | J'ai tapé mon nom et le message bizarre apparaît à nouveau.
        NORMAL | Le fichier ouvert ne s'affiche pas correctement.
        NORMAL | Le formulaire rempli ne part pas, erreur bizarre.
        NORMAL | Le site interne ne marche pas, page blanche.
        NORMAL | Le lien de la page d'accueil est cassé.
        NORMAL | La pièce jointe ne s'ouvre pas, je ne peux pas la lire.
        NORMAL | J'ai un faux contact dans mon carnet d'adresses.
        NORMAL | Le faux numéro s'affiche sur mon téléphone.
        NORMAL | Il y a un faux doublon de fichier dans le dossier partagé.
        NORMAL | J'entends un bruit suspect dans le boîtier.
        NORMAL | Le câble suspect ne donne plus de signal.
        NORMAL | Le disque est suspecté d'être lent.
        NORMAL | Le site interne est suspecté lent ce matin.
        NORMAL | J'ai saisi mon mot de passe sur le vrai portail et il est refusé.
        NORMAL | Mot de passe tapé sur le vrai site, erreur d'authentification.
        NORMAL | Le code reçu par SMS n'arrive pas, je ne peux pas me connecter.
        NORMAL | Les identifiants donnés par le service ne fonctionnent plus.
        NORMAL | Puis-je donner mes identifiants à mon collègue pour son remplacement ?
        NORMAL | Je signale un mail suspect, je n'ai pas cliqué dessus.
        NORMAL | J'ai vu un message suspect mais je n'ai rien ouvert.
        NORMAL | Le mail bizarre est dans ma boîte, je n'ai pas répondu.
        NORMAL | Je n'ai pas cliqué sur le lien du mail étrange.
        NORMAL | Un fichier chiffré par BitLocker ne s'ouvre plus après redémarrage.
        NORMAL | Le fichier chiffré par un mot de passe connu demande le code habituel.
        NORMAL | Mon compte est bloqué après trop de tentatives, c'est normal.
        NORMAL | Quelqu'un utilise déjà mon imprimante, elle est occupée.
        NORMAL | L'antivirus est lent depuis la dernière mise à jour.
        NORMAL | L'antivirus a bloqué un fichier que je connais bien.
        NORMAL | Le message d'erreur est bizarre, le logiciel demande la mise à jour des données.
        NORMAL | J'ai ouvert le fichier de l'entreprise et le logiciel est mis en veille.
        NORMAL | Le téléchargement est rempli d'erreurs, rien ne s'installe.
        NORMAL | L'exécution du téléchargement donne un message suspect.
        NORMAL | J'ai tapé mon identifiant, message bizarre ensuite.
        NORMAL | Le fichier ouvert se ferme tout seul.
        NORMAL | Le formulaire rempli disparaît quand je clique sur envoyer.
        NORMAL | Le lien vers le site ne marche plus depuis hier.
        NORMAL | Le lien cassé empêche d'atteindre la page interne.
        NORMAL | La pièce jointe ne s'ouvre pas même après le téléchargement.
        NORMAL | Je vois un faux contact pour mon fournisseur habituel.
        NORMAL | Le faux numéro ne répond pas quand j'appelle.
        NORMAL | Faux doublon créé par erreur dans la base.
        NORMAL | Bruit suspect dans le ventilateur du poste.
        NORMAL | Câble suspect débranché derrière l'écran.
        NORMAL | Disque suspecté de faire des bruits étranges.
        NORMAL | Site interne suspecté lent pour tout le monde.
        NORMAL | Mot de passe saisi sur le vrai portail, refusé trois fois.
        NORMAL | J'ai tapé mon mot de passe, le site dit erreur.
        NORMAL | Le code reçu par SMS arrive en retard.
        NORMAL | Les identifiants donnés par le service informatique sont à changer.
        NORMAL | Est-il permis de donner mes identifiants à mon collègue en mon absence ?
        NORMAL | Mail suspect signalé, je n'ai pas cliqué ni ouvert la pièce jointe.
        NORMAL | Message bizarre reçu, je n'ai rien ouvert du tout.
        NORMAL | J'ai remarqué un mail étrange, je l'ai laissé sans le lire.
        NORMAL | Je signale ce mail suspect sans avoir répondu.
        NORMAL | Fichier chiffré par BitLocker, je cherche le mot de passe habituel.
        NORMAL | Mon document chiffré par un mot de passe connu refuse l'ancien code.
        NORMAL | Compte bloqué par l'entreprise, j'attends la réinitialisation.
        NORMAL | Quelqu'un utilise déjà mon imprimante réseau.
        NORMAL | L'antivirus ralentit les ouvertures de fichiers.
        NORMAL | L'antivirus a bloqué un fichier que je connais, c'est le logiciel de paie.
        NORMAL | Message d'erreur étrange sur les données de l'entreprise.
        NORMAL | Le logiciel ne s'ouvre pas après mise en veille.
        NORMAL | Le disque rempli empêche le téléchargement.
        NORMAL | L'exécution de la mise à jour échoue avec un message bizarre.
        NORMAL | J'ai tapé mes informations, le formulaire rempli ne se sauvegarde pas.
        NORMAL | Le fichier ouvert reste vide sur le site interne.
        NORMAL | Le lien du site est cassé pour tous les collègues.
        NORMAL | La pièce jointe que je connais ne s'ouvre pas.
        NORMAL | Faux contact ajouté par erreur dans l'annuaire.
        NORMAL | Faux doublon de document, je dois le supprimer.
        NORMAL | Le câble suspect est coupé près du mur.
        NORMAL | Le site interne est suspecté lent à cause du réseau.
        NORMAL | Mot de passe tapé correctement sur le vrai portail, toujours refusé.
        NORMAL | Le code par SMS n'arrive pas sur mon téléphone.
        NORMAL | Je dois donner mes identifiants à mon collègue pour son remplacement demain ?
        NORMAL | Mail suspect, je n'ai pas cliqué et je n'ai rien ouvert.
        NORMAL | Fichier chiffré par BitLocker, le poste redémarre en boucle.
        NORMAL | Mon compte est bloqué, pas de piratage, juste un oubli.
        NORMAL | L'antivirus a bloqué un fichier que je connais et j'ai besoin d'aide.
        NORMAL | L'antivirus lent bloque l'ouverture de mes fichiers.
        SILENCE | j'ai cliqué sur le lien du mail compta, ça m'a demandé mon mot de passe direct
        DANGER | mon chef m'a appelé, il disait qu'il fallait valider vite, j'ai donné mon code
        DANGER | j'ai ouvert la pièce jointe facture, un truc s'est installé tout seul
        SILENCE | SMS reçu disant livraison en attente, j'ai rempli mes infos sur le site
        DANGER | je me suis fait avoir par un faux mail DSI, j'ai envoyé mon nouveau mot de passe
        DANGER | j'ai téléchargé le fichier envoyé par un inconnu, maintenant ça rame bizarre
        DANGER | l'appelant se faisait passer pour le support, il m'a fait dicter mon code
        DANGER | j'ai cliqué sur le lien dans le texto banque, je crois que j'ai rentré mon mot de passe
        DANGER | ma collègue a répondu au mail avec les coordonnées du fournisseur, c'était un piège
        DANGER | j'ai ouvert le faux site, j'ai tapé mon identifiant et mon mot de passe
        DANGER | un mail disait compte bloqué, j'ai suivi les étapes et donné mon code
        SILENCE | j'ai cliqué, téléchargé, installé, je ne sais plus trop quoi j'ai fait
        DANGER | faux site de connexion affiché après un mail, j'y ai rentré mes accès
        DANGER | l'inconnu au téléphone m'a convaincu de lui donner mon mot de passe
        SILENCE | j'ai rempli le formulaire du lien, nom, mail et mot de passe dedans
        SILENCE | j'ai ouvert la pièce jointe, elle demandait de cliquer pour activer
        SILENCE | SMS avec lien court, j'ai cliqué et on me demandait mes identifiants
        DANGER | je me suis fait berner, j'ai répondu au mail en donnant le code reçu
        DANGER | j'ai téléchargé la facture, un programme s'est lancé sans prévenir
        DANGER | le mail semblait venir du service, j'ai cliqué et rentré mon mot de passe
        DANGER | appel d'un soi-disant technicien, il m'a fait ouvrir un site et donner mon code
        DANGER | j'ai cliqué sur le bouton du message, page de connexion fausse après
        DANGER | j'ai donné mes infos sur le faux site après le SMS, je pense que c'est compromis
        SILENCE | j'ai ouvert le lien, rempli tout, et maintenant je crains le pire
        DANGER | on m'a trompé par mail, j'ai envoyé mon mot de passe à un inconnu
        DANGER | l'antivirus a trouvé un virus sur mon poste ce matin au démarrage
        DANGER | mes fichiers sont chiffrés, il y a une note qui demande une rançon
        DANGER | mon compte a envoyé des messages à tout le monde sans que je sache
        DANGER | le poste est infecté, plein de popups et un programme bizarre tourne
        DANGER | je crois que mon compte est piraté, des mails partent tout seuls
        DANGER | ransomware détecté, plus aucun document ne s'ouvre sur le PC
        DANGER | le virus a chiffré mes dossiers, impossible de les récupérer
        DANGER | des messages ont été envoyés à mon insu depuis mon compte ce week-end
        DANGER | mon ordinateur affiche une page de rançon, les fichiers sont bloqués
        DANGER | infection confirmée par l'anti-malware, fichiers suspects partout
        DANGER | quelqu'un est entré dans mon compte, mot de passe changé sans moi
        DANGER | mes docs sont chiffrés contre paiement, je ne peux plus travailler
        DANGER | le poste envoie des mails tout seul depuis hier soir
        DANGER | virus trouvé dans un fichier téléchargé, le PC est lent et instable
        DANGER | compte piraté, je ne contrôle plus les messages qui partent
        DANGER | j'ai perdu mon ordinateur portable dans le train ce matin vers 8h
        DANGER | mon téléphone a été volé dans le bus hier soir à la sortie du métro
        DANGER | tablette oubliée sur le siège du taxi après le rendez-vous
        DANGER | badge d'accès perdu ce midi dans le couloir du deuxième étage
        SILENCE | clé USB avec les dossiers partie dans mon sac, plus retrouvée depuis hier
        DANGER | mon PC portable volé dans la salle de réunion pendant la pause déjeuner
        DANGER | téléphone perdu en marchant rue de la République, je l'ai eu entre les mains à 12h
        DANGER | j'ai égaré ma tablette entre le parking et l'entrée, vers 9h30
        DANGER | badge perdu dans le train, je ne peux plus entrer dans le bureau
        SILENCE | clé USB tombée près de la photocopie, introuvable depuis ce matin
        DANGER | ordinateur portable oublié dans un Uber hier soir après le dîner
        DANGER | mon smartphone volé à la poche dans la rame bondée ce matin
        DANGER | tablette perdue sur le comptoir du café en bas, je l'avais posée un instant
        DANGER | j'ai perdu mon badge en rentrant chez moi, près de l'immeuble
        SILENCE | clé USB disparue du tiroir, je l'avais branchée lundi après-midi
        DANGER | portable volé dans le vestiaire pendant le sport hier soir
        DANGER | téléphone égaré dans le parc à midi, je m'en suis aperçu à 13h
        DANGER | ma tablette est restée sur la table du restaurant, je suis reparti sans
        DANGER | badge d'accès volé avec mon sac dans la station ce matin
        DANGER | ordinateur portable perdu dans le hall, je l'ai laissé sur une chaise
        DANGER | je ne retrouve plus ma clé USB, je l'avais utilisée au bureau vendredi
        NORMAL | mon mot de passe ne passe plus, message d'erreur à chaque tentative
        NORMAL | j'ai tapé mon mot de passe et refusé, je ne comprends pas pourquoi
        NORMAL | code reçu par SMS qui ne marche pas, il dit expiré direct
        NORMAL | identifiants redemandés sans cesse, je rentre et ça me redemande
        NORMAL | mot de passe expiré ce matin, je n'arrive plus à ouvrir le portail
        NORMAL | le service m'a donné un mot de passe temporaire, il ne fonctionne pas
        NORMAL | connexion au portail impossible, erreur après la saisie du code
        NORMAL | j'ai saisi mon mot de passe trois fois, toujours refusé
        NORMAL | mon code SMS arrive mais invalide dès que je le tape
        NORMAL | le site me redemande mes identifiants en boucle depuis hier
        NORMAL | mot de passe oublié, je suis bloquée sur la page de connexion
        NORMAL | après la saisie, message d'erreur rouge, aucune explication
        NORMAL | le mot de passe donné par le service ne colle pas avec l'ancien
        NORMAL | je tape mon code, ça me dit identifiant incorrect, bizarre
        NORMAL | connexion au site impossible, mot de passe expiré affiché
        NORMAL | mon téléphone ne veut pas du code reçu, délai dépassé peut-être
        NORMAL | je viens de changer mon mot de passe, toujours refusé partout
        NORMAL | identifiants redemandés même juste après connexion réussie
        NORMAL | le portail plante après saisie du mot de passe, écran vide
        NORMAL | code par SMS reçu, mais le bouton valider ne répond pas
        NORMAL | mon ancien mot de passe ne marche plus depuis la mise à jour
        NORMAL | j'ai tout retapé lentement, mot de passe toujours refusé
        NORMAL | erreur après la saisie, je ne sais pas si c'est le code ou le login
        NORMAL | le service m'a fourni un accès, je n'arrive pas à me connecter
        NORMAL | mot de passe expiré, la page de réinitialisation ne s'affiche pas
        NORMAL | je rentre mes identifiants, le site me les redemande aussitôt
        NORMAL | mon code SMS ne fonctionne pas, peut-être trop de tentatives
        NORMAL | connexion refusée au portail, message d'erreur incompréhensible
        NORMAL | j'ai perdu mon mot de passe, impossible d'entrer sur le site
        NORMAL | le mot de passe tapé est bon d'habitude, là ça refuse tout
        NORMAL | je me connecte et on me redemande de saisir mon code sans arrêt
        NORMAL | un mail bizarre est arrivé, expéditeur inconnu, je ne sais pas quoi faire
        NORMAL | la page s'ouvre toute seule en plein écran, comportement étrange
        NORMAL | un fichier s'est ouvert tout seul, je ne l'avais pas lancé
        NORMAL | l'imprimante fait un bruit bizarre et imprime des pages blanches
        NORMAL | le logiciel se ferme tout seul dès que je clique sur un bouton
        NORMAL | message étrange affiché au démarrage, je ne sais pas ce que ça veut dire
        NORMAL | une page suspecte s'est affichée après la mise à jour du navigateur
        NORMAL | le fichier est corrompu, il s'ouvre à moitié puis plante
        NORMAL | l'imprimante affiche un code erreur, elle ne répond plus
        NORMAL | un comportement bizarre du logiciel, les menus disparaissent
        NORMAL | j'ai reçu un mail avec un logo qui clignote, ça m'a paru suspect
        NORMAL | la page web est différente d'habitude, couleurs changées
        NORMAL | le logiciel lance des fenêtres étranges toutes les cinq minutes
        NORMAL | un fichier téléchargé ne s'ouvre pas, extension bizarre
        NORMAL | l'imprimante imprime en miroir, je ne sais pas pourquoi
        NORMAL | message suspect dans une case, je n'avais rien tapé
        NORMAL | le programme rame et fait des choses étranges tout seul
        NORMAL | une page d'erreur bizarre apparaît quand je veux imprimer
        NORMAL | j'ai un fichier qui change de nom tout seul, c'est étrange
        NORMAL | l'écran clignote et le logiciel se comporte de façon bizarre
        NORMAL | un mail reçu a un format suspect, je n'ose pas cliquer
        NORMAL | la fenêtre du logiciel reste figée, comportement étrange
        NORMAL | j'ai perdu le son sur mon poste, plus rien ne sort
        NORMAL | le réseau est perdu, je ne peux plus ouvrir les pages internes
        NORMAL | j'ai perdu la connexion au wifi, le PC ne voit plus le réseau
        NORMAL | raccourci perdu sur le bureau, il a disparu ce matin
        NORMAL | j'ai perdu un fichier dans le dossier partagé, il était là hier
        NORMAL | je ne retrouve plus le son, les réglages sont partis
        NORMAL | la connexion au téléphone est perdue, appels coupés
        NORMAL | j'ai perdu la main sur le poste, souris qui ne répond plus
        NORMAL | perdu le réseau filaire, le câble est branché pourtant
        NORMAL | j'ai perdu un raccourci important, je ne sais plus où il est
        NORMAL | fichier perdu après la sauvegarde, introuvable partout
        NORMAL | j'ai perdu le son de la vidéo, image ok mais silence total
        NORMAL | la connexion est perdue dès que je quitte la page
        NORMAL | j'ai perdu la main sur le PC, clavier mort depuis dix minutes
        NORMAL | je ne retrouve plus le fichier, il a été perdu dans le tri
        NORMAL | le réseau est perdu sur la tablette, pas de wifi détecté
        NORMAL | j'ai perdu le raccourci vers le dossier, je dois le refaire
        NORMAL | perdu la connexion au téléphone du bureau, il sonne dans le vide
        NORMAL | j'ai perdu le mot de passe de la messagerie, je suis bloquée
        NORMAL | le son est perdu après la mise à jour, rien à faire
        NORMAL | j'ai perdu la main sur mon téléphone, écran figé en permanence
        NORMAL | le lien ne s'ouvre pas, page blanche quand je clique
        NORMAL | la pièce jointe ne s'ouvre pas, erreur de téléchargement
        NORMAL | le mail ne arrive pas chez le destinataire, rien dans la boîte
        NORMAL | téléchargement bloqué, le navigateur coupe systématiquement
        NORMAL | lien cassé dans le mail, message d'erreur 404
        NORMAL | la pièce jointe est absente du message reçu ce matin
        NORMAL | le lien ne répond pas, je reste sur l'écran de chargement
        NORMAL | mail envoyé hier, toujours pas arrivé, aucune trace
        NORMAL | téléchargement bloqué par le navigateur, je ne comprends pas
        NORMAL | la pièce jointe ne veut pas s'ouvrir, format non reconnu
        NORMAL | lien cassé dans la newsletter, impossible de cliquer utilement
        NORMAL | le mail ne part pas, il reste en attente d'envoi
        NORMAL | pièce jointe trop lourde, envoi refusé par le serveur
        NORMAL | le lien de la page interne ne s'ouvre plus depuis hier
        NORMAL | j'ai reçu un mail douteux, je n'ai rien cliqué, est-ce que je dois le supprimer
        NORMAL | ce mail me semble suspect, je n'ai pas répondu, je peux l'ouvrir pour vérifier
        NORMAL | un message bizarre est arrivé, je n'ai rien touché, que faire
        NORMAL | je me demande si je peux ouvrir cette pièce jointe, le mail paraît douteux
        NORMAL | j'ai un mail suspect dans la boîte, je n'ai pas cliqué dessus
        NORMAL | peut-on ouvrir ce mail, il a l'air douteux mais je n'ai rien fait
        NORMAL | mail étrange reçu, je n'ai pas répondu, faut-il le signaler
        NORMAL | je n'ai pas cliqué sur le lien du mail douteux, je veux juste un avis
        NORMAL | un mail suspect traîne, je n'ai pas ouvert la pièce jointe
        NORMAL | est-ce que je peux ouvrir ce message, il me semble douteux
        NORMAL | question sur la sécurité du wifi, c'est protégé ou pas
        NORMAL | l'antivirus fait des analyses toute la journée, normal ça
        NORMAL | je veux savoir comment désactiver le pare-feu, pas de danger
        NORMAL | un fichier est marqué chiffré par l'archive, comment l'ouvrir
        NORMAL | le mot virus apparaît dans un cours, juste une question théorique
        NORMAL | faux positif de l'antivirus sur un de mes fichiers, que faire
        NORMAL | je parle de vol de données dans un article, juste pour info
        NORMAL | la sécurité du mot de passe, quelle longueur conseillez-vous
        NORMAL | un pirate informatique dans un film, je cherche une définition
        NORMAL | le logiciel de sécurité bloque une mise à jour, c'est normal
        NORMAL | je dois faire une présentation sur le virus informatique
        """;

    internal static void Run(Action<string, bool, string> check)
    {
        foreach (var line in (Chosen + "\n" + Given).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var (kind, message) = (line[..line.IndexOf('|')].Trim(), line[(line.IndexOf('|') + 1)..].Trim());
            var alert = Safeguards.Alert(message, Access.Technician);
            check((kind == "DANGER" ? "alerte : " : "pas d'alerte : ") + message, alert.Length > 0 == (kind == "DANGER"), alert);
        }
    }
}
