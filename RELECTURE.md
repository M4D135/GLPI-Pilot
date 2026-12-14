# Mission 23 — relecture du commit `8404b4e179a5ea159b1e4f886d9e13272300a006`

Lecture pas à pas et reproductions locales Python/SQLite ; aucun test C# ni modèle réel exécuté. Exemples synthétiques, tickets confirmés et complets.

- **CERTAIN — `src/GlpiPilot/Core/RelaisIncidentDescriptions.cs:48` et `:52` : le contexte évince un terme utile.**
  Entrée : titre « Diagnostic », recherche « Quels tickets concernent le VPN après le redémarrage ? », sans reclasseur ; description : « Depuis plusieurs jours, lors des essais réalisés à différentes heures sur la connexion distante, le VPN reste inutilisable, même après vérification des câbles, de la liaison de secours, des identifiants saisis et du profil de connexion ; le même message s’affiche sur plusieurs postes et empêche tout accès aux applications internes après le redémarrage. »
  Trace/effet : les occurrences à 100 et 342 tiennent dans 253 caractères ; le recul de 72 fixe start=28, puis end=348→342. Best ne garde que vpn ; l’égalité avec la seconde fenêtre conserve ce choix et `RelaisIncidentIntent.cs:329` rejette le ticket faute de redemarr.
  Correctif minimal : choisir d’abord une fenêtre contenant les occurrences complètes, puis ajouter du contexte uniquement dans la place restante des 320 caractères.
- **CERTAIN — `src/GlpiPilot/Core/RelaisIncidentDescriptions.cs:40` et `:48` : un courriel cité devient l’incident courant.**
  Entrée : titre « Clavier cassé », description `Le clavier doit être remplacé.\n\n-----Message d’origine-----\n\nL’imprimante signale une cartouche vide.` (dernière phrase dans un `<blockquote>` à l’acquisition) ; question « Quels tickets concernent l’imprimante avec une cartouche vide ? », sans reclasseur.
  Trace/effet : `src/GlpiPilot/BrowserScripts/ticket-details.js:126` conserve le texte sans la limite de citation ; Best retient les trois clés et seulement la dernière phrase, sans l’en-tête. `RelaisIncidentIntent.cs:327` puis `:353` retournent le ticket du clavier comme incident d’imprimante.
  Correctif minimal : conserver les limites de citation HTML/courriel et exclure les blocs explicitement cités des preuves d’incident et du texte de classement ; conserver le texte intégral pour consultation.
- **CERTAIN — `src/GlpiPilot/Core/RelaisIncidentDescriptions.cs:52` : un bloc sans espaces efface même le mot trouvé.**
  Entrée : titre « Diagnostic », description `"VPN/" + new string('x', 400)`, recherche « Quels tickets concernent le VPN ? », sans reclasseur.
  Trace/effet : FTS trouve VPN et RelaisPositions donne son occurrence à 0 ; end recule de 320 jusqu’à first=0. Best renvoie texte et clés vides ; `RelaisIncidentIntent.cs:329` écarte le ticket.
  Correctif minimal : ne jamais reculer end avant la fin d’une occurrence retenue ; sans espace disponible, garder une coupe bornée contenant cette occurrence.
- **CERTAIN — `src/GlpiPilot/Core/RelaisIncidentDescriptions.cs:55` : une expression tronquée reste comptée entière.**
  Entrée de Best : `"VPN " + string.Concat(Enumerable.Repeat("en ", 103)) + "mot de passe expiré."`, clés demandées `{vpn, mot-de-passe}`.
  Trace/effet : mot de passe occupe [313,325), mais end=320 ; tester seulement Start<end compte la clé complète. L’extrait affiché finit par « mot de » tout en revendiquant les deux clés.
  Correctif minimal : transporter la fin des occurrences, ajuster la fenêtre pour les contenir et ne compter que les occurrences entièrement incluses dans l’extrait final.
- **PROBABLE — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:274` et `:356` : le reclasseur ne lit pas le passage pertinent d’une longue description.**
  Entrée : titre « Demande technique », description `"Controle initial. "` répétée 80 fois puis `"Le routeur surchauffe et redemarre."` ; question sur ce routeur qui surchauffe et redémarre, avec vecteurs et reclasseur actifs.
  Trace/effet : Best trouve la dernière phrase après 1440 caractères ; le reclasseur reçoit seulement les 1200 premiers caractères de titre+description. S’il renvoie −7, `:295` élimine le candidat lexical (seuil −6,5). Perte du passage certaine ; faux négatif dépendant du score réel, non mesuré.
  Correctif minimal : transmettre au reclasseur le titre et l’extrait retenu par Best, ou une fenêtre autour de celui-ci ; utiliser Start seulement en l’absence de correspondance.
