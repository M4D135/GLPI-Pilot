using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>What a technician's message asks the model alone: a text to write, to translate or to change, a notion to explain, or none of them (-).
/// Two thirds of these sentences were written without knowing how they are read. ⏎ is a new line.</summary>
internal static class AssistantTextTable
{
    private const string Lines = """
        write | - | Rédige un message de deux phrases pour prévenir un collègue que son imprimante est réparée.
        write | - | Écris un mail aux utilisateurs : le serveur de fichiers sera coupé demain de 12 h à 14 h.
        write | - | ecris moi un mail pour dire que le wifi sera coupé ce soir
        write | - | Peux-tu rédiger une annonce pour la mise à jour de lundi ?
        write | - | Tu peux me faire un petit message pour prévenir le service compta que le copieur est en panne ?
        write | - | Le serveur sera coupé demain de 12 h à 14 h, rédige un mail pour prévenir tout le monde
        write | - | J'ai besoin d'un message pour relancer un utilisateur qui ne répond pas
        write | - | Il me faut un mail pour annoncer la fermeture du support vendredi
        write | - | Prépare une réponse polie pour refuser l'installation d'un logiciel non autorisé
        write | - | propose moi un texte pour l'affiche de la salle de réunion
        write | - | Rédige-moi un SMS pour l'astreinte
        write | - | Aide-moi à écrire une lettre au fournisseur
        write | - | Bonjour, peux-tu écrire un mail d'excuses pour le retard ?
        write | - | Message aux utilisateurs : redémarrez votre poste ce soir
        write | - | mail à tous : coupure électrique samedi
        write | - | Rédige une note de service sur les mots de passe
        write | - | Je dois écrire un mail au directeur pour expliquer la panne
        write | - | Fais-moi un modèle de réponse pour les demandes de clavier
        write | - | Rédige un message pour l'utilisateur
        write | - | Écris une réponse au demandeur pour lui dire que sa souris est arrivée
        write | - | Génère un message d'absence
        write | - | Compose un court texte de bienvenue pour les nouveaux arrivants
        write steps | - | Rédige une procédure pour changer un toner
        write steps | - | Écris un mode d'emploi pour se connecter au VPN
        write steps | - | fais moi un tuto pour ajouter une imprimante
        write steps | - | Prépare une fiche pour les nouveaux arrivants
        write steps | - | Rédige une procédure pas à pas pour réinitialiser un mot de passe
        write | - | Rédige un mail pour prévenir les utilisateurs de la maintenance ce soir
        write | - | il me faut une annonce pour l'écran d'accueil sur la coupure wifi
        write | - | tu peux écrire un sms de relance pour un mot de passe non renouvelé ?
        write steps | - | fais-moi une procédure pour réinitialiser un compte local stp
        write | - | j'ai besoin de rédiger une réponse polie à un utilisateur énervé
        write | - | écris une note interne pour dire que la salle 12 est fermée
        write steps | - | peux-tu me faire un mode d'emploi simple pour imprimer en recto verso
        write | - | rédige un message pour annoncer la nouvelle version de l'outil
        write | - | je dois envoyer un mail de bienvenue aux nouveaux arrivants, aide moi
        write | - | fais un texte court pour annoncer la réunion de vendredi
        write | - | rédige stp une relance pour les tickets non traités depuis une semaine
        write | - | il me faut un mail de demande d'accès au serveur de fichiers
        write | - | tu peux écrire une annonce de panne planifiée du lundi au mardi
        write | - | fais-moi une réponse type quand un utilisateur oublie son mot de passe
        write steps | - | écris une procédure pas à pas pour installer une imprimante réseau
        write | - | j'ai besoin d'un message à envoyer aux équipes sur la sauvegarde
        write | - | rédige une note pour les techniciens sur le nouveau process
        write | - | peux-tu rédiger un mail de rappel pour la formation sécurité
        write | - | fais un sms court pour prévenir d'une coupure de courant
        write | - | écris une annonce pour dire que le nouveau téléphone est arrivé
        write | - | je veux un texte à garder pour les demandes de réinitialisation
        write | - | tu peux me rédiger une réponse pour refuser une demande de matériel
        write steps | - | fais-moi une procédure d'ouverture d'un poste neuf
        write | - | il me faut un mail de confirmation de prise en charge
        write | - | rédige un message de félicitations pour l'équipe support
        write | - | écris une note de service sur les horaires d'ouverture du helpdesk
        write steps | - | j'ai besoin de faire un mode d'emploi pour utiliser le badge
        write | - | peux-tu écrire un mail aux utilisateurs pour changer leur mot de passe
        write | - | fais une annonce pour signaler la fin des congés du service
        write | - | rédige stp une relance téléphonique à transformer en mail
        write | - | tu peux me faire un texte de présentation du nouveau poste ?
        write | - | écris une réponse pour dire que la demande est en cours de traitement
        write | - | fais-moi un mail de clôture après résolution d'un incident
        write | - | rédige un message pour informer des travaux sur le réseau
        write | - | j'ai besoin d'un sms de confirmation de rendez-vous technique
        write | - | écris une note pour rappeler la règle des mots de passe forts
        write | - | peux-tu rédiger une annonce sur la mise à jour du lundi soir
        write | - | fais un texte court à envoyer quand le wifi est en panne
        write | - | rédige une réponse type pour une demande d'installation de logiciel
        write | - | mail relance stp
        write | - | Le client n'a toujours pas répondu depuis mardi et le chef veut que je le relance sans paraître agressif. Peux-tu me rédiger un mail de relance poli avec un ton ferme, en mentionnant la date limite de vendredi ?
        write | - | écris moi un sms pour dire que je serais en retard de 10 min stp
        write | - | annonce réunion vendredi
        write | - | On a décidé de décaler la réunion de jeudi à lundi matin à cause d'un audit imprévu et plusieurs équipes doivent être informées. Fais-moi une annonce claire pour tout le monde, avec les nouveaux horaires et le lieu, sans jargon inutile.
        write | - | fais moi un message pour prévenir que le serveur sera coupé ce soir stp merci
        write steps | - | Le nouveau stagiaire doit imprimer ses documents mais il ne comprend pas l'imprimante réseau. Prépare-moi une petite procédure pas à pas qu'on peut lui donner, avec les codes couleur et ce qu'il faut faire si ça bloque.
        write | - | j'ai besoin d'une note pour dire que le local est fermé le week end
        write | - | Je suis en congé toute la semaine prochaine et je reçois quand même des mails de clients qui attendent une réponse rapide. Rédige-moi une réponse automatique de congés en français, avec la date de retour et le nom du remplaçant à mettre entre crochets.
        write | - | peux tu m'écrire une annonce pour les nouvelles règles du badge stp
        write | - | texte bienvenue
        write | - | Demain on accueille trois nouvelles personnes dans le service et je dois préparer un petit mot pour les présenter aux autres. Tu peux rédiger un texte de bienvenue chaleureux mais court, qu'on pourra afficher sur l'écran de la salle de pause ?
        write | - | fais moi un mail de remerciement pour le prestataire stp
        write | - | La maintenance va couper l'accès au réseau entre 22h et minuit, et les gens qui travaillent tard doivent le savoir à l'avance. Écris une note d'information à diffuser ce matin, avec les horaires exacts et ce qu'ils doivent sauvegarder avant.
        write | - | j'veux un sms pour annuler le rendez vous de demain
        write steps | - | Tout le monde perd ses fichiers parce qu'ils ne savent pas comment sauvegarder correctement. Rédige une procédure simple en cinq étapes maximum, que je pourrai coller dans le wiki interne, et explique à chaque étape ce qu'il faut cliquer.
        write | - | peux tu rédiger une réponse pour dire que le dossier est en cours ?
        write | - | mail excuse retard
        write | - | J'ai envoyé un document en retard au service des achats et il faut excuser le retard sans inventer de fausse excuse. Prépare un mail poli, bref, qui reconnaît le retard et donne la date à laquelle je l'enverrai vraiment.
        write | - | écris moi un message pour demander un cable ethernet stp
        write | - | annonce formation
        write | - | Une formation sur la sécurité informatique est obligatoire pour tous les employés ce mois-ci et le planning vient de sortir. Fais-moi une annonce qui liste les créneaux, précise que c'est obligatoire et indique comment s'inscrire, sans faire de phrases compliquées.
        write | - | fais un mail pour prévenir d'une erreur dans le fichier stp
        write | - | La facture n'a pas été payée depuis trois semaines et le fournisseur commence à relancer lui-même. Il me faut un texte de relance professionnel pour notre comptable, qui soit ferme mais pas menaçant, avec un rappel des conditions de paiement.
        write | - | je veux un mot pour dire merci a l'équipe stp
        write | - | message réunion
        write | - | On change la salle de réunion de 14h à cause d'un conflit d'horaires et je dois prévenir les participants qui sont déjà dans l'autre pièce. Tu peux écrire un message court et clair avec l'ancienne et la nouvelle salle, pour qu'on ne se trompe pas ?
        write | - | rédige une note interne sur le télétravail stp
        write | - | mail bienvenue stag
        write | - | Un nouvel arrivant démarre lundi et son manager veut lui envoyer un mail de bienvenue avec les accès et les premiers rendez-vous. Rédige ce mail pour moi, en laissant des champs vides pour le prénom, le mot de passe temporaire et le nom du tuteur.
        translate | - | Traduis en anglais : votre ordinateur est prêt, vous pouvez venir le chercher à l'accueil.
        translate | - | traduis moi ça en anglais : merci de redémarrer votre poste
        translate | - | Peux-tu traduire en espagnol « votre mot de passe a expiré » ?
        translate | - | Comment dit-on « clé USB » en anglais ?
        translate | - | Traduis en anglais bonne journée
        translate | - | Traduire en français : Your account has been locked.
        translate | - | Traduis ce mail :⏎Hello, my laptop is broken.
        translate lacks | - | Traduis ce texte
        translate lacks | - | traduis en anglais
        translate lacks | - | Traduis-moi ça en allemand
        translate lacks | - | peux-tu traduire ce mail en anglais ?
        translate | - | Traduis ce texte en anglais : bonjour je suis en panne
        translate | - | traduis "imprimante" en allemand stp
        translate | - | peux-tu traduire ce message en espagnol ? merci de votre aide
        translate | - | il me faut la traduction de "réseau local" en anglais
        translate | - | j'ai besoin de traduire ce mot : "panne" en italien
        translate | - | fais-moi la traduction française de "please restart the computer"
        translate | - | tu peux traduire ce texte en anglais : le poste est bloqué
        translate | - | traduis en arabe "bienvenue" stp
        translate | - | quelle est la traduction de "ticket" en anglais ?
        translate lacks | - | peux-tu me traduire ce mail en français ?
        translate | - | traduis ce texte en chinois simplifié : bonjour
        translate | - | il me faut traduire "urgence" en portugais
        translate | - | fais la traduction en anglais de cette phrase : je ne peux pas me connecter
        translate | - | traduis "helpdesk" en allemand
        translate | - | j'ai besoin d'une traduction en espagnol pour ce message court
        translate | - | traduis bonjour
        translate | - | Je dois envoyer ce matin un message à un fournisseur allemand qui ne parle pas français, et je ne veux pas me tromper sur le ton. Tu peux traduire ce texte en allemand en gardant le même sens : Bonjour, pouvez-vous nous confirmer la livraison pour vendredi ?
        translate | - | traduis stp "merci beaucoup" en anglais
        translate | - | Le technicien qui est intervenu hier m'a laissé un mot en anglais sur son intervention, je ne comprends pas certains passages. Peux-tu traduire ce mot pour moi en français simple : "The disk was replaced and the system was reinstalled." ?
        translate | - | traduit ce mot en espagnol : ordinateur
        translate | - | traduction urgent
        translate | - | J'ai reçu un ticket d'un utilisateur brésilien qui écrit en portugais, et je dois comprendre ce qu'il demande avant de répondre. Traduis ce texte en français pour moi : "Meu computador não liga desde ontem de manhã."
        translate | - | peux tu traduire en italien "le serveur est indisponible" stp
        translate | - | Sur l'étiquette du routeur, il y a une phrase en chinois que je dois recopier dans la fiche du matériel. Tu peux me traduire ces caractères en français pour être sûr de bien les retranscrire ?
        translate | - | traduis en anglais stp le mot "imprimante"
        translate lacks | - | traduire ce texte
        translate | - | Je dois préparer une affiche pour les visiteurs étrangers qui arrivent demain, et le texte doit être en anglais comme en français. Peux-tu traduire en anglais cette phrase sans changer le sens : Attention, la porte de secours ne doit pas être bloquée ?
        translate | - | stp traduit "good morning" en français
        change | - | Corrige ce texte : bonjour je vous ecrit pour vous dire que limprimante marche plus
        change | - | Reformule : votre demande a été refusée car hors périmètre
        change | - | Corrige les fautes : les utilisateur on été prévenu
        change | - | Résume ce mail : Bonjour, suite à notre échange de ce matin, nous avons constaté que le poste redémarre tout seul.
        change | - | Rends ce message plus poli : envoyez moi votre numéro de poste
        change | - | Peux-tu reformuler ce message plus simplement : la résolution DNS échoue sur le poste
        change | - | Améliore ce texte. Bonjour, le copieur est réparé, vous pouvez imprimer.
        change lacks | - | Corrige ce texte
        change lacks | - | reformule ce message
        change lacks | - | Résume ce mail
        change lacks | - | Rends ce message plus poli
        change | - | Corrige ce texte stp : bonjour je voudrais savoir si la panne est réparée
        change lacks | - | peux-tu reformuler ce message pour qu'il soit plus poli ?
        change | - | raccourcis ce texte : nous vous informons que la maintenance aura lieu...
        change lacks | - | résume ce paragraphe en trois lignes
        change lacks | - | il me faut une version plus simple de cette procédure
        change lacks | - | tu peux corriger les fautes dans ce mail ?
        change | - | reformule ça plus clairement : le poste ne répond plus depuis ce matin
        change lacks | - | rends ce texte plus poli stp
        change | - | corrige cette phrase : je suis en panne depuis hier soir
        change lacks | - | simplifie ce mode d'emploi pour un débutant
        change lacks | - | peux-tu reformuler cette réponse en deux phrases ?
        change lacks | - | raccourcis ce message pour un sms
        change lacks | - | corrige l'orthographe de ce texte
        change lacks | - | résume ces trois paragraphes en une phrase
        change lacks | - | rends ce texte plus professionnel
        change lacks | - | tu peux reformuler ce mail pour qu'il soit plus court ?
        change lacks | - | corrige et reformule cette note interne
        change lacks | - | simplifie ce texte technique pour les utilisateurs
        change lacks | - | fais-moi une version courte de ce compte rendu
        change lacks | - | corrige ce texte
        change | - | Voici le message que j'ai écrit à la hâte ce matin, il y a des fautes et il est un peu sec. Corrige-le et reformule-le pour qu'il soit plus poli, sans changer ce que je veux dire : "Tu me confirmes ou pas ? J'attends."
        change lacks | - | peux tu corriger mon texte stp j'ai plein de fautes
        change lacks | - | résume ça stp
        change lacks | - | Le compte rendu de la réunion fait quatre pages et le chef ne veut lire que l'essentiel. Résume ce texte en cinq lignes maximum, en gardant les décisions et les dates, et enlève les répétitions inutiles.
        change lacks | - | raccourcis ce mail stp il est trop long
        change lacks | - | J'ai écrit une explication technique pour un utilisateur non informaticien, mais elle est trop compliquée. Reformule ce passage en langage simple, avec des phrases courtes, pour qu'il comprenne sans avoir besoin de quelqu'un à côté.
        change lacks | - | corrige la ponctuation stp
        change lacks | - | version polie
        change lacks | - | Mon premier jet sonne agressif alors que je veux juste demander un délai supplémentaire. Reformule ce texte en version plus polie, en gardant le sens, et supprime les tournures qui peuvent vexer.
        change lacks | - | resume ce texte en 3 phrases stp
        change lacks | - | corrige fautes ortho
        change lacks | - | Je dois envoyer ce courrier au client mais je n'ai pas relu, il y a probablement des erreurs d'orthographe et de conjugaison. Tu peux me le corriger et me dire en une phrase ce que tu as changé, sans réécrire tout de zéro ?
        change lacks | - | fais moi une version plus courte stp
        change lacks | - | reformule plus clair
        change lacks | - | Ce paragraphe mélange trois idées différentes et personne ne comprend ce qu'on attend. Reformule-le pour moi en le séparant en deux ou trois phrases claires, en gardant toutes les informations importantes.
        change lacks | - | peux tu résumer ce mail stp
        change lacks | - | simplifie ce texte
        change | - | L'utilisateur a copié une longue procédure depuis un site externe et il me la demande en version courte. Reprends ce texte, raccourcis-le et garde uniquement les étapes qu'il doit faire, dans l'ordre.
        explain | - | C'est quoi un VLAN ?
        explain | - | c quoi le DHCP
        explain | - | Qu'est-ce qu'un proxy ?
        explain | - | Que veut dire MFA ?
        explain | - | Que signifie SSO ?
        explain | - | Explique-moi la différence entre un switch et un routeur.
        explain | - | Différence entre IMAP et POP ?
        explain | - | quelle est la différence entre un hub et un switch
        explain | - | À quoi sert un serveur DNS ?
        explain | - | Explique-moi simplement ce qu'est une adresse IP
        explain | - | Un VLAN, c'est quoi ?
        explain | - | Comment fonctionne un onduleur ?
        explain | - | Définition de phishing
        explain | - | C'est quoi l'Active Directory ?
        explain | - | explique moi comment fonctionne un VPN
        explain | - | ça veut dire quoi RDP ?
        explain | - | explique-moi ce qu'est un serveur de fichiers
        explain | - | c'est quoi la différence entre un virus et un malware ?
        explain | - | à quoi sert un pare-feu ?
        explain | - | explique la différence entre un ticket et une demande
        explain | - | c'est quoi un DNS ?
        explain | - | à quoi sert le protocole SMTP ?
        explain | - | explique-moi comment fonctionne le wifi
        explain | - | quelle est la différence entre un disque dur et un SSD ?
        explain | - | c'est quoi une adresse IP ?
        explain | - | à quoi sert un antivirus ?
        explain | - | explique ce qu'est un réseau local
        explain | - | quelle est la différence entre un logiciel libre et propriétaire ?
        explain | - | c'est quoi le cloud ?
        explain | - | à quoi sert un VPN ?
        explain | - | explique-moi la différence entre un bug et une panne
        explain | - | c'est quoi une sauvegarde ?
        explain | - | à quoi sert un gestionnaire de mots de passe ?
        explain | - | explique ce qu'est un navigateur web
        explain | - | quelle est la différence entre un portable et une station ?
        explain | - | c'est quoi un pare-feu matériel ?
        explain | - | à quoi sert l'adresse MAC ?
        explain | - | explique-moi ce qu'est un cookie
        explain | - | c'est quoi la différence entre un fichier et un dossier ?
        explain | - | à quoi sert un système d'exploitation ?
        explain | - | explique ce qu'est un malware
        explain | - | c'est quoi un phishing ?
        explain | - | à quoi sert le Wi-Fi 6 ?
        explain | - | explique la différence entre un mail et un sms
        explain | - | c'est quoi une imprimante réseau ?
        explain | - | à quoi sert un commutateur ?
        explain | - | explique-moi ce qu'est un hyperviseur
        explain | - | c'est quoi la différence entre un compte local et un compte domaine ?
        explain | - | à quoi sert un certificat numérique ?
        explain | - | explique ce qu'est un pare-feu logiciel
        explain | - | c'est quoi une licence ?
        explain | - | c'est quoi un VPN ?
        explain | - | Je dois expliquer à un collègue qui vient de commencer pourquoi on lui demande de passer par un VPN quand il travaille de chez lui. Peux-tu me faire une explication simple, sans jargon, en disant à quoi ça sert et ce qui se passe sans ?
        explain | - | c'est quoi la différence entre un virus et un malware stp
        explain | - | a quoi sert DNS
        explain | - | Un utilisateur me demande pourquoi son navigateur affiche parfois une adresse au lieu d'un nom de site, et je veux une réponse claire. Explique-moi simplement ce que fait un serveur DNS et pourquoi on en a besoin pour naviguer.
        explain | - | peux tu m'expliquer le cloud stp je comprends rien
        explain | - | différence wifi ethernet
        explain | - | Je dois choisir entre le Wi-Fi et un câble Ethernet pour un poste fixe dans un bureau bruyant avec beaucoup d'interférences. Explique-moi les avantages et les inconvénients de chaque solution, en termes de vitesse, de stabilité et de prix.
        explain | - | qu'est ce qu'un pare feu ?
        explain | - | explique backup
        explain | - | Le chef demande pourquoi on fait des sauvegardes tous les jours alors qu'on a déjà le cloud. Explique-moi la différence entre une sauvegarde locale et une sauvegarde cloud, et ce qui se passe si l'un des deux tombe en panne.
        explain | - | c'est quoi une adresse IP stp
        explain | - | a quoi sert un proxy
        explain | - | On vient d'installer un proxy dans la société et les utilisateurs se demandent pourquoi leurs sites se chargent plus lentement le matin. Explique-moi à quoi sert un proxy, ce qu'il fait avec les requêtes, et pourquoi il peut ralentir les connexions.
        explain | - | quelle difference entre SSD et HDD ?
        explain | - | c'est quoi phishing
        explain | - | Je dois prévenir les employés sans les effrayer, alors que plusieurs mails suspects sont arrivés cette semaine. Explique-moi ce qu'est le phishing, comment le reconnaître, et quelles réflexes adopter quand on doute d'un message.
        explain | - | peux tu expliquer le mot de passe fort stp
        explain | - | a quoi sert le BIOS
        explain | - | Un technicien débutant ne sait pas pourquoi on entre dans le BIOS avant de changer un disque dur. Explique-lui simplement à quoi sert le BIOS, ce qu'on peut y modifier, et ce qu'il ne faut jamais toucher sans formation.
        explain | - | c'est quoi une licence logiciel ?
        explain | - | différence LAN WAN
        explain | - | Je prépare un petit cours interne et je dois distinguer deux réseaux que les gens confondent souvent. Explique-moi la différence entre un réseau LAN et un réseau WAN, avec un exemple concret pour chaque cas.
        explain | - | qu'est ce que le parefeu windows stp
        explain | - | explique VPN simple
        explain | - | c'est quoi le mot de passe unique ?
        explain | - | a quoi sert antivirus
        explain | - | Je dois convaincre une personne qui désactive son antivirus pour aller plus vite. Explique-moi simplement à quoi sert un antivirus, ce qu'il bloque vraiment, et ce qui peut arriver si on le coupe pendant des semaines.
        explain | - | peux tu m'expliquer les cookies stp
        explain | - | différence http https
        explain | - | On a migré le site interne en HTTPS et les utilisateurs se demandent si c'est obligatoire ou juste cosmétique. Explique-moi la différence entre HTTP et HTTPS, ce que change le chiffrement, et pourquoi on recommande HTTPS partout.
        explain | - | qu'est ce qu'un serveur stp
        explain | - | explique le wifi 5ghz
        explain | - | Le nouveau point d'accès propose deux bandes, et les gens choisissent au hasard. Explique-moi la différence entre le Wi-Fi 2,4 GHz et 5 GHz, en parlant de portée, de vitesse et d'obstacles, pour qu'on sache quand choisir l'une ou l'autre.
        - | - | plus court
        - | - | en anglais
        - | - | Impossible d'écrire sur la clé USB
        - | - | Le correcteur de Word ne marche plus
        - | - | C'est quoi cette erreur 0x80070005 ?
        - | - | Comment rédiger une signature automatique dans Outlook ?
        - | - | Comment écrire un mail à plusieurs destinataires ?
        - | - | Word n'écrit plus en gras
        - | - | L'imprimante écrit des caractères bizarres
        - | - | Je n'arrive pas à écrire un mail
        - | - | Quand j'écris un mail, Outlook plante
        - | - | Je veux écrire un mail mais Outlook se ferme
        - | - | Que veut dire l'erreur 0x80070005 ?
        - | - | Que signifie ce voyant orange sur le switch ?
        - | - | C'est quoi le problème avec l'imprimante ?
        - | - | Un message d'erreur s'affiche au démarrage
        - | - | Donne-moi la procédure pour changer un toner
        - | - | Le traducteur de Teams ne répond plus
        - | - | Traduire une page dans Edge ne marche plus
        - | - | Corrige l'erreur d'impression
        - | - | Mes mails n'arrivent plus
        - | - | Le message reste bloqué dans la boîte d'envoi
        - | - | Rédige un suivi pour le ticket 42
        - | - | Écris dans le ticket 77 que la pièce est commandée
        - | - | Résume le ticket 512
        - | - | Ajoute une solution au ticket 4512
        - | - | Que veut dire « accès refusé » sur le partage ?
        - | - | Affiche un message d'erreur au démarrage
        - | - | Mail non reçu
        - | - | Messages supprimés par erreur
        - | - | J'ai besoin d'une boîte mail partagée
        - | - | Je voudrais envoyer un mail à tous mais Outlook refuse
        - | - | Note de frais impossible à valider
        - | - | Créer une signature Outlook
        - | - | Comment fonctionne le VPN ?
        - | - | Explique-moi comment configurer Outlook
        - | - | Fais une sauvegarde du poste
        - | - | Comment traduire un document Word ?
        - | - | À quoi sert ce bouton rouge sur la baie ?
        - | - | Il me faut un écran pour le poste 12
        - | - | Propose-moi une solution pour le ticket 4512
        - | - | Prépare un poste pour un nouvel arrivant
        - | - | Le mail de confirmation n'arrive pas
        - | - | Créer une boîte partagée
        - | - | Trouve le mail de réinitialisation
        - | - | J'ai besoin de la procédure VPN
        - | - | Crée un ticket pour une panne d'imprimante
        - | - | Donne la liste des imprimantes
        - | - | Outlook affiche deux fois le même message
        - | - | Impossible de rédiger un message dans Teams
        - | - | Le bouton Répondre a disparu dans Outlook
        - | - | Réponse automatique Outlook à désactiver
        - | - | Affiche les messages d'erreur
        - | - | Mettre une annonce sur l'intranet ne marche pas
        - | - | Changer la langue du correcteur
        - | - | résumé des tickets de la semaine
        - | - | Mon mail ne s'envoie plus depuis ce matin
        - | - | Le message d'erreur s'affiche tout le temps à l'ouverture
        - | - | Comment écrire un mot de passe qui passe la politique ?
        - | - | Le texte collé dans Word disparait
        - | - | Impossible de traduire un document Word en pdf, le bouton est grisé
        - | - | Mon traducteur vocal ne reconnaît plus ma voix
        - | - | Comment corriger l'heure automatique du poste ?
        - | - | La correction automatique efface mes mots
        - | - | Comment résumer un long fichier log avec l'outil ?
        - | - | Explique pourquoi mon écran reste noir
        - | - | Que signifie ce bip répété au démarrage ?
        - | - | C'est quoi ce bruit bizarre du ventilateur ?
        - | - | À quoi sert ce voyant rouge qui clignote ?
        - | - | Quelle est la différence entre les deux ports USB ?
        - | - | L'annonce vocale de Windows ne marche plus
        - | - | Ma réponse vocale ne se lance plus
        - | - | La note collante sur l'écran ne s'affiche plus
        - | - | Comment écrire sur le tableau blanc numérique ?
        - | - | Le mail reçu est illisible, les caractères sont bizarres
        - | - | Mon message vocal n'est plus enregistré
        - | - | Comment rédiger un texte dans le bloc-notes sans qu'il plante ?
        - | - | Le texte est coupé quand j'imprime
        - | - | Impossible de traduire les menus de l'application en français
        - | - | Le correcteur orthographique souligne tout en rouge
        - | - | Comment corriger un mot de passe oublié sur le domaine ?
        - | - | Résumer le fichier de log ne donne rien, il est vide
        - | - | Explique-moi pourquoi le wifi se coupe en boucle
        - | - | Que veut dire "accès refusé" sur ce partage ?
        - | - | C'est quoi cette icône jaune sur le poste ?
        - | - | À quoi sert ce câble qui pend dans le rack ?
        - | - | Quelle est la différence entre les deux imprimantes du couloir ?
        - | - | L'annonce de la sonnette ne retentit plus
        - | - | Ma réponse automatique dans Outlook ne part plus
        - | - | La note de bas d'écran ne se ferme plus
        - | - | Comment écrire une lettre sur l'imprimante thermique ?
        - | - | Le mail de confirmation n'arrive jamais
        - | - | Mon message instantané ne part pas sur le serveur messagerie interne
        - | - | Comment rédiger un document qui ne s'enregistre pas ?
        - | - | Le texte de l'écran est flou depuis la mise à jour
        - | - | Impossible de traduire ce pdf scanné, le texte n'est pas reconnu
        - | - | Mon traducteur de l'application plante au démarrage
        - | - | Comment corriger la résolution de l'écran ?
        - | - | La correction de l'anti-virus bloque tout
        - | - | Comment résumer l'affichage en plein écran ?
        - | - | Explique comment réinitialiser le routeur sans perdre la config
        - | - | Que signifie le voyant orange sur la box ?
        - | - | C'est quoi cette fenêtre qui s'ouvre toute seule ?
        - | - | À quoi sert ce bouton sur le téléphone ?
        - | - | L'annonce météo du poste ne se met plus à jour
        - | - | Ma réponse à l'appel vocal est coupée
        - | - | La note de l'agenda ne s'imprime plus
        - | - | Comment écrire dans le fichier partagé sans conflit ?
        - | - | Le mail est bloqué en attente d'envoi
        - | - | Mon message d'erreur 404 ne s'affiche plus correctement
        - | - | Comment rédiger un fichier texte qui reste vide ?
        - | - | Le texte du reçu ne sort pas de l'imprimante de caisse
        - | - | Impossible de traduire le clavier en AZERTY, il reste en QWERTY
        - | - | Le correcteur de l'application mobile ne corrige rien
        - | - | Comment corriger un affichage décalé ?
        - | - | Résumer les données du disque ne fonctionne plus
        - | - | Explique pourquoi le son sort de l'enceinte voisine
        - | - | Que veut dire "session expirée" sur l'intranet ?
        - | - | C'est quoi ce voyant sur le chargeur ?
        - | - | À quoi sert la touche FN sur ce clavier ?
        - | - | Quelle est la différence entre ces deux câbles réseau ?
        - | - | L'annonce sonore du réveil ne se déclenche plus
        - | - | Ma réponse vocale sur le répondeur est perdue
        - | - | La note de frais ne se télécharge plus
        - | - | Comment écrire un numéro de téléphone qui ne s'enregistre pas ?
        - | - | Le mail part mais n'arrive jamais chez le destinataire
        - | - | Mon message vocal est enregistré à l'envers
        - | - | Comment rédiger un texte qui ne veut pas s'imprimer ?
        - | - | Le texte est tronqué dans l'interface web
        - | - | Impossible de traduire le site en français, le bouton ne répond plus
        - | - | Le traducteur intégré ne traduit plus les pages
        - | - | Liste tous les tickets ouverts de cette semaine
        - | - | Compte le nombre de tickets en attente
        - | - | Crée un ticket pour une imprimante en panne
        - | - | Montre-moi le ticket 123
        - | - | Modifie le statut du ticket 88 en résolu
        - | - | Quels tickets sont assignés à un technicien ?
        - | - | Ajoute un suivi au ticket 99 : intervention faite
        - | - | Affiche le matériel associé au ticket 15
        - | - | Liste les ordinateurs de l'inventaire
        - | - | Crée un nouvel équipement dans GLPI
        - | - | Change le statut du ticket 200 en en cours
        - | - | Cherche le ticket avec l'erreur de connexion
        - | - | Donne-moi le détail du ticket 301
        - | - | Compte les tickets par priorité
        - | - | Ajoute un commentaire au ticket 55
        - | - | Liste les serveurs dans GLPI
        - | - | Modifie l'utilisateur du ticket 66
        - | - | Crée un ticket de niveau 3 pour le réseau
        - | - | Montre les suivis du ticket 410
        - | - | Fermer le ticket 12 stp
        - | - | Écris dans GLPI que le poste 34 est réparé
        - | - | Rédige la description du ticket 789
        - | - | Résume tous les tickets fermés hier
        - | - | Liste les imprimantes hors service
        - | - | Ajoute du matériel au ticket 23
        - | - | Modifie la date du ticket 500
        - | - | Compte combien de tickets sont critiques
        - | - | impossible écrire clé USB
        - | - | Depuis ce matin je ne peux plus enregistrer de fichiers sur ma clé USB, le message d'erreur dit que le disque est en lecture seule. Comment faire pour remettre l'écriture, et est-ce que je risque de perdre les documents déjà dessus ?
        - | - | mon clavier ne veut plus écrire les majuscules stp
        - | - | correcteur word cassé
        - | - | Le correcteur orthographique de Word ne souligne plus les fautes depuis la mise à jour d'hier, alors que le reste du logiciel fonctionne. Comment vérifier que la langue et la correction sont bien activées, et que faire si le texte reste non corrigé ?
        - | - | c'est quoi cette erreur 0x80070005 stp
        - | - | comment rédiger signature outlook
        - | - | Je ne sais pas comment rédiger une signature automatique dans Outlook qui s'applique à tous mes mails sortants, avec mon nom, mon poste et mon téléphone. Peux-tu me guider étape par étape pour créer cette signature et la tester ?
        - | - | le mail ne s'envoie plus stp aide moi
        - | - | traduire mot dans pdf
        - | - | Un document PDF reçu ce matin contient des mots en anglais que je dois comprendre pour travailler, mais je ne peux pas les sélectionner pour les traduire. Comment faire pour traduire ce texte sans le recopier à la main, et quelle solution utiliser sur ce poste ?
        - | - | mon message part jamais dans outlook
        - | - | écris pas sur imprimante
        - | - | L'imprimante réseau ne veut plus imprimer mes documents, elle affiche un message d'erreur et la file d'attente reste bloquée. Comment vider la file et vérifier que l'écriture sur la file d'impression n'est pas bloquée par un ancien travail ?
        - | - | écran noir au démarrage stp
        - | - | écran bleu erreur
        - | - | Mon poste affiche un écran bleu avec un code d'erreur chaque fois que je lance la sauvegarde, puis il redémarre tout seul. Que signifie ce code, et quelles vérifications faire avant de penser à un disque défectueux ?
        - | - | le wifi coupe tout le temps stp
        - | - | pas de réseau poste
        - | - | Depuis le déménagement du bureau, plusieurs postes n'ont plus accès au réseau filaire, alors que le Wi-Fi fonctionne encore. Comment diagnostiquer si c'est le câble, le switch ou la configuration qui empêche la connexion ?
        - | - | comment installer un logiciel stp
        - | - | installer logiciel demande
        - | - | Je viens d'arriver et je n'ai pas les droits pour installer le logiciel dont j'ai besoin pour travailler. Comment faire pour demander une installation, et qui doit valider l'accès sur mon compte ?
        - | - | mon mot de passe marche plus stp
        - | - | mot de passe oublié
        - | - | Mon compte a été verrouillé après trois erreurs de mot de passe et je ne peux plus ouvrir ma messagerie ni le VPN. Comment déverrouiller l'accès et changer le mot de passe sans perdre mes favoris et mes réglages ?
        - | - | je peux pas imprimer stp
        - | - | imprimante hors ligne
        - | - | L'imprimante apparaît hors ligne dans la liste même quand elle est branchée et allumée, et aucun texte ne part. Comment remettre l'imprimante en ligne et vérifier que le pilote et le partage réseau sont corrects ?
        - | - | a quoi sert ce bouton rouge stp
        - | - | bouton rouge c'est quoi
        - | - | Sur le nouveau poste, il y a un bouton rouge sur le clavier dont personne ne connaît la fonction, et on craint de l'appuyer. À quoi sert ce bouton, et est-il dangereux de l'utiliser pour corriger une erreur d'impression ?
        - | - | le pc est lent comme une patate stp
        - | - | pc trop lent
        - | - | Mon ordinateur met dix minutes à démarrer et les logiciels se lancent très lentement depuis la semaine dernière. Comment vérifier si c'est le disque, la mémoire ou un logiciel qui démarre tout seul qui ralentit le poste ?
        - | - | comment faire une capture d'écran stp
        - | - | capture écran comment
        - | - | Je dois envoyer une preuve d'erreur à l'assistance mais je ne sais pas comment faire une capture d'écran qui montre la fenêtre complète. Comment faire sous Windows, et comment annoter l'image avant de l'envoyer par message ?
        - | - | mon téléphone ne se connecte pas au wifi stp
        - | - | téléphone wifi ko
        - | - | Mon téléphone voit le réseau Wi-Fi de l'entreprise mais il échoue à l'authentification à chaque tentative. Comment vérifier le certificat et le mot de passe, et à quoi peut correspondre l'erreur affichée sur l'écran ?
        - | - | impossible d'écrire sur le disque stp
        - | - | écriture disque interdite
        - | - | Le système m'indique que le disque externe est en lecture seule et impossible d'écrire dessus, alors qu'il fonctionnait hier. Comment lever cette restriction sans formater, et comment sauvegarder les données avant de corriger le problème ?
        - | - | le traducteur intégré ne marche plus stp
        - | - | traducteur windows hs
        - | - | La fonction de traduction intégrée de Windows affiche une erreur dès que je sélectionne un texte en anglais. Comment réparer le traducteur, vérifier la langue installée et tester si la traduction fonctionne de nouveau ?
        - | - | reponse mail bloquée stp
        - | - | réponse mail bloquée
        - | - | Chaque fois que j'essaie de répondre à un mail, Outlook plante et la réponse disparaît. Comment faire pour envoyer ma réponse sans perdre le fil, et comment vérifier si c'est une signature automatique qui bloque ?
        - | - | j'ai besoin d'un cable stp
        - | - | faut un cable hdmi
        - | - | Je dois brancher un projecteur sur le poste de la salle de réunion mais il manque le câble adapté et l'écran ne s'allume pas. Il me faut un câble HDMI, peux-tu me dire où le demander et comment vérifier la compatibilité avant de le brancher ?
        - | - | je veux un nouveau clavier stp
        - | - | clavier neuf demandé
        - | - | Mon clavier a des touches coincées et je dois taper tout le temps avec l'écran tactile, ce qui est pénible. J'ai besoin d'un clavier de remplacement, comment faire pour déclarer le matériel et obtenir un nouveau clavier rapidement ?
        - | - | mon accès au site interne marche plus stp
        - | - | accès site interne ko
        - | - | Je n'ai plus accès au site interne depuis le changement de mot de passe, la page affiche toujours une erreur d'authentification. Comment récupérer l'accès, vérifier que mon compte est toujours actif et que le navigateur n'est pas en cause ?
        - | - | comment faire pour exporter un fichier stp
        - | - | exporter fichier comment
        - | - | Je dois exporter un fichier au format CSV depuis le logiciel comptable mais le bouton export ne répond plus. Comment faire pour exporter correctement, et que signifie le message d'erreur qui apparaît quand je clique sur exporter ?
        - | - | l'onglet annonce ne s'ouvre pas stp
        - | - | onglet annonce hs
        - | - | Dans l'application interne, l'onglet qui contient l'annonce de maintenance ne s'ouvre plus et je ne peux pas lire la note de service. Comment accéder à cette annonce autrement, et comment corriger l'erreur qui empêche l'affichage ?
        - | - | mon message vocal ne passe pas stp
        - | - | message vocal ko
        - | - | La messagerie vocale de mon poste ne transmet plus les messages entrants, les appelants tombent sur la tonalité occupée. Comment vérifier la configuration et remettre les messages en réception, sans changer le numéro ?
        - | - | comment changer le fond d'écran stp
        - | - | changer fond écran
        - | - | ticket 42 suivi
        - | - | Le ticket 42 concerne un poste qui ne démarre plus et l'utilisateur attend une mise à jour depuis hier. Rédige un suivi pour le ticket 42 pour indiquer que le diagnostic est en cours et que le technicien revient cet après-midi.
        - | - | résume le ticket 512 stp
        - | - | liste tickets ouverts
        - | - | Je dois faire le point en fin de journée sur tout ce qui n'est pas terminé. Liste-moi les tickets ouverts assignés à mon équipe, avec leur priorité et leur dernier statut, pour préparer la réunion de demain.
        - | - | nouveau ticket stp imprimante hs
        - | - | crée ticket wifi
        - | - | Un utilisateur signale que le Wi-Fi de son étage coupe en permanence et il faut ouvrir un dossier pour le suivre. Crée un ticket dans GLPI avec le titre, la description et la priorité moyenne, et assigne-le au groupe réseau.
        - | - | écris dans le ticket 77 que la pièce est commandée stp
        - | - | statut ticket 77
        - | - | Je cherche le ticket 77 pour savoir où nous en sommes sur la commande de pièce. Donne-moi son statut actuel, le dernier suivi et la date de la prochaine action prévue, sans me lister les autres tickets.
        - | - | combien de tickets ouverts stp
        - | - | nombre tickets fermés
        - | - | Pour le rapport mensuel, j'ai besoin de chiffres précis sur le mois dernier. Compte les tickets fermés en mars et sépare-les par catégorie, puis donne-moi le total des tickets encore ouverts aujourd'hui.
        - | - | change le statut du ticket 9 stp
        - | - | fermer ticket 9
        - | - | Le problème du ticket 9 est résolu et l'utilisateur a confirmé que tout fonctionne. Modifie le statut de ce ticket pour le passer en résolu, ajoute un suivi bref indiquant la solution appliquée et prépare la clôture.
        - | - | ajoute un suivi au ticket 15 stp
        - | - | suivi ticket 15
        - | - | J'ai remplacé le disque du poste concerné par le ticket 15 et je dois tracer l'intervention. Ajoute un suivi dans GLPI décrivant le changement de matériel, le temps passé et la vérification faite après redémarrage.
        - | - | cherche le matériel du bureau stp
        - | - | matériel bureau 3
        - | - | Avant de déplacer des postes, je dois vérifier ce qui est enregistré au niveau matériel. Liste le matériel affecté au bureau 3 dans GLPI, avec les numéros de série et l'utilisateur associé, pour préparer l'inventaire.
        - | - | nouvel ordinateur dans glpi stp
        - | - | Le nouveau poste livré ce matin doit être ajouté à l'inventaire avant sa mise en service. Crée une fiche matériel dans GLPI avec la marque, le modèle et le numéro de série, et lie-la au nouvel utilisateur qui va le recevoir.
        translate draft | texte affiché | en anglais
        translate draft | texte affiché | Traduis-le en anglais
        translate draft | texte affiché | et en espagnol ?
        translate draft | texte affiché | mets-le en anglais
        change draft | texte affiché | plus court
        change draft | texte affiché | Plus poli stp
        change draft | texte affiché | en deux phrases
        change draft | texte affiché | Ajoute que le serveur redémarrera à 14 h
        change draft | texte affiché | enlève la dernière phrase
        change draft | texte affiché | refais-le
        change draft | texte affiché | Une autre version
        change draft | texte affiché | remplace demain par lundi
        change draft | texte affiché | mets-le en trois lignes
        change draft | texte affiché | sans le vouvoiement
        change draft | texte affiché | fais plus simple
        change draft | texte affiché | raccourcis
        change draft | texte affiché | c'est trop long
        change draft | texte affiché | signe avec Le support informatique
        change draft | texte affiché | Corrige ce texte
        change draft | texte affiché | rends-le plus chaleureux
        - | texte affiché | Plus de réseau au 3ème étage depuis 10h15
        - | texte affiché | Le VPN coupe toutes les dix minutes
        - | texte affiché | Ajoute un suivi : pièce commandée
        - | texte affiché | ça ne marche toujours pas
        - | texte affiché | Mon écran reste noir
        - | texte affiché | merci
        - | texte affiché | Supprimer un profil Windows corrompu
        - | texte affiché | Remplacer le toner du copieur
        - | texte affiché | Plus moyen d'imprimer
        - | texte affiché | Moins de papier dans le bac 2
        - | texte affiché | En anglais, ça ne marche pas
        - | texte affiché | En français l’application ne démarre plus
        translate draft | texte affiché | et en espagnol
        """;

    internal static int Check()
    {
        List<string> wrong = [];
        var count = 0;
        foreach (var line in Lines.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0))
        {
            var parts = line.Split(" | ", 3);
            var message = parts[2].Replace('⏎', '\n');
            var read = TextRequest.Read(message, parts[1] != "-");
            var seen = read is null ? "-" : read.Kind + (read.Steps ? " steps" : "") + (read.Lacks ? " lacks" : "") + (read.OfDraft ? " draft" : "");
            if (seen != parts[0]) wrong.Add($"attendu {parts[0]}, lu {seen} : {parts[2]}");
            // What speaks to the memory of the assistant never gets here.
            if (read is not null && RelaisMemoryCommand.Read(message) is not null) wrong.Add("pris par la mémoire : " + parts[2]);
            count++;
        }
        foreach (var (title, message, same, near) in new[]
        {
            ("À quoi sert un VPN", "C'est quoi un VPN ?", true, true), ("Différence entre Cc et Cci", "Quelle différence entre Cc et Cci dans un mail ?", false, true),
            ("À quoi sert un VPN", "C'est quoi un VLAN ?", false, false), ("Imprimer recto verso", "Explique l'impression recto verso", false, false)
        })
            if (TextRequest.Explained(title, message) != (same, near)) wrong.Add($"fiche « {title} » pour « {message} » : {TextRequest.Explained(title, message)}");
        return wrong.Count == 0 ? count : throw new InvalidOperationException($"{wrong.Count} message(s) sur {count} mal compris :\n" + string.Join('\n', wrong));
    }
}
