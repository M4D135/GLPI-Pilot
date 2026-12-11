# Lot S — des réponses à preuve stricte plus utiles

## Pourquoi

Depuis la 5.8, la règle de preuve stricte s'applique à chaque réponse. La vérification n'admet un texte rédigé par le modèle que s'il recopie des passages entiers. En pratique, elle écarte presque toujours la rédaction. L'assistant répondait alors « Voici les passages vérifiés des sources trouvées. », suivi des passages bruts. Les étapes montrées pendant la rédaction (lot P) disparaissaient, et aucune suite n'était proposée.

Un message pris pour de la conversation recevait « Je ne dispose pas d'une source vérifiée suffisante… je peux poursuivre la recherche. ». Aucun bouton ne permettait de lancer cette recherche.

## Ce qui change

- Quand la vérification écarte la rédaction, l'application cite elle-même les étapes des passages retenus par le modèle, telles qu'elles sont écrites, comme pour un modèle qui ne rédige pas (`RelaisAnswer.QuoteRefused`).
  - Ce sont les étapes déjà montrées pendant la rédaction (lot P).
  - La réponse garde ses sources.
  - Le technicien retrouve « Ça ne marche toujours pas » et « Créer une demande », la personne « Ça n'a pas suffi ».
  - La trace le dit : « Rédaction du modèle écartée : elle ne reprenait pas les sources mot pour mot. Étapes citées telles qu'elles sont écrites. »
- Rien n'est cité ainsi sans un passage sûr. Les passages restent alors montrés tels quels, comme avant.
- Sous « Je ne dispose pas d'une source vérifiée suffisante… », la page propose « Chercher dans les sources ». Le même message est alors cherché comme une question (`search: true`), dans les fiches conservées comme dans GLPI en direct. La page propose aussi les suites habituelles : créer une demande en direct, changer de source, reformuler.

## Non couvert

- Le moteur d'agent (OpenCode) garde sa propre réponse de refus.
- Surligner plusieurs étapes dans une même carte de source : la carte surligne toujours une phrase.

## Vérification sur le Mac, 11 décembre 2026

- `tests/TicketResolutionChecks` : 78 contrôles.
  - Rédaction écartée : étapes citées de la seule pièce retenue, sans passage non vérifié.
  - Rien de sûr : aucune citation présentée comme une réponse.
  - Message de conversation refusé : la recherche est proposée.
  - Recherche demandée : réponse avec ses sources.
  - Hors de la règle : rien n'est proposé.
- `relais-ui.cjs` : sous un refus en direct, les boutons « Chercher dans les sources », « Créer une demande » et « Reformuler » ; la recherche part avec `search: true`.

## Première qualification Windows, 11 décembre 2026

Le run 48775047149 sur `6044372` a fait tomber deux contrôles du moteur Relais. Tous deux attendaient l'ancien comportement :
- `PublicFaqChecks` : pour une FAQ publiée, la réponse cite désormais l'étape de l'article retenu au lieu de « Voici les passages vérifiés… ».
- `WrittenJourney`, « after a failure » : la réponse précédente cite les étapes du ticket « Kyocera FS-2100 », et le tour suivant les reçoit sous « Déjà proposé ». C'est voulu : le modèle sait ce qui n'a pas suffi.
  - Le contrôle interdisait toute mention de ce ticket dans la consigne. Il vérifie désormais que le ticket n'est pas redonné comme pièce à lire, et qu'il figure dans « Déjà proposé ».

Le troisième échec du run, `FailedFinal`, est le contrôle de collecte intermittent du lot F (voir `LOT-F-FIABILITE-CI.md`).
