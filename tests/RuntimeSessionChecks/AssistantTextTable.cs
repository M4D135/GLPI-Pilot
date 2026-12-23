using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>What a technician's message asks the model alone: a text to write, to translate or to change, a notion to explain, or none of them (-).
/// Most of these sentences were written without knowing how they are read. ⏎ is a new line.</summary>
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
        write | - | Bienvenue aux nouveaux, fais une version courte
        write | - | On change de salle demain, prépare un brouillon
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
        write | - | Il vient de prendre congé, faut prévenir les clients, rédige un mail d'absence propre
        write | - | Suite réunion hier, il faut envoyer le compte-rendu à tout le monde, prépare ça
        write | - | Nouveau tél de permanence, mets ça en annonce pour tout le personnel
        write | - | Besoin d'un SMS pour dire que la réunion de 14h est reportée, écris court
        write | - | Client pas encore répondu depuis mardi, prépare une relance polie
        write steps | - | On ouvre une nouvelle procédure de sauvegarde, rédige la version à valider
        write | - | Message à afficher sur les écrans d'accueil ce week-end, formule simple
        write | - | Faut prévenir les stagiaires du mot de passe temporaire, prépare un mail clair
        write | - | Note interne : rappel des horaires d'ouverture du helpdesk, rédige-la
        write | - | Réponse à un fournisseur qui demande un devis urgent, prépare un brouillon
        write | - | Il part en télétravail demain, annonce ça aux collègues concernés
        write | - | Besoin d'un texte pour refuser une demande de congés, rédige sans être sec
        write | - | Mail de bienvenue pour les nouveaux arrivants, prépare une version courte
        write | - | Suite à la panne hier, il faut rassurer les équipes, écris un message
        write steps | - | Procédure de demande de matériel, mets ça en note propre à diffuser
        write | - | Relance pour le retour du badge perdu, rédige quelque chose de direct
        write | - | Annonce de la maintenance dimanche soir, prépare le mail à envoyer
        write | - | SMS collectif pour l'annulation de la formation, écris-le vite
        write | - | Réponse à un utilisateur qui demande plus de droits, prépare une réponse neutre
        write | - | Note pour le tableau d'affichage : changement de salle de réunion, rédige
        write | - | redige un mail pour dire que la salle de pause sera fermée demain pour travaux
        write | - | ecrire un message a l'utilisateur pour lui dire de redémarrer son poste
        write | - | rédige une annonce pour l'arrêt de l'imprimante du 3e étage
        write steps | - | fais-moi une procédure simple pour changer un mot de passe
        write | - | rédige un sms pour prévenir que la réunion est reportée
        write | - | écris une note interne sur la nouvelle règle des mots de passe
        write | - | rédige une réponse pour un utilisateur qui demande une augmentation de quota
        write | - | fais un mail de relance pour un ticket toujours ouvert
        write | - | rédige un message pour informer que le vpn tombe ce soir de 22h à 23h
        write | - | ecrit une annonce courte pour la coupure réseau de vendredi
        write | - | pour demain matin, rédige un mail aux utilisateurs sur la maintenance planifiée
        write | - | j'ai une réunion à annuler, ecris-moi un message poli pour prévenir tout le monde
        write | - | concernant l'imprimante, rédige une annonce pour dire qu'elle est hors service
        write | - | il faut prévenir les gens, fais un sms sur le changement d'horaire
        write | - | pour le nouveau stagiaire, rédige une note d'accueil avec les accès de base
        write | - | suite à la panne hier, ecris une réponse pour expliquer aux utilisateurs
        write steps | - | j'ai besoin d'un texte, rédige une procédure pour installer le navigateur
        write | - | pour les absents, fais un mail de relance sur le point sécurité de ce matin
        write | - | urgent, rédige une annonce pour le retard de livraison des postes
        write | - | le chef veut un document, ecrit une note sur la sauvegarde hebdomadaire
        write | - | la salle 204 est fermée pour travaux demain, rédige un mail pour prévenir tout le monde
        write | - | l'utilisateur attend une réponse depuis ce matin, écris un message pour dire qu'on s'occupe de son poste
        write | - | il faut annoncer la maintenance du serveur de fichiers, fais une annonce pour les utilisateurs
        write steps | - | je dois expliquer comment réinitialiser le badge, rédige une procédure simple
        write | - | la réunion de 14h est annulée, écris un sms pour prévenir les participants
        write | - | nouveau mot de passe obligatoire pour tous, rédige une note interne pour le service
        write | - | l'utilisateur demande un accès au dossier compta, écris une réponse pour dire que c'est en cours
        write | - | le ticket client est resté sans réponse deux jours, fais une relance par mail
        write | - | le wifi du rez-de-chaussée tombe ce soir, rédige un message pour informer les gens
        write | - | je dois laisser une trace écrite, rédige une note sur l'incident d'hier
        write | - | rédige un mail pour prévenir que la messagerie sera coupée ce soir
        write | - | il faut un message pour dire à l'équipe de ne pas éteindre les pc avant 18h, rédige ça
        write | - | prépare une annonce pour l'intranet sur la nouvelle procédure de connexion
        write | - | rédige une note rapide pour expliquer aux stagiaires comment ouvrir un ticket
        write | - | un sms de relance pour un technicien absent depuis ce matin, tu peux rédiger ?
        write | - | écris moi une réponse polie pour refuser un accès supplémentaire
        write | - | prépare un mail de bienvenue pour un nouvel arrivant en informatique
        write steps | - | rédige une procédure simple pour réinitialiser son mot de passe
        write | - | faut un message court pour dire que la salle de réunion est fermée, rédige
        write | - | prépare une relance pour un fournisseur qui n'a pas répondu depuis lundi
        write | - | rédige un mail pour annoncer la maintenance du serveur ce week-end
        write | - | écris une note à coller sur les postes : pensez à sauvegarder vos fichiers
        write | - | prépare un texte pour prévenir les usagers de la coupure wifi prévue
        write | - | rédige une réponse pour dire que la demande est en cours de traitement
        write | - | il me faut un mail d'excuse pour un retard de livraison de matériel
        write | - | prépare une annonce courte pour la réunion de lundi matin
        write | - | rédige un sms pour rappeler le rendez-vous technique de cet après-midi
        write | - | écris un message pour demander à l'utilisateur de tester la nouvelle appli
        write steps | - | prépare une procédure écrite pour brancher un écran externe
        write | - | rédige un mail pour informer qu'un poste va être remplacé demain
        write | - | il faut rédiger une note de service sur l'utilisation du VPN en télétravail
        write | - | prépare une réponse pour un utilisateur qui demande un logiciel non autorisé
        write | - | écris un mail de remerciement après une intervention sur site
        write | - | rédige une annonce pour rappeler la fin des congés du support
        write | - | prépare un message pour prévenir d'un bug connu sur l'imprimante du 2e étage
        write | - | rédige une relance gentille pour un ticket resté sans réponse
        write steps | - | écris une procédure pour créer un compte invité temporaire
        write | - | prépare un mail pour demander des accès à un dossier partagé
        write | - | rédige un petit texte pour expliquer aux gens de ne pas cliquer sur les liens bizarres
        write | - | il me faut un sms pour prévenir que l'intervention est décalée à demain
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
        translate | - | Ce message, traduis-le en anglais : attention, sauvegarde en cours
        translate | - | La coupure est à 12:30, traduis en anglais
        translate | - | Votre poste sera redémarré ce soir, traduis en anglais
        translate | - | Traduction de ce mail reçu en espagnol : gracias por todo
        translate | - | La traduction de ce message en anglais stp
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
        translate | - | Il m'a envoyé ça en anglais : "Your license expires next week", traduis-moi ça svp
        translate | - | Texte reçu du support : "Please restart the service", mets ça en français
        translate | - | Elle me demande en espagnol : "Necesito ayuda con mi cuenta", traduis
        translate | - | Message en allemand copié tel quel : "Der Drucker ist offline", donne la traduction
        translate | - | Voici l'erreur en anglais "Access denied for this user", traduis en français
        translate | - | Il dit en italien : "Non riesco ad aprire il file", traduis-moi
        translate | - | Note en portugais : "A rede está instável", traduis ça
        translate | - | Reçu en anglais : "We will contact you shortly", traduis en français stp
        translate | - | Phrase en néerlandais : "De update is voltooid", traduis
        translate | - | Ce mail est en espagnol : "Gracias por su mensaje", traduis en français
        translate | - | traduis en anglais : "votre poste va redémarrer dans quelques minutes"
        translate | - | traduire en espagnol ce message : merci de patienter pendant la mise à jour
        translate | - | traduis ça en anglais please : le réseau est indisponible
        translate | - | translate en français : your session has expired, please log in again
        translate | - | traduis en allemand : bienvenue sur le nouveau poste
        translate | - | ce texte en anglais, traduis-le : "la maintenance est terminée, vous pouvez vous reconnecter"
        translate | - | j'ai reçu ça en anglais, traduis en français : please restart your computer
        translate | - | pour l'utilisateur, traduis en espagnol : votre mot de passe expire demain
        translate | - | ce message, traduis-le en anglais : attention, sauvegarde en cours
        translate | - | le client a écrit en allemand, traduis en français : ich kann mich nicht anmelden
        translate | - | "your printer is out of paper" , traduis ça en français
        translate | - | merci de bien vouloir patienter , traduis en anglais
        translate | - | "el servidor no responde" , traduis en français
        translate | - | votre demande est en cours de traitement , traduis en espagnol
        translate | - | "network cable unplugged" , traduis en français
        translate | - | traduit "your session has expired, please log in again" en français
        translate | - | en anglais, cette phrase : merci de patienter pendant la mise à jour
        translate | - | traduit en français : "the printer is out of paper"
        translate | - | "please contact your system administrator" en français svp
        translate | - | traduit cette phrase en anglais : le poste ne démarre plus
        translate | - | en français stp : "connection failed, check your network"
        translate | - | traduit en anglais : bonjour, je rencontre un problème avec mon pc
        translate | - | "password must contain at least 8 characters" traduit en français
        translate | - | traduit en français ce message : "update available, restart required"
        translate | - | en anglais : votre demande a bien été reçue
        translate | - | traduit "access denied" en français
        translate | - | en français : "please wait while the system restarts"
        translate | - | traduit en anglais : l'imprimante ne répond plus depuis ce matin
        translate | - | "your password will expire in 7 days" en français svp
        translate | - | traduit en anglais cette phrase : merci de redémarrer votre poste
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
        change | - | Brouillon : "Je suis débordé, rappelez demain", résume
        change | - | Texte : "Votre poste est prêt", raccourcis-le
        change | - | Il écrit "Votre poste est prêt", reformule ça
        change | - | Ce mail, corrige-le : bonjour, votre poste est pret
        change | - | Ce mail n'est pas clair, corrige-le : "bonjour, votre poste est la"
        change | - | "Bonjour, votre poste est pret", corrige ça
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
        change lacks | - | L'utilisateur a copié une longue procédure depuis un site externe et il me la demande en version courte. Reprends ce texte, raccourcis-le et garde uniquement les étapes qu'il doit faire, dans l'ordre.
        change | - | Il a écrit au client : "Vous devez tout recommencer de zéro, c'est normal", rends ça plus poli
        change | - | Brouillon trop long : "Bonjour, suite à votre demande concernant le poste, nous avons vérifié plusieurs choses sans succès", raccourcis
        change | - | Sa phrase : "Le système bug, on ne peut rien faire", reformule proprement
        change | - | Texte à corriger : "Merci pour votre mail, je regarde sa quand j'ai le temps", corrige les fautes
        change | - | Il veut envoyer : "Impossible de vous aider sans plus d'infos", rends ça plus gentil
        change | - | Phrase à reprendre : "Tout est cassé depuis ce matin, personne ne travaille", reformule calmement
        change | - | Brouillon : "Je suis débordé, appelez plus tard", raccourcis et corrige le ton
        change | - | Voici son texte : "Votre demande a été prise en compte, merci", corrige et améliore
        change | - | Phrase mal écrite : "Le wifi ne marche pas chez moi depuis hier soir", reformule en français correct
        change | - | Il a tapé : "On a perdu vos données, contactez le support", rends ça moins brutal
        change | - | corrige ce texte : "je suis desole pour la panne, on regarde ca le plus vite possible"
        change | - | reformule ça plus poliment : "ce n'est pas de notre faute, le serveur était down"
        change | - | raccourcis ce mail : bonjour, je vous écris pour vous informer que la maintenance aura lieu demain entre 22h et minuit, merci de sauvegarder vos fichiers avant, cordialement
        change | - | rends ce texte plus clair : "le poste est lent a cause du disque plein et des appli qui tournent en fond"
        change | - | corrige l'orthographe de : "merci de redémarer votre poste et de nous dire si sa marche"
        change | - | ce brouillon, corrige-le : "bonjour, suite a votre demande, nous avons remis en place votre accès ce matin"
        change | - | je veux reformuler ça, rends-le plus poli : "arrête de spammer le support, fais une demande propre"
        change | - | ce texte est trop long, raccourcis-le : "l'utilisateur signale que depuis hier il ne peut plus ouvrir ses documents partagés et que tout est très lent au démarrage"
        change | - | pour l'envoyer, reformule ça : "le technicien est passé, il a changé le câble, tout devrait être ok"
        change | - | ce mail, rends-le plus professionnel : "salut, on a fait la mise à jour, si y'a un problème dis le"
        change | - | "je suis desole, le serveur etait en panne, on a tout réparé" , corrige ça
        change | - | "merci de patienter, nous traitons votre demande dans les plus brefs délais" , reformule ça plus court
        change | - | "l'accès a été réinitialisé, merci de changer votre mot de passe" , rends ça plus poli
        change | - | "bonjour, votre poste sera redémarré ce soir pour maintenance" , corrige l'orthographe
        change | - | "suite a votre appel, nous avons vérifié le réseau" , reformule ça en plus clair
        change | - | reprends ce brouillon et corrige les fautes : "je ne sais pas pourquoi le pc plante tout le temps"
        change | - | reformule ça plus clairement : "en gros le wifi marche pas chez moi depuis hier"
        change | - | raccourcis ce texte svp : "bonjour je vous contacte car depuis ce matin je n'arrive plus à ouvrir mes documents et je ne comprends pas ce qui se passe"
        change | - | rends ce mail plus poli : "donnez moi accès tout de suite sinon je peux pas travailler"
        change | - | corrige cette phrase : "le poste et mort apres la mise a jour"
        change | - | reformule en plus pro : "le truc bug encore, regardez"
        change | - | raccourcis ça : "je voulais vous dire que l'imprimante du bureau ne fonctionne plus et que plusieurs personnes sont bloquées"
        change | - | corrige et améliore : "merci de me dire quoi faire pour mon mot de passe"
        change | - | reformule ça pour un mail officiel : "on peut pas accéder au dossier, c'est urgent"
        change | - | rends ce texte plus clair : "le réseau rame depuis ce matin et tout est lent"
        change | - | corrige les fautes de ce message : "je n'arrive plus a me connecter au vpn depuis hier soir"
        change | - | raccourcis cette phrase : "suite à la maintenance de la nuit dernière, plusieurs utilisateurs signalent des lenteurs"
        change | - | reformule plus poliment : "vous avez oublié de me répondre, je répète ma demande"
        change | - | corrige ça svp : "le logiciel se ferme tout seul sans raison apparente"
        change | - | rends ce brouillon plus propre : "bonjour, j'ai un souci avec mon écran qui s'éteint tout seul"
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
        explain | - | On entend parler de zero trust, explique ce que c'est
        explain | - | On me parle de VLAN, explique-moi ce que c'est
        explain | - | Je connais pas trop, explique-moi c'est quoi un proxy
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
        explain | - | Bon, je sais plus trop, explique-moi ce que c'est un serveur en simple
        explain | - | Différence entre RAM et disque dur, quelqu'un peut m'expliquer ?
        explain | - | C'est quoi exactement un pare-feu, on m'en parle partout
        explain | - | Qu'est-ce qu'une sauvegarde incrémentielle par rapport à une complète ?
        explain | - | DNS ça sert à quoi au juste, explique simplement
        explain | - | Différence entre un antivirus et un anti-malware, explique
        explain | - | Qu'est-ce qu'un VPN et à quoi il sert vraiment ?
        explain | - | HTTPS vs HTTP, explique la différence
        explain | - | C'est quoi un cookie, et pourquoi on en voit partout ?
        explain | - | Explique-moi ce qu'est un hyperviseur en clair
        explain | - | Différence entre RAM vive et stockage SSD, explique
        explain | - | Qu'est-ce qu'un certificat SSL, et pourquoi le cadenas ?
        explain | - | Explique la notion de bande passante sans formule compliquée
        explain | - | C'est quoi une clé SSH, explique simplement
        explain | - | Différence entre logiciel propriétaire et open source, explique
        explain | - | Qu'est-ce qu'un phishing, donne l'explication de base
        explain | - | Explique-moi ce qu'est un conteneur Docker en langage simple
        explain | - | Différence entre intranet et extranet, explique
        explain | - | C'est quoi l'authentification à deux facteurs, explique
        explain | - | explique-moi ce qu'est un pare-feu en simple
        explain | - | explique c'est quoi un dns et à quoi ça sert
        explain | - | explique-moi la différence entre ram et disque dur
        explain | - | explique ce qu'est un certificat ssl
        explain | - | explique-moi comment marche le wifi en gros
        explain | - | explique c'est quoi une adresse ip
        explain | - | explique-moi la différence entre un virus et un ransomware
        explain | - | je veux comprendre, explique-moi ce qu'est une sauvegarde incrémentale
        explain | - | pour un utilisateur, explique-moi ce qu'est un cookie
        explain | - | j'ai une question de base, explique-moi ce qu'est le cloud
        explain | - | on parle de latence, explique-moi ce que ça veut dire
        explain | - | je ne sais pas, explique-moi ce qu'est un vlan
        explain | - | pour expliquer à un collègue, explique ce qu'est un proxy
        explain | - | j'ai besoin de comprendre, explique-moi ce qu'est une clé publique
        explain | - | on parle de phishing tout le temps, explique ce que c'est
        explain | - | les gens confondent tout, explique la différence entre logiciel et système
        explain | - | je dois expliquer à un non technicien, explique ce qu'est un serveur
        explain | - | on dit que le poste est en cache, explique-moi ce que ça veut dire
        explain | - | explique moi comment marche le VPN en gros
        explain | - | c'est quoi la différence entre un disque dur et un SSD ?
        explain | - | explique la notion de DNS svp, sans trop de technicité
        explain | - | qu'est ce qu'un pare-feu exactement ?
        explain | - | explique comment marche le cloud, c'est quoi concrètement
        explain | - | c'est quoi la différence entre wifi 5ghz et 2.4ghz ?
        explain | - | explique moi ce qu'est une adresse IP
        explain | - | qu'est ce que le phishing, tu peux m'expliquer ?
        explain | - | explique la différence entre un virus et un malware
        explain | - | c'est quoi un proxy, explique en simple
        explain | - | explique comment fonctionne une sauvegarde automatique
        explain | - | qu'est ce que le MFA, et à quoi ça sert ?
        explain | - | explique la notion de bande passante
        explain | - | c'est quoi la différence entre un navigateur et un moteur de recherche ?
        explain | - | explique moi ce qu'est un certificat SSL
        explain | - | qu'est ce que le routage réseau, en gros ?
        explain | - | explique la différence entre RAM et stockage
        explain | - | c'est quoi un phishing par sms, explique
        explain | - | explique comment marche la fibre optique
        explain | - | qu'est ce qu'un hyperviseur, tu peux expliquer ?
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
        - | - | Le scanner envoie des pages vides, corrige ça
        - | - | Outlook est en anglais, remets-le en français
        - | - | Le clavier est passé en anglais, mets-le en français
        - | - | Windows est en anglais, passe-le en français
        - | - | Word affiche "document verrouillé", corrige ça
        - | - | L'utilisateur dit : "mon écran est tout noir", résume le problème
        - | - | Le site affiche "Service Unavailable", traduis et dis-moi quoi faire
        - | - | Le message "Your disk is full" s'affiche, que veut dire ce message ?
        - | - | Elle a reçu "Mailbox full", corrige
        - | - | Le client a écrit : "plus de réseau depuis midi", trouve la cause
        - | - | Session bloquée, rends-la plus rapide
        - | - | Le PC rame, rends-le plus rapide
        - | - | L'affichage est trop petit, mets-le en plus grand
        - | - | Le texte est trop petit dans Teams, mets-le plus grand
        - | - | La police est trop petite dans Outlook, mets ça plus gros
        - | - | Le son est trop fort, mets-le moins fort
        - | - | Imprimante lente, simplifie la configuration
        - | - | Le tableau croisé est faux, reprends-le
        - | - | Excel arrondit mal, corrige la formule
        - | - | Il m'a dit "ça marche plus depuis la mise à jour", explique-moi quoi faire
        - | - | Fichier corrompu, propose une version antérieure
        - | - | Le document est perdu, retrouve une version
        - | - | Mon fichier est écrasé, donne une version précédente
        - | - | Le client a rappelé, rédige un suivi
        - | - | Le câble est changé, écris-le dans le ticket
        - | - | Intervention finie, rédige la solution
        - | - | La pièce est commandée, mets ça en suivi
        - | - | C'est réglé, mets ça en note dans le ticket
        - | - | Le pilote est trop vieux, mets-le à jour
        - | - | Le compte est verrouillé, passe-le en actif
        - | - | Le mode est en sombre, mets-le en clair
        - | - | L'heure est fausse, mets-la en 24 h
        - | - | Le PDF est en paysage, mets-le en portrait
        - | - | Le wifi coupe, explique-moi
        - | - | L'écran clignote, explique simplement
        - | - | Pourquoi le PC redémarre, explique-moi
        - | - | Le micro ne marche pas, explique la différence avec hier
        - | - | Le poste est en DHCP, mets-le en IP fixe
        - | - | Le téléphone est en espagnol, mets-le en français
        - | - | Le correcteur est en anglais, passe-le en français
        - | - | Les menus sont en allemand, remets tout en français
        - | - | Le partage est en lecture seule, passe-le en écriture
        - | - | La boîte mail est pleine, fais une version allégée
        - | - | La sauvegarde est vieille, fais une nouvelle version
        - | - | Le PowerPoint plante, propose une version compatible
        - | - | Il dit "mon mail est parti deux fois", corrige
        - | - | Le bandeau dit "Licence expirée", raccourcis la procédure
        - | - | Outlook est en anglais, traduis
        - | - | Le menu est passé en anglais, traduis-le en français
        - | - | La traduction de l'interface ne marche plus
        - | - | la traduction automatique de Teams affiche n'importe quoi
        - | - | Le traducteur plante, corrige ça : écran blanc
        - | - | Le PC rame, rends-le plus rapide : il met 10 minutes à démarrer
        - | - | Word est lent, simplifie : trop de modules
        - | - | Le site est en panne, reformule la règle du pare-feu : port 443 bloqué
        - | - | L'imprimante boucle, corrige : elle répète la même page
        - | - | Le voyant est orange, explique-moi ce que ça veut dire
        - | - | Mon PC est infecté, explique-moi ce que ça veut dire
        - | - | On me dit que mon compte est bloqué, explique-moi ce que ça veut dire
        - | - | On me dit que la session a expiré, explique-moi quoi faire
        - | - | Je ne sais pas, explique-moi comment réparer mon écran
        - | - | Je ne comprends pas cette erreur, explique-moi
        - | - | L'utilisateur dit que ça coupe, explique-moi comment ça marche
        - | - | Le poste est hors domaine, explique-moi comment le remettre
        - | - | Le partage réseau, explique-moi pourquoi il est vide
        - | - | Le serveur est arrêté, traduis l'erreur et règle le problème
        - | - | Erreur 1603, traduis et dis-moi comment réparer
        - | - | "Erreur d'accès au disque", corrige ça
        - | - | "Disk boot failure", corrige
        - | - | "Votre session a expiré", corrige ça
        - | - | Le badge ne passe pas, corrige-le : lecteur du hall
        - | - | Ticket 42, traduis le suivi
        - | - | Le ticket 12 est en anglais, traduis-le
        - | - | La licence est expirée, mets-la à jour : Office 2019
        - | - | La file est bloquée, raccourcis-la : 40 documents en attente
        - | - | Le document est bloqué, corrige-le : accès refusé au partage
        - | - | Le menu affiche "File not found" en anglais
        - | - | Word est en anglais : comment le changer
        - | - | Interface en anglais : remettre le français
        - | - | En anglais depuis ce matin
        - | - | L'écran dit "Please wait" en anglais, le poste est figé
        - | - | La version pro de Windows : clé refusée
        - | - | Simplement : le wifi coupe
        - | - | La page est vide, corrige : je vois rien
        - | - | "Je vois rien à l'écran", corrige ça
        - | - | "On n'arrive plus à imprimer", corrige
        - | - | Message au démarrage : "Boot device not found"
        - | - | Message à l'ouverture de session : profil temporaire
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
        - | - | Elle dit : "Mon écran reste noir au démarrage"
        - | - | Sur l'écran ça affiche : "No bootable device found"
        - | - | Il me répète : "Le mot de passe ne passe plus"
        - | - | Message affiché : "Échec de connexion au serveur"
        - | - | Elle dit qu'elle voit : "Erreur 0x80070057"
        - | - | Il m'a dit : "Le clavier ne répond plus du tout"
        - | - | À l'écran : "Windows n'a pas pu démarrer"
        - | - | Utilisateur dit : "Internet va hyper lent depuis ce matin"
        - | - | Fenêtre pop-up : "Impossible de se connecter au disque réseau"
        - | - | Il répète : "Ça plante dès que j'ouvre Excel"
        - | - | Sur l'écran ça écrit : "Disk boot failure"
        - | - | Elle dit : "Mon imprimante affiche erreur papier alors qu'il y en a"
        - | - | Message : "Accès refusé à ce dossier partagé"
        - | - | Il dit : "Le son ne sort plus de l'ordinateur"
        - | - | Écran figé sur : "Veuillez patienter..."
        - | - | Elle m'a envoyé : "Outlook se ferme tout seul"
        - | - | Affichage : "Connexion VPN interrompue"
        - | - | Il dit : "Mon portable ne charge plus"
        - | - | Message d'erreur : "Code 43 périphérique inconnu"
        - | - | Elle dit : "La caméra ne s'allume plus en réunion"
        - | - | À l'écran : "Session expirée, reconnectez-vous"
        - | - | Il répète : "Le Wi-Fi se coupe toutes les cinq minutes"
        - | - | Fenêtre : "Fichier introuvable C:\données\rapport.xlsx"
        - | - | Elle dit : "Je ne peux plus imprimer en couleur"
        - | - | Message : "Serveur DNS introuvable"
        - | - | Il dit : "La souris rame et se déconnecte"
        - | - | Écran bleu avec : "CRITICAL_PROCESS_DIED"
        - | - | Elle dit : "Mon dossier partagé a disparu"
        - | - | Affichage au boot : "PXE-E53 : No bootable device"
        - | - | Il m'a dit : "Le disque fait un bruit bizarre"
        - | - | Message : "Impossible d'ouvrir cette pièce jointe"
        - | - | Elle dit : "L'heure de l'ordinateur est toujours fausse"
        - | - | À l'écran : "Mise à jour en échec, code 0x80070422"
        - | - | Il dit : "Mon casque Bluetooth ne se connecte plus"
        - | - | Fenêtre d'erreur : "Permission denied"
        - | - | Elle répète : "Ça me dit que le disque est plein"
        - | - | Message au démarrage : "SMART Failure Predicted"
        - | - | Il dit : "Je ne peux plus ouvrir le navigateur"
        - | - | Écran : "No signal" sur le moniteur
        - | - | Elle dit : "Le scanner ne trouve plus l'imprimante"
        - | - | Fais voir pourquoi le poste de l'étage 3 ne veut plus démarrer
        - | - | Donne-moi la marche à suivre pour réinitialiser un compte
        - | - | Explique pourquoi l'écran reste noir après la mise à jour
        - | - | Propose une solution pour le réseau qui coupe en fin de journée
        - | - | Prépare un poste neuf avec les logiciels habituels
        - | - | Vérifie pourquoi l'imprimante réseau est hors ligne
        - | - | Réinitialise le mot de passe de l'utilisateur bloqué
        - | - | Donne-moi la procédure pour installer le pilote manquant
        - | - | Fais un diagnostic sur le PC qui rame depuis hier
        - | - | Explique comment réparer le démarrage qui boucle
        - | - | Propose une solution au disque qui fait des bruits suspects
        - | - | Prépare la salle de réunion pour la visioconférence de demain
        - | - | Configure le nouveau poste sur le domaine
        - | - | Donne-moi les étapes pour migrer les favoris d'un poste à l'autre
        - | - | Fais voir si le serveur de fichiers répond encore
        - | - | Explique pourquoi les postes ne voient plus le partage
        - | - | Propose une solution pour le VPN qui ne se connecte plus
        - | - | Réinstalle le système sur le poste qui plante sans arrêt
        - | - | Donne-moi la marche à suivre pour changer un disque défectueux
        - | - | Fais un test de débit sur la liaison de l'antenne
        - | - | Explique comment brancher correctement le second écran
        - | - | Propose une solution pour la borne Wi-Fi qui tombe en panne
        - | - | Prépare un nouvel accès réseau pour le local technique
        - | - | Vérifie la configuration réseau du poste qui ping pas
        - | - | Donne-moi les étapes pour restaurer une sauvegarde de test
        - | - | Fais voir ce qui bloque l'installation du logiciel métier
        - | - | Explique pourquoi le BIOS ne détecte plus le SSD
        - | - | Propose une solution pour les postes qui redémarrent tout seuls
        - | - | Répare la connexion du scanner au réseau local
        - | - | Donne-moi la procédure pour désinstaller la mise à jour fautive
        - | - | Sa messagerie est pleine et il ne peut plus envoyer de mail
        - | - | La signature de mail s'affiche mal, le logo est coupé
        - | - | Le modèle Word perd la mise en forme quand on l'enregistre
        - | - | Le publipostage envoie la même adresse à tout le monde
        - | - | La page web ne veut pas se traduire automatiquement dans le navigateur
        - | - | La dictée vocale en français comprend mal les noms propres
        - | - | Le correcteur orthographique souligne tout en rouge dans Word
        - | - | Ses mails arrivent en double dans la messagerie
        - | - | La signature de mail n'apparaît plus dans les réponses
        - | - | Le modèle Word par défaut a disparu du dossier
        - | - | Le publipostage Word met les codes au lieu des prénoms
        - | - | La traduction de page bloque le navigateur pendant le chargement
        - | - | La dictée ne démarre plus dans l'application de traitement de texte
        - | - | Le correcteur de la messagerie ne détecte plus les fautes
        - | - | Le dossier envoyé de sa messagerie est toujours vide
        - | - | La signature de mail est en anglais alors qu'elle doit être en français
        - | - | Le modèle Word met tout en italique dès l'ouverture
        - | - | Le publipostage saute les lignes de l'annuaire
        - | - | La page traduite affiche du texte incompréhensible
        - | - | La dictée vocale envoie des espaces partout
        - | - | Le correcteur orthographique de Word est désactivé
        - | - | Il ne peut plus ouvrir ses anciens mails dans la messagerie
        - | - | La signature de mail affiche l'ancien numéro de téléphone
        - | - | Le modèle Word ne garde pas les marges demandées
        - | - | Le publipostage envoie les mails à des adresses test
        - | - | La traduction automatique de page donne des résultats bizarres
        - | - | La dictée confond les chiffres et les lettres
        - | - | Le correcteur grammaire de la messagerie plante à l'envoi
        - | - | Sa messagerie se déconnecte dès qu'il change de réseau
        - | - | Le modèle Word partagé est en lecture seule pour tout le monde
        - | - | PC ne démarre plus ?
        - | - | Imprimante étage 2 en panne ?
        - | - | Wi-Fi coupé salle réunion ?
        - | - | Écran noir après démarrage ?
        - | - | Mot de passe refusé ce matin ?
        - | - | Outlook plante à l'ouverture ?
        - | - | Disque plein poste compta ?
        - | - | VPN ne connecte plus ?
        - | - | Son coupé sur le portable ?
        - | - | Clavier ne répond plus ?
        - | - | Dossier partagé introuvable ?
        - | - | Batterie ne charge plus ?
        - | - | Caméra coupée en visio ?
        - | - | Mise à jour bloquée à 50% ?
        - | - | Réseau lent depuis hier ?
        - | - | Souris Bluetooth déconnectée ?
        - | - | Moniteur sans signal ?
        - | - | Scanner hors ligne ?
        - | - | Navigateur ne s'ouvre plus ?
        - | - | Accès refusé dossier serveur ?
        - | - | Dans GLPI, y a combien de tickets ouverts en ce moment ?
        - | - | Liste-moi les tickets assignés à l'équipe support cette semaine
        - | - | Crée un ticket pour le PC qui ne démarre plus au premier étage
        - | - | Change le statut du ticket de l'imprimante en résolu
        - | - | Dans GLPI, ajoute un suivi sur le ticket du VPN en panne
        - | - | Affiche le matériel associé à ce poste, dans GLPI
        - | - | Combien de tickets en attente depuis plus de 3 jours dans GLPI ?
        - | - | Crée un nouveau ticket pour un utilisateur sans accès au partage
        - | - | Modifie la priorité du ticket de la messagerie, mets-la en haute
        - | - | Liste les tickets fermés hier dans GLPI
        - | - | Dans GLPI, ajoute un commentaire au ticket ouvert ce matin
        - | - | Crée un ticket matériel pour l'écran cassé du bureau 12
        - | - | Change l'utilisateur demandeur sur ce ticket GLPI
        - | - | Affiche tous les tickets en cours pour ce service
        - | - | Dans GLPI, compte les tickets par statut
        - | - | Modifie la description du ticket, elle est incomplète
        - | - | Liste le matériel informatique de ce local dans GLPI
        - | - | Crée un ticket suivi pour la maintenance de dimanche
        - | - | Dans GLPI, ferme le ticket de la borne Wi-Fi réparée
        - | - | Affiche l'historique des suivis de ce ticket
        - | - | liste les tickets ouverts en panne réseau
        - | - | crée un ticket pour un poste qui ne démarre plus
        - | - | compte les tickets en attente depuis plus de 3 jours
        - | - | affiche les tickets assignés à moi cette semaine
        - | - | crée un suivi sur le ticket 4521 pour dire que le câble a été changé
        - | - | liste le matériel attribué à l'utilisateur du bureau 12
        - | - | change le statut du ticket 3890 en résolu
        - | - | pour ce matin, liste les tickets critiques non traités
        - | - | j'ai besoin de compter, donne le nombre de tickets fermés en avril
        - | - | sur le ticket 1204, ajoute un suivi sur la vérification faite
        - | - | concernant le poste p-118, affiche sa fiche matériel dans glpi
        - | - | pour l'inventaire, liste les imprimantes du 2e étage
        - | - | je veux modifier, change le technicien assigné au ticket 777 en supervision
        - | - | dans glpi, crée un ticket pour la salle de réunion sans son
        - | - | le ticket 901 est toujours en cours, passe-le en résolu
        - | - | j'ai 12 tickets ouverts, liste ceux en panne depuis hier
        - | - | le suivi n'a pas été ajouté, ajoute-le au ticket 556
        - | - | ce poste a changé de service, modifie son affectation dans glpi
        - | - | l'utilisateur a un nouvel écran, enregistre ce matériel dans glpi
        - | - | le ticket est en attente trop longtemps, change son statut en en cours
        - | - | le poste de l'utilisateur ne démarre plus, corrige ça
        - | - | le wifi est coupé dans toute la salle, règle ça
        - | - | l'imprimante ne répond plus depuis hier, remets ça en place
        - | - | le navigateur est devenu très lent, rends-le plus rapide
        - | - | windows affiche des erreurs de mise à jour, mets ça à jour
        - | - | je ne sais pas quoi faire avec ce poste qui freeze, explique-moi quoi faire
        - | - | le réseau ne passe plus du tout, dis-moi d'où ça vient
        - | - | le clavier ne répond plus sur le poste, fais une vérification
        - | - | l'accès au serveur de fichiers est bloqué, trouve la cause
        - | - | l'écran reste noir au démarrage, donne-moi les étapes
        - | - | le vpn se coupe toutes les 5 minutes, corrige ça
        - | - | outlook ne synchronise plus les mails, règle ça
        - | - | le son ne sort plus du poste, remets ça en place
        - | - | le poste rame en ouvrant excel, rends-le plus rapide
        - | - | java est en vieille version partout, mets ça à jour
        - | - | l'utilisateur ne peut plus imprimer, explique-moi quoi faire
        - | - | le disque est plein à 100%, dis-moi d'où ça vient
        - | - | la webcam ne marche plus en visio, fais une vérification
        - | - | le badge ne s'ouvre plus la porte, trouve la cause
        - | - | le poste affiche un écran bleu, donne-moi les étapes
        - | - | la connexion internet est très lente ce matin, corrige ça
        - | - | l'antivirus est désactivé sur plusieurs postes, règle ça
        - | - | la souris ne bouge plus, remets ça en place
        - | - | le logiciel métier lag partout, rends-le plus rapide
        - | - | les pilotes de l'imprimante sont obsolètes, mets ça à jour
        - | - | je suis perdu avec ce pc qui ne boot pas, explique-moi quoi faire
        - | - | le pare-feu bloque l'accès externe, dis-moi d'où ça vient
        - | - | la batterie du portable ne charge plus, fais une vérification
        - | - | les utilisateurs ne voient plus le partage, trouve la cause
        - | - | le démarrage prend 10 minutes, donne-moi les étapes
        - | - | l'utilisateur dit "mon pc est lent depuis ce matin", que je dois faire ?
        - | - | il affiche "the system has detected a problem" au démarrage, quoi faire ?
        - | - | message sur l'écran : "network cable unplugged", comment régler ça ?
        - | - | l'utilisateur me dit "impossible d'ouvrir outlook", que je lui dis ?
        - | - | écran bleu avec "inaccessible_boot_device", quoi faire ?
        - | - | elle dit "je n'arrive plus à me connecter au wifi", aide ?
        - | - | message : "your password has expired", que je dois lui répondre ?
        - | - | il voit "access denied" sur le dossier partagé, quoi faire ?
        - | - | l'écran affiche "no bootable device", que je fais ?
        - | - | l'utilisateur dit "l'imprimante est en attente", quoi faire ?
        - | - | message en anglais : "the printer is out of paper" mais il y a du papier, que je fais ?
        - | - | elle dit "mon écran reste noir", que je dois vérifier ?
        - | - | il me dit "le site ne s'ouvre pas", quoi faire ?
        - | - | message : "update failed, error 0x80070005", que je fais ?
        - | - | l'utilisateur dit "je perds la connexion tout le temps", comment je règle ça ?
        - | - | écran : "windows could not complete the installation", quoi faire ?
        - | - | elle dit "le clavier ne répond plus du tout", que je fais ?
        - | - | message : "drive c: is full", que je dis à l'utilisateur ?
        - | - | il dit "la visio coupe sans arrêt", que je vérifie ?
        - | - | l'écran affiche "domain controller not available", quoi faire ?
        - | - | l'utilisateur dit "je ne reçois plus aucun mail", que je fais ?
        - | - | message : "invalid username or password", mais le mot de passe est bon, quoi faire ?
        - | - | elle dit "le poste fait un bruit bizarre", que je dois faire ?
        - | - | écran : "blue screen stop code memory_management", que je fais ?
        - | - | il me dit "je n'ai plus de son", quoi faire ?
        - | - | message : "connection timed out", sur le vpn, que je fais ?
        - | - | l'utilisateur dit "excel se ferme tout seul", quoi faire ?
        - | - | écran : "disk error detected", que je dois vérifier ?
        - | - | elle dit "je ne peux plus imprimer en couleur", que je fais ?
        - | - | message : "service unavailable", sur l'intranet, que je fais ?
        - | - | le mail de l'utilisateur ne s'envoie plus, il reste bloqué dans l'envoi
        - | - | outlook dit que la boîte mail est corrompue, plus aucun mail ne part
        - | - | la traduction automatique dans le navigateur affiche tout en anglais, comment remettre en français ?
        - | - | le texte du mail arrive tronqué chez le destinataire, que je vérifie ?
        - | - | l'utilisateur ne peut plus ouvrir ses mails depuis hier matin
        - | - | la note de service affichée sur l'écran d'accueil est illisible, c'est quoi le problème ?
        - | - | le mail de rappel ne part jamais, il reste en file d'attente
        - | - | l'utilisateur a perdu tous ses brouillons de mail après le redémarrage
        - | - | la langue du clavier est passée en qwerty et les touches sont fausses
        - | - | le pdf de la procédure s'ouvre avec des caractères bizarres, que je fais ?
        - | - | les mails entrants arrivent en double depuis ce matin
        - | - | la traduction du site interne affiche des mots incompréhensibles
        - | - | l'utilisateur ne voit plus le texte de ses documents partagés, juste des cases
        - | - | le mail automatique de bienvenue ne s'envoie plus aux nouveaux
        - | - | la note écrite sur le tableau blanc ne s'affiche plus sur l'écran partagé
        - | - | le logiciel traduit tout en espagnol tout seul, comment le remettre ?
        - | - | les pièces jointes des mails sont corrompues à l'ouverture
        - | - | l'utilisateur dit que son texte tapé disparaît dès qu'il enregistre
        - | - | la langue du système est redevenue en anglais après la mise à jour
        - | - | le mail de l'administrateur ne s'affiche plus dans la messagerie
        - | - | comment installer chrome sur un poste neuf ?
        - | - | comment connecter une clé usb qui n'est pas reconnue ?
        - | - | comment vider le cache du navigateur sur ce poste ?
        - | - | le poste rame depuis la mise à jour de ce matin, comment je le teste ?
        - | - | comment réinitialiser le mot de passe d'un compte local ?
        - | - | comment partager un dossier en lecture seule sur le serveur ?
        - | - | le portable ne se connecte plus au projecteur, comment je fais ?
        - | - | comment changer la résolution d'écran sur ce poste ?
        - | - | comment désinstaller un logiciel qui bloque à la fin ?
        - | - | comment activer le bluetooth sur ce portable ?
        - | - | le disque externe ne s'affiche pas, comment je le retrouve ?
        - | - | comment mettre un poste en maintenance sans le couper ?
        - | - | comment exporter les favoris d'internet explorer vers chrome ?
        - | - | comment bloquer un site sur le poste d'un utilisateur ?
        - | - | comment sauvegarder les documents d'un poste avant réinstall ?
        - | - | comment changer l'heure automatique sur tout le parc ?
        - | - | comment vérifier si une imprimante est en réseau ou usb ?
        - | - | comment ouvrir le gestionnaire de tâches quand tout freeze ?
        - | - | comment brancher deux écrans sur ce poste ?
        - | - | comment tester la vitesse de connexion sur un poste ?
        - | - | poste de l'utilisateur bloqué depuis 10 min, écran figé, redémarre le pc
        - | - | imprimante ne répond plus au 1er étage, vérifie le câble
        - | - | wifi coupé dans la salle de pause, regarde la borne
        - | - | l'écran reste noir au démarrage, rebranche le câble
        - | - | appli compta qui se ferme toute seule, relance l'appli
        - | - | souris sans fil muette, change la pile
        - | - | utilisateur qui arrive plus à imprimer ses pdf, teste la file
        - | - | pc très lent ce matin, vide le cache
        - | - | clavier avec des touches qui répondent plus, débranche et rebranche
        - | - | connexion internet ultra lente, contrôle la prise
        - | - | écran qui clignote sans arrêt, vérifie le câble hdmi
        - | - | l'utilisateur entend plus de son sur son casque, teste le volume
        - | - | session qui se coupe toute seule, reconnecte la session
        - | - | scanner qui fait plus de scans, relance le service
        - | - | pc qui chauffe et coupe, nettoie les entrées d'air
        - | - | l'usb ne détecte plus la clé, essaye un autre port
        - | - | appli qui demande un mot de passe à chaque fois, réactive la session
        - | - | caméra de visio qui reste noire, autorise l'accès
        - | - | poste qui ne voit plus le réseau filaire, rebranche le câble réseau
        - | - | logiciel qui plante à l'ouverture, désactive les plugins
        - | - | imprimante qui sort des pages blanches, vérifie l'encre
        - | - | téléphone fixe sans tonalité, contrôle le branchement
        - | - | pc qui démarre puis s'éteint, débranche tout
        - | - | l'utilisateur a perdu ses favoris après la mise à jour, restaure la session
        - | - | wifi qui se déconnecte toutes les 5 minutes, redémarre la borne
        - | - | écran partagé qui marche plus en réunion, relance l'appli visio
        - | - | disque externe qui fait un bruit bizarre, débranche le disque
        - | - | l'appli mail qui ne synchronise plus, resynchronise la boîte
        - | - | poste qui affiche une erreur au démarrage, vérifie le bios
        - | - | imprimante réseau invisible, ping l'adresse
        - | - | utilisateur dit : « mon pc est trop lent depuis ce matin » quoi faire ?
        - | - | il affiche « erreur 0x80070005 » au démarrage, que faire ?
        - | - | message à l'écran : "connection refused" sur le VPN, quoi faire ?
        - | - | l'utilisateur me dit : « je vois plus mes favoris » comment faire ?
        - | - | écran bleu avec « stop code : critical process died », que faire ?
        - | - | il clique et il a : "access denied" sur le dossier partagé, quoi faire ?
        - | - | utilisateur : « l'imprimante est en erreur » mais laquelle, que je checke ?
        - | - | message affiché : "the system cannot find the path specified" que faire ?
        - | - | elle me dit : « mon écran devient noir tout seul » quoi vérifier ?
        - | - | popup : "update failed, try again" et ça recommence, que faire ?
        - | - | utilisateur dit : « je peux plus ouvrir mes pdf » quoi faire ?
        - | - | message : « mot de passe incorrect » alors qu'il est sûr de lui, que faire ?
        - | - | il a ce message : "network cable unplugged" alors qu'il est branché, quoi faire ?
        - | - | l'utilisateur : « le son marche plus du tout » que je teste ?
        - | - | écran affiche : "windows did not start successfully" que faire ?
        - | - | elle dit : « ma clé usb ne s'affiche plus » quoi faire ?
        - | - | message d'erreur : "invalid password" après la mise à jour, que faire ?
        - | - | il me montre : « session expired » sur l'intranet, quoi faire ?
        - | - | popup : "printer not found" alors qu'elle est là, que faire ?
        - | - | utilisateur : « mon clavier répond plus » que je checke d'abord ?
        - | - | message : « erreur 404 » sur l'appli interne, quoi faire ?
        - | - | elle dit : « je reçois plus de mails depuis hier » que je vérifie ?
        - | - | écran : "the device is not ready" à l'impression, que faire ?
        - | - | il dit : « la webcam reste noire en réunion » quoi faire ?
        - | - | message affiché : "failed to connect to server" sur le vpn, que faire ?
        - | - | l'utilisateur me dit : « mon pc chauffe et s'éteint » quoi faire ?
        - | - | popup : "low disk space" sur le poste, que faire ?
        - | - | elle dit : « je peux plus me connecter en wifi » que je teste ?
        - | - | message : « driver not found » pour l'imprimante, que faire ?
        - | - | il affiche : "page not found" alors que c'était ok hier, quoi faire ?
        - | - | l'utilisateur a perdu son mail important, il dit qu'il l'a supprimé par erreur, comment le retrouver ?
        - | - | son brouillon de mail a disparu après un crash, comment le récupérer ?
        - | - | il reçoit un mail en anglais qu'il comprend pas, mais c'est surtout qu'il arrive plus à le transférer, quoi faire ?
        - | - | la traduction automatique dans le navigateur ne marche plus, il voit plus de bouton traduire, que faire ?
        - | - | il a écrit une longue note dans word et word a planté, le fichier est corrompu, quoi faire ?
        - | - | son mail ne s'envoie plus, il reste bloqué dans les brouillons, que faire ?
        - | - | l'utilisateur dit que la langue du clavier a changé toute seule en arabe et il tape n'importe quoi, que faire ?
        - | - | il a fait une copie d'un texte et il a tout perdu quand il a collé, le presse-papier marche plus, que faire ?
        - | - | son agenda mail ne synchronise plus les notes, il voit des rendez-vous en double, quoi faire ?
        - | - | le mail arrive tronqué, il manque la pièce jointe, que vérifier ?
        - | - | il tape un mail et les accents disparaissent, le clavier bug, que faire ?
        - | - | la signature de son mail a disparu après la mise à jour, comment la remettre ?
        - | - | il veut répondre à un mail mais le bouton répondre ne marche plus, quoi faire ?
        - | - | son fichier texte s'ouvre en chinois, l'encodage est cassé, que faire ?
        - | - | la traduction dans l'appli interne affiche du texte illisible, que faire ?
        - | - | il a perdu sa note de réunion dans l'appli, elle n'est plus dans la liste, que faire ?
        - | - | son mail part en double à chaque envoi, que vérifier ?
        - | - | il peut plus ouvrir un fichier texte, erreur de format, que faire ?
        - | - | la langue du système est passée en anglais après la mise à jour, il retrouve plus les menus, que faire ?
        - | - | son mail reste en attente d'envoi depuis ce matin, la synchro est bloquée, que faire ?
        - | - | le pc de la réception redémarre tout seul toutes les heures
        - | - | plus de réseau filaire au 3e étage depuis la coupure
        - | - | l'utilisateur a cassé son écran, il faut changer le poste ?
        - | - | les postes de la salle de formation ne se connectent plus au projecteur
        - | - | le serveur de fichiers est inaccessible depuis ce matin
        - | - | l'antivirus bloque tout le démarrage, le pc reste sur le logo
        - | - | l'utilisateur a oublié son mot de passe et le compte est bloqué
        - | - | l'imprimante du service compta sort des documents à l'envers
        - | - | le wifi du parking est coupé, les gens en télétravail galèrent
        - | - | le pc fait un bruit de ventilateur énorme et rame
        - | - | l'utilisateur ne peut plus accéder au dossier partagé depuis son domicile
        - | - | la borne wifi du hall redémarre en boucle
        - | - | l'appli de caisse plante quand on ouvre la facture
        - | - | le poste ne reconnaît plus l'écran externe en HDMI
        - | - | l'utilisateur a des fenêtres qui s'ouvrent toutes seules
        - | - | le scanner ne scanne plus vers le dossier réseau
        - | - | le pc met 20 minutes à démarrer depuis la mise à jour
        - | - | la connexion VPN se coupe dès que l'utilisateur change de réseau
        - | - | l'utilisateur a perdu son accès au logiciel métier après le changement de mot de passe
        - | - | l'imprimante réseau est visible mais l'impression part nulle part
        - | - | crée un ticket pour un pc qui ne démarre plus
        - | - | liste les tickets ouverts depuis ce matin
        - | - | combien de tickets en attente il y a en ce moment ?
        - | - | change le statut du ticket 1234 en en cours de traitement
        - | - | affiche les tickets assignés à moi
        - | - | crée un ticket pour une imprimante en panne, priorité haute
        - | - | montre les suivis du ticket 5678
        - | - | compte les tickets fermés cette semaine
        - | - | ajoute un suivi au ticket 987 sur l'intervention faite
        - | - | liste le matériel informatique de la salle 201
        - | - | modifie le statut d'un ticket en résolu svp
        - | - | crée un ticket lié au poste de l'utilisateur qui vient de m'appeler
        - | - | affiche les tickets en retard de plus de 3 jours
        - | - | combien de pc sont enregistrés dans GLPI ?
        - | - | ajoute un commentaire sur le ticket 2468 : pièce commandée
        - | - | liste les tickets par priorité décroissante
        - | - | ferme le ticket 1357 et mets le en résolu
        - | - | crée un ticket pour un renouvellement de licence
        - | - | montre les détails du matériel avec l'inventaire 42
        - | - | liste tous les tickets ouverts sur les imprimantes
        translate draft | texte affiché | en anglais
        translate draft | texte affiché | Traduis-le en anglais
        translate draft | texte affiché | et en espagnol ?
        translate draft | texte affiché | mets-le en anglais
        translate draft | texte affiché | et en espagnol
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
        explain | - | tu peux me dire c'est quoi le chiffrement AES
        explain | - | rappelle-moi la différence entre NTFS et FAT32
        explain | - | peux-tu me dire ce qu'est un VPN ?
        explain | - | dis moi ce que veut dire MFA
        explain | - | je voudrais savoir c'est quoi le SPF
        explain | - | tu peux me rappeler à quoi sert un proxy ?
        - | - | dis-moi ce que signifie ce message
        - | - | tu peux me dire à quoi sert ce bouton ?
        - | - | dites-moi quelle est la différence entre les deux tickets
        - | - | rappelle-moi la procédure pour les badges
        - | - | tu peux me dire pourquoi le VPN coupe
        - | - | dis au client que c'est réparé
        explain | - | c'est quoi un VPN
        explain | - | à quoi sert le DNS ?
        explain | - | différence entre HTTP et HTTPS
        explain | - | tu peux m'expliquer le protocole SMTP
        explain | - | définition de phishing
        explain | - | c'est quoi un pare-feu
        explain | - | à quoi sert une adresse IP
        explain | - | le format PDF ça veut dire quoi
        explain | - | différence entre RAM et ROM
        explain | - | qu'est ce qu'un cookie ?
        explain | - | à quoi sert la commande ipconfig
        explain | - | c'est quoi le protocole FTP
        explain | - | explique moi la différence entre un switch et un routeur
        explain | - | définition de malware
        explain | - | à quoi sert le WiFi 6 ?
        explain | - | c'est quoi un script PowerShell
        explain | - | difference entre jpg et png
        explain | - | à quoi sert un SSD par rapport à un disque dur
        explain | - | définition de sauvegarde incrémentielle
        explain | - | c'est quoi le protocole SSH
        explain | - | à quoi sert l'antivirus ?
        explain | - | différence entre intranet et internet
        explain | - | qu'est-ce que le format CSV
        explain | - | explique le DNSSEC svp
        explain | - | c'est quoi un hyperviseur
        explain | - | à quoi sert la commande ping
        explain | - | définition de spoofing
        explain | - | différence entre IPv4 et IPv6
        explain | - | c'est quoi le protocole IMAP
        translate | - | traduis ca en francais "The server is down"
        change | - | corrige : Je est arrive trop tard
        change | - | reformule ca stp⏎Le client attend depuis ce matin et il est fache
        translate | - | The meeting is moved to next week. traduis en francais
        change | - | raccourcis "Nous vous informons que la maintenance prevue aura lieu cette semaine"
        translate | - | trad en francais : Die Datei ist beschädigt
        change | - | raccourcis Ciao, volevo dirti che il problema e risolto grazie
        change | - | La connexion plante tout le temps reformule plus pro
        change | - | corrige "El informe esta listo para manana"
        change | - | shorten: We would like to inform you that the system will be unavailable during the update
        - | - | La sauvegarde a echoue a 3h du matin⏎corrige stp
        change | - | salut corrige ca : Bonjour je vous ecrit au sujet du dossier
        translate | - | traduis en espagnol "The printer is out of paper"
        translate | - | "Ich habe die Datei nicht gefunden" traduis en francais
        change | - | reformule ca⏎Grazie mille per la vostra risposta veloce
        change | - | corrige : Nous vous confirmons la reception de votre demande
        change | - | raccourcis : The user cannot connect to the network since this morning
        translate | - | stp traduis en allemand La machine est en panne depuis hier
        translate | - | "La réunion est annulée" traduis en italien
        change | - | corrige El equipo no arranca desde ayer por la manana
        change | - | reformule plus court : Bonjour, je fais suite a mon appel d'hier concernant le probleme
        translate | - | traduis en francais⏎Bitte laden Sie die Datei neu hoch
        change | - | raccourcis "Dear team, please find attached the final version of the document for your review"
        change | - | corrige : L'imprimante ne répond plus depuis ce matin
        translate | - | trad en anglais : El acceso a la red esta caido
        change | - | reformule ca stp "Je suis desole pour le retard, je m'en occupe des que possible"
        change | - | shorten: Please be advised that the next update will require a brief interruption of the service
        translate | - | "Der Drucker funktioniert nicht mehr" corrige et traduis en francais
        translate | - | traduis en francais : Scusi, non ho capito la sua richiesta
        change | - | raccourcis⏎Merci de bien vouloir confirmer la reception de ce message au plus tot
        - | - | le serveur ATLAS-7 ne demarre plus depuis ce matin
        - | - | l'appli GESTCOM plante quand j'ouvre les factures
        - | - | la borne KIOSK-12 de l'entree affiche une erreur rouge
        - | - | plus de reseau dans la salle B2 depuis la coupure
        - | - | le serveur HELIX-3 fait un bruit bizarre et s'eteint tout seul
        - | - | GESTCOM me dit acces refuse sur les dossiers clients
        - | - | la borne POSTE-04 ne prend plus les badges
        - | - | la salle SERVEUR-C est a 35 degres depuis hier soir
        - | - | l'appli ORBITAL ne se connecte plus au serveur NEBULA-2
        - | - | le serveur PANDORA-1 est en maintenance bloquee
        - | - | la borne KIOSK-07 ecran noir au demarrage
        - | - | GESTCOM charge a l'infini sur la page rapports
        - | - | pas de wifi dans la salle REUNION-3 depuis 9h
        - | - | le serveur QUARK-5 perd les connexions toutes les 5 min
        - | - | l'appli MAINTENANCE-APP ne sauvegarde plus les interventions
        - | - | la borne SCAN-11 ne lit plus les codes barres
        - | - | le serveur ATLAS-7 affiche disque plein sur le log
        - | - | erreur 503 sur GESTCOM quand je change de page
        - | - | la salle DATACENTER-B a perdu l'alimentation il y a 10 min
        - | - | la borne KIOSK-12 redemarre en boucle
        - | - | l'appli ORBITAL supprime les brouillons tout seul
        - | - | le serveur HELIX-3 refuse les connexions depuis la mise a jour
        - | - | pas d'impression depuis la borne POSTE-02
        - | - | GESTCOM reste fige sur l'ecran de chargement
        - | - | le serveur NEBULA-2 a une alerte ventilateur en permanence
        - | - | la borne TICKET-09 ne distribue plus les tickets
        - | - | la salle SERVEUR-A sent le chaud et les ventilos tournent fort
        - | - | l'appli MAINTENANCE-APP ne trouve plus le serveur QUARK-5
        - | - | le serveur PANDORA-1 est inaccessible en ping
        - | - | la borne SCAN-11 bloque sur l'ecran de connexion
        translate | - | trad fr : the disk is full
        translate | - | Trad en fr stp : the disk is full
        translate | - | corrige et traduis en anglais : le poste et prêt
        change | - | la connexion plante tout le temps, reformule
        change | - | Résume en deux phrases : Bonjour, l'imprimante du 2e étage ne sort que des pages blanches depuis mardi. J'ai changé la cartouche, sans effet.
        change | - | Résume en une phrase : l'écran de Paul est noir depuis hier et il a changé le câble
        change | - | Résume-moi ça en une phrase : l'écran de Paul est noir depuis hier et il a changé le câble
        change | - | Résume en 3 points : la réunion a porté sur les imprimantes et les badges
        change | - | Raccourcis en 20 mots : Nous vous informons que le Wi-Fi sera coupé
        change | - | Résume brièvement : le serveur a planté cette nuit
        change | - | Simplifie pour un débutant : Purgez le spouleur d'impression puis relancez le service avant de réinstaller le pilote.
        change | - | Reformule pour l'utilisatrice : purge ton cache et relance
        change | - | Résume pour mon chef : le serveur a été remplacé hier et tout fonctionne
        - | - | Corrige pour demain : l'imprimante est en panne
        - | - | Corrige l'erreur 43 : imprimante introuvable
        - | - | Résume en deux phrases le ticket 42
        - | - | j'ai perdu mon résumé
        - | - | Word ne trouve plus mes raccourcis
        - | - | Windows est en fr et je veux en eng
        - | - | corrige l'erreur sur le poste de la compta
        - | - | raccourcis windows qui ne marchent pas
        - | texte affiché | En français l’application ne démarre plus
        """;

    private static IEnumerable<string[]> Rows => Lines.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).Select(line => line.Split(" | ", 3));
    private static string Message(string[] parts) => parts[2].Replace('⏎', '\n');
    internal static IEnumerable<string> Messages => Rows.Select(Message);

    internal static int Check()
    {
        List<string> wrong = [];
        var count = 0;
        foreach (var parts in Rows)
        {
            var message = Message(parts);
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
