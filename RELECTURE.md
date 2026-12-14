# Mission 03 — questions de procédure

Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`.
Contexte : conversation neuve, profil technique, bibliothèque sélectionnée. Les trois entrées passent les gardes numéro/historique ; une requête non nulle déclenche `FindAsync` avant la réponse de résolution (`src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:314-316`).

**CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:95` : garde procédurale absente de `Listing`.**  
Entrée : « Dans quel dossier dois-je copier le pilote pour réparer l’imprimante ? »  
Trace : `Narrated` échoue ; `Read` conserve la question ; `Listing` accepte « dans quel dossier » ; `OtherFilters=false` ; `Build(..., false)` renvoie `Request("dois-je copier le pilote pour reparer l’imprimante", [])`, bien que `Procedure` reconnaisse `reparer`.  
Effet : la question sur un dossier de fichiers devient une recherche de descriptions d’incidents, sans réponse à la procédure.  
Correctif minimal : appliquer également `Asks(whole, text)` à la branche `Listing` avant `Build`.

**CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:43` : formulations procédurales courantes absentes.**  
Entrée : « Un agent a signalé une panne d’imprimante, quelles étapes suivre ? »  
Trace : `Narrated` et `Listing` échouent ; `Asked` capte `ask="un agent a signale"` ; `Procedure=false`, donc `Asks=true` ; `Witnessed=true`, `Recorded=false`, aucun filtre d’affectation ; `Build` renvoie `Request("panne d’imprimante, quelles etapes suivre", [])`.  
Effet : les étapes demandées sont traitées comme des mots de recherche d’incidents ; le parcours des solutions est court-circuité. Remplacer la relance par « quelle manipulation effectuer ? » produit le même défaut.  
Correctif minimal : compléter `Procedure` avec les demandes « quelles étapes suivre » et « quelle manipulation effectuer ».

**CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:120` : `AskedHow` efface la question procédurale de l’utilisateur.**  
Entrée : « Un ticket a été ouvert pour l’imprimante ; je me demande comment la redémarrer. »  
Trace : `Narrated` et `Listing` échouent ; `Asked` reconnaît `Opened` ; le remplacement global de « demande comment » supprime `comment`, donc `Procedure=false` ; `Statement=false` autorise même le point final ; sans filtre ni statut, `Build` renvoie `Request("imprimante ; je me demande comment la redemarrer", [])`.  
Effet : demande de redémarrage routée vers les incidents. Le témoin « Un ticket a été ouvert pour l’imprimante ; comment la redémarrer ? » retourne correctement `null`.  
Correctif minimal : limiter l’exception `AskedHow` au segment de demande rapportée reconnu, au lieu de remplacer dans la question entière ; conserver « je me demande comment ».

Vérification : suivi du code et évaluation isolée des expressions régulières extraites du source ; aucune exécution .NET.
