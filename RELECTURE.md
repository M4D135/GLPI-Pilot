# Mission 06 — recherche de tickets : statuts et périodes
Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Relecture statique ; exemples synthétiques, sans historique ; fiches complètes et confirmées.

- CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:124` : « Liste les tickets de l’imprimante qui ne sont pas résolus. », avec tickets de codes 2 et 5.
  Parcours/effet : `TrailingState` capture « résolus » hors négation ; `Build` (:151) impose `[5]` et `MatchWordsAsync` (:323) exclut le code 2 : le résultat est inversé.
  Correctif minimal : reconnaître la négation avec le suffixe et traiter « qui ne sont pas résolus » comme l’état déjà prévu « non résolus ».

- CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:21` : « Quels tickets sont ouverts sur l’imprimante ? », sans reclasseur, avec deux tickets identiques de codes 2 et 6.
  Parcours/effet : `Listing` laisse `etat` vide ; aucun état final ; `Build` (:150) produit `[]`. « ouverts » est retiré par `Framing` ; le masque SQL nul admet les deux tickets, dont le clos.
  Correctif minimal : accepter `(?:qui )?sont` avant l’état dans `Listing`, puis conserver le filtrage par codes existant.

- CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:137` : bibliothèque technique sans modèle, « Y a-t-il un ticket clos sur l’imprimante ? » ; seul ticket disponible : code 5, titre et description « Imprimante », sans solution documentée.
  Parcours/effet : `Asked` lit « clos », mais `Build` renvoie null ; `TicketLibraryRelaisAssistant.AskAsync` bascule vers le SQL `IN (5,6)` (`src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:129)) et restitue le résolu dans `Similar` (:475).
  Correctif minimal : conserver cette demande de tickets dans le parcours incidents, qui sait déjà appliquer `[6]`, au lieu de la rediriger sans son statut.

- CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:15` : au 14/12/2026, « Liste les tickets ouverts créés ce matin sur l’imprimante. » ; ticket ouvert créé le 01/12, description « Ce matin, l’imprimante est bloquée. ».
  Parcours/effet : « matin » échappe à `OtherFilters` ; la période devient du texte, sans borne dans `Request`. Le ticket ancien correspond ; la vérification live ne contrôle que son ID et son statut (`src/GlpiPilot/Runtime/PilotApplication.RelaisTicketIndex.cs:55)).
  Correctif minimal : extraire la période avant ce routage et appliquer ses bornes aux résultats locaux et live ; refuser explicitement une période que le parcours ne sait pas filtrer.

- CERTAIN — `src/GlpiPilot/Core/RelaisAgentProtocol.cs:84` : « Affiche les tickets clos créés au cours des trois derniers jours. », au 14/12/2026, nouvelle recherche ; plan correct `dateFrom=2026-12-12,dateTo=2026-12-14,statusCode=6`.
  Parcours/effet : `Periods` est vide ; « trois » ne contient aucun chiffre et aucun mot n’est un nom de jour/mois : `NamedFilters` efface les deux bornes ; le statut 6 reste, donc les clos de toutes dates deviennent admissibles.
  Correctif minimal : reconnaître les durées exprimées en lettres avant d’effacer leurs bornes, puis conserver l’intervalle validé.
