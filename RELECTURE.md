# Mission 28 — erreurs et état de l’interface

Commit relu : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Relecture statique du parcours natif ; exemples fictifs.

1. **CERTAIN — sélection de ticket périmée** — `src/GlpiPilot/Runtime/PilotApplication.RelaisWritten.cs:448`.
   Entrée : Technicien, modèle désactivé et routeur indisponible ; « Lis le ticket #101 », puis « Quelle solution est notée dans le ticket #202 ? » (solution vérifiée disponible), puis « Ferme ce ticket ».
   Parcours : la première lecture sélectionne 101 ; `AnswerRelaisTicketQuotesAsync` appelle la recherche/rédaction du fichier relu et cite 202 ; `KeepRelaisTurn` remplace `Cited`/`Thread` sans changer `SelectedTicket` ; `RelaisPrepareActionAsync` reprend 101 via `RelaisSingleTicket`.
   Effet : l’interface prépare l’aperçu de fermeture de 101 alors que la dernière réponse concerne 202 ; la confirmation reste requise.
   Correctif minimal : invalider la sélection lors du changement de sujet et ne la rétablir que pour un ticket demandé explicitement, vérifié et unique.

2. **CERTAIN — problème initial perdu dans le brouillon** — `src/GlpiPilot/Runtime/PilotApplication.RelaisWritten.cs:116`.
   Entrée : Utilisateur ; « Mon imprimante n’imprime plus » reçoit une FAQ publiée, puis « Une autre solution ? » est reconnue comme suite ; aucune autre source, fiches intégrées désactivées.
   Parcours : `RelaisReading.From` force `FollowUp`/`Failed` ; `Known` écarte la FAQ déjà proposée ; `WriteRelaisAsync` rend null (380) ; les lignes 116–119 écrasent `SupportIssue`, fabriquent le brouillon depuis la relance et recréent le fil sans `continued`.
   Effet : titre et description deviennent « Une autre solution », sans le problème d’impression ; un « Créer une demande » ultérieur reprend aussi ce sujet erroné.
   Correctif minimal : préserver `SupportIssue` pour une suite, comme en 429 ; bâtir le brouillon depuis ce problème avec la relance et transmettre le fil continué à `KeepRelaisTurn`.

3. **PROBABLE — une lecture en dépassement de délai fait abandonner les autres solutions** — `src/GlpiPilot/Runtime/PilotApplication.RelaisWritten.cs:145`.
   Entrée : Utilisateur, « Le lecteur de codes-barres USB affiche E42 » ; FAQ vide, deux candidats publics pertinents, aucune fiche intégrée utile ; la première fiche lève `TimeoutException`, le périmètre reste vérifiable et la seconde fiche est accessible.
   Parcours : `Try(ReadKeptAsync)` entoure toute la boucle `CorroborateAsync` (175–180), qui ne capture pas cette exception ; le catch 155–159 termine la recherche du cache sans reprendre le candidat suivant ; le profil Utilisateur n’a pas le repli sur les titres (147).
   Effet : la seconde solution n’est jamais examinée ; sans autre pièce, l’interface propose un brouillon avec « Aucune solution vérifiable trouvée » ; `Refused` reste faux lorsque le périmètre est déjà établi (157).
   Correctif minimal : capturer les erreurs récupérables par candidat, revérifier session/périmètre avant de continuer et conserver séparément l’état de recherche incomplète ; ne pas neutraliser cette vérification en modifiant seulement `Refused`.
