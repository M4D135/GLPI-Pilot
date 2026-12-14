# Mission 04 — commit 8404b4e

## CERTAIN — Un doublon de contenu supprime les incidents proposés

- Localisation : `src/GlpiPilot/Core/RelaisIncidentIntent.cs:288` ; seuils de `RelaisThresholds` dans `src/GlpiPilot/Core/RelaisPrompts.cs:31,40`.
- Entrée : `ReportedAsync` pour « Le traceur signale une cartouche vide au démarrage. », avec index des descriptions disponible.
- Bibliothèque fictive : tickets 7101 et 7102 confirmés et complets, dans la même installation, titre « Cartouche du traceur », description identique à la question ; reclasseur : `[-1f, -1f]`.
- Parcours : `MatchWordsAsync(..., rank:null)` garde les deux ; `Union` conserve leurs clés distinctes.
- L282–284 : seuil `max(0, -1-1) = 0` ; aucun score ne passe, donc `judged` est vide.
- L285–293 : `-1 >= AgreedScore (-4)`, mais l'avance vaut `0 < AgreedAhead (2)` ; `Kept` devient vide et `ReportedAsync` renvoie `null` (L186).
- Contre-épreuve : avec le seul ticket 7101 et le même score `-1`, `order.Count == 1` permet de le conserver. Même régression avec un autre candidat hors sujet à `-6` : `[-1,-6]` garde 7101, `[-1,-1,-6]` ne garde rien.
- Effet : ajouter un signalement identique fait disparaître les incidents déjà retrouvés ; le doublon est pris pour un sujet concurrent.
- Correctif minimal : calculer `AgreedAhead` par rapport à la première description distincte (absence de concurrent distinct = cas unique), puis conserver au moins un ticket du groupe déjà retenu par les mots.
