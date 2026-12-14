# Mission 11 — coût de la recherche par le sens sur 50 000 tickets

Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

## 1. CERTAIN — un ticket ouvert force le réapprentissage de toutes les solutions

`src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:232` ; reconstruction aux lignes 190–191 et 239–258.

- Entrée : 49 999 tickets résolus/clos, complets et courants, avec chacun une solution distincte de 3 000 caractères, plus un ticket ouvert ; vecteurs prêts et cache chaud. Modifier seulement le titre du ticket ouvert, puis redemander « Comment réparer une imprimante qui n’imprime plus ? », avec un candidat disponible.
- Parcours : `TicketLibraryStore.cs:136,374` incrémente sa révision ; `RelaisStamp` additionne les révisions de tous les statuts ; la recherche atteint `RelaisClosuresAsync` et reconstruit le cache devenu différent.
- Effet : les 49 999 solutions inchangées sont rematérialisées et retokenisées avant la réponse ; volume calculé des seuls textes UTF-16 : 299 994 000 octets (≈286 Mio), plus mots, clés et dictionnaires (`TicketLibraryRelaisEvidence.cs:20–33`). Aucune durée applicative n’est déduite de ce volume.
- Correctif minimal : restreindre `RelaisStamp` aux statuts 5/6 avec `details_current=1 AND detail_complete=1`, comme les données apprises ; conserver l’invalidation à l’entrée/sortie de cet ensemble.

## 2. PROBABLE — un index de descriptions presque vide fait parcourir les 50 000 tickets

`src/GlpiPilot/Core/TicketLibraryRelaisVectors.cs:129` ; filtre JSON aux lignes 94–95 ; seul index déclaré : clé primaire `(source,published)`, ligne 18.

- Entrée : 50 000 tickets confirmés, JSON distincts d’environ 8 Kio, 50 000 vecteurs de solutions mais seulement 8 vecteurs de descriptions ; BGE et reclasseur disponibles ; « Y a-t-il un ticket sur une imprimante qui fait des traits ? ».
- Parcours/effet : `RelaisIncidentIntent.cs:258` appelle la requête ; le plan reproduit part des tickets par installation, évalue leurs deux champs JSON, puis cherche les vecteurs : 100 000 extractions pour seulement 8 résultats.
- Vérification : SQL exact et schéma du commit, SQLite 3.53.1 sous Linux ; médiane de trois lectures ≈169 ms, contre ≈0,13 ms avec l’index ci-dessous, mêmes 8 résultats et seulement 16 extractions (comptage instrumenté séparément). Ce n’est pas un temps de réponse Windows/.NET ; le plan dépend des statistiques et `TopicAsync` conserve ses propres lectures.
- Correctif minimal vérifié : ajouter l’index `(model,published,source,content_hash)` et contrôler que le plan part des vecteurs disponibles ; conserver les contrôles de confirmation. L’index limité à `(model,published)` ne corrige pas le plan dans ce cas.
