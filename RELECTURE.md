# Mission 17 — RelaisPrompts
Commit relu : 8404b4e179a5ea159b1e4f886d9e13272300a006. Analyse statique ; aucun modèle 4–9B exécuté.

1. PROBABLE — src/GlpiPilot/Core/RelaisPrompts.cs:76,86 : hypothèse de récidive assimilée à un échec.
Entrée : sans document importé ni numéro de ticket dans le fil, après « Mon imprimante fait des traits noirs », demander « et si ça revient après le nettoyage ? » ; le ticket déjà cité contient aussi « En cas de récidive, remplacer le tambour ».
Trajet/effet : l’exemple prescrit suite/echec=oui ; RelaisReading.From le conserve, aucun ticket nommé ne rétablit Failed=false ; RelaisAnswer.cs:754,762 transmet Said à RelaisSearch.cs:98,182, qui exclut ce ticket et ses doublons, donc la réponse préventive disponible. Aucun échec réel n’a pourtant été signalé.
Correctif minimal : echec=non pour une éventualité ; réserver oui à un échec constaté ou à une demande explicite d’autre solution, et corriger aussi l’exemple.

2. PROBABLE — src/GlpiPilot/Core/RelaisPrompts.cs:118,122 : l’exemple contredit « ne crée aucun fait ».
Entrée : documents disponibles, aucun fil, « mon écran est noir ».
Trajet/effet : UnderstandDocuments donne comme exemple « Écran noir au démarrage du poste », bien que le moment ne soit pas fourni ; si le modèle le suit, From conserve cette recherche, Words l’ajoute et RelaisAnswer.cs:751,756,762 l’envoie à la recherche lexicale et au reclasseur, avec un biais possible vers le démarrage.
Correctif minimal : exemple « Écran noir » ; n’ajouter une circonstance que si elle figure dans le message ou le fil.

3. PROBABLE — src/GlpiPilot/Core/RelaisPrompts.cs:161,166 : français imposé et copie littérale sans exception de langue.
Entrée : mode strict, modèle rédacteur ; « Que dit la solution du ticket #7201 ? », unique solution « The display cable was replaced. ».
Trajet/effet : Answer:174 choisit EvidenceInstructions ; copier l’anglais contredit :161, traduire contredit :166 ; « Le câble vidéo a été remplacé. [1] » est rejeté par l’égalité exacte de RelaisEvidenceGate.cs:27 puis RelaisAnswer.cs:515,520. Les deux consignes ne sont pas simultanément satisfaisables sur cette source.
Correctif minimal : préciser explicitement que les citations restent dans leur langue originale, sans traduction.

4. PROBABLE — src/GlpiPilot/Core/RelaisPrompts.cs:166 : « passage pertinent complet » ne définit pas le bloc à recopier.
Entrée : mode strict, modèle rédacteur ; « Dans le ticket #7201, le câble vidéo a-t-il été remplacé ? » ; solution « Le câble vidéo a été remplacé. Le poste a été redémarré. ».
Trajet/effet : recopier la première phrase entière avec [1] respecte une lecture naturelle de « passage pertinent complet », mais RelaisEvidenceGate.cs:27 exige tout le bloc source ; RelaisAnswer.cs:515,520 écarte donc une citation exacte mais partielle et conserve la source pour le repli.
Correctif minimal : demander explicitement la copie intégrale du bloc « Réglé ainsi » ou de l’extrait documentaire fourni, sans extraction de phrase ni de paragraphe.
