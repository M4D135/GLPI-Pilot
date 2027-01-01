# Console de GLPI Pilot et liaison avec Relais

## Lire un relevé depuis Bash

La première ligne de l’entrée standard contient uniquement une projection déjà autorisée. Le filtre travaille hors connexion. Il ne consulte aucun profil GLPI. Une projection n’octroie aucun droit sur l’application ouverte.

```bash
glpi-pilot commands
printf '%s\n' '{"revision":7,"readAt":"2027-01-01","rows":18,"ticket":{"id":42,"title":"Exercice"}}' \
   | glpi-pilot ticket show 42
printf '%s\n' '{"revision":7,"readAt":"2027-01-01","rows":18,"selection":[{"id":42,"title":"Imprimante de test"},{"id":43,"title":"Réseau"}]}' \
   | glpi-pilot tickets search imprimante
glpi-pilot --log session <<'END'
{"revision":7,"readAt":"2027-01-01","rows":18}
inventory count
inventory summary
workspace sections
exit
END
```

Le résultat JSON est écrit sur stdout. Avec `--log`, les événements vont sur stderr. Les codes sont 0 pour un succès, 1 pour un flux interrompu, 2 pour une entrée invalide et 3 pour une lecture refusée. Les outils de migration existants restent accessibles, notamment `inventory` seul et `search`.

## Utiliser le journal et l’application indépendante

Dans la fenêtre principale, ouvrir **Journal** puis saisir `help`. La console accepte les cinq lectures ci-dessous selon la sélection sur un relevé courant vérifié. Le technicien ou l’administrateur doit avoir choisi une identité locale. Une simulation, une archive, un profil demandeur ou un relevé ambigu ne confèrent aucun droit.

| Commande | Nom dans l’API | Résultat |
| --- | --- | --- |
| `inventory count` | `inventory.count` | Nombre de lignes |
| `inventory summary` | `inventory.summary` | Date et nombre de lignes |
| `workspace sections` | `workspace.sections` | Rubriques disponibles dans la projection |
| `ticket show 42` | `ticket.summary` | Numéro et titre du ticket autorisé |
| `tickets search imprimante` | `tickets.search` | Numéros et titres correspondant aux mots recherchés dans la sélection |

Dans **Tickets**, cocher entre un et dix tickets, puis cliquer sur **Sélection** ou choisir **Répartir → Ouvrir la sélection dans Relais**. Le portail vérifie que chaque numéro existe une seule fois dans le relevé courant. Il relit les titres et présente chaque numéro avec les 90 premiers caractères du titre. Refuser laisse la liaison précédente intacte. La console du journal utilise les mêmes cases cochées pour la recherche locale.

Une liaison concerne soit le relevé seul, soit un ticket, soit une sélection. Le catalogue expose la lecture correspondante. Le premier message d’une sélection indique le nombre de tickets sans leurs titres. Dans Relais, vérifier la recherche proposée et son paramètre `query` avant d’approuver. La recherche exige tous les mots et ignore la casse. `#42` cible le numéro exact.

La session de GLPI demeure dans le processus du portail. **Ouvrir Relais** demande un accord avant tout partage. Sans relevé, la fenêtre peut être ouverte seule. Avec un relevé, l’aperçu indique les données proposées. Le titre éventuel provient de la ligne unique résolue dans GLPI. Le destinataire ne choisit aucun autre ticket. Durée maximale de 15 minutes. Un changement de révision, de source, de profil ou d’identité retire la liaison.

Le dossier voisin `Relais-Assistant` doit contenir `relais-assistant.exe`. Le portail compare son empreinte aux versions admises dans `host/assistant.rs`. Les deux versions Windows ci-dessous acceptent les mêmes lectures dans le chat commun. Le contrôle porte sur l’exécutable extrait. Le portail refuse l’empreinte du ZIP, les empreintes partielles et les versions inconnues.

| Version de Relais | SHA-256 de `relais-assistant.exe` |
| --- | --- |
| [5e771c81 · nouveau bureau](https://github.com/M4D135/Relais-Assistant/actions/runs/53128653961) | `60ff0a67d15b8a686e7c3582863d60f4e7b0ade73a9b1a306b962c261ae98134` |
| [34a1368e · chat commun](https://github.com/M4D135/Relais-Assistant/actions/runs/53127031094) | `97b5f84d4a0c98cb090086f787a674f6c1d7a796fc23bd0a189b7f8a7af40152` |

La version graphique Windows [db8cc0fb](https://github.com/M4D135/Relais-Assistant/actions/runs/53122747413) prend en charge les recherches dans la sélection. Le binaire Windows [e4741ca6](https://github.com/M4D135/Relais-Assistant/actions/runs/53118472318) accepte le catalogue paginé. Le binaire [9cef73a5](https://github.com/M4D135/Relais-Assistant/actions/runs/53116075950) reçoit seulement l’extrait approuvé. Le modèle local facultatif appartient au dossier de l’application autonome.

Seule la commande `tickets.search` accepte un argument externe, par exemple `{"query":"imprimante"}`. Les 537 noms de la matrice figurent dans le catalogue avec l’effet `unavailable`. Ils ne constituent pas des commandes exécutables par Relais. Le lien n’autorise ni écriture, ni procédure de connexion distante, ni script libre. Il ne communique aucun cookie. Le lancement d’une connexion à une session GLPI existante depuis Relais seul reste à réaliser.

## Vérifier une conversation commune

1. Sur un relevé fictif, cocher deux tickets de titres distincts, par exemple « Imprimante de test » et « Réseau ». Utiliser **Sélection**, relire le périmètre et confirmer le partage.
2. Dans Relais, lier aussi WAPT avec son propre compte et son propre accord. Un connecteur déclaré sous le nom WAPTEXT utilise le profil `wapt`. Créer une conversation avec les deux produits.
3. Saisir `Résume le parc WAPT et cherche dans GLPI Pilot les tickets sur « imprimante ».` Vérifier que la recherche proposée ne porte que sur `imprimante`. Avant accord, aucun appel de recherche ne doit atteindre GLPI Pilot.
4. Approuver. La réponse doit associer le bilan WAPT au seul titre correspondant. Les deux journaux locaux et celui de Relais doivent permettre de rapprocher les quatre événements de début et de fin, sans stocker le terme recherché.
5. Recommencer en annulant la recherche. Vérifier l’absence de nouvel appel GLPI. Ouvrir ensuite une conversation limitée à WAPT et constater qu’elle ne peut plus interroger GLPI Pilot.

## Vérifier la corrélation

L’événement de commande contient uniquement `ts`, `app`, `revision`, `id`, `name`, `origin` et `status`. Rapprocher l’application, la révision et le numéro d’appel dans une même liaison. Le numéro de plan est propre à Relais. La fenêtre conserve 500 messages en mémoire. Les résultats s’affichent séparément. Le mode de comparaison historique conserve ses propres journaux.

Le banc du 1er janvier a exécuté un plan de lecture avec le programme Relais, le gestionnaire Rust de GLPI Pilot et celui de WAPTEXT dans deux connecteurs d’essai. Les deux relevés fictifs contenaient 18 lignes et deux postes. Un autre plan a recherché « imprimante » dans deux titres approuvés et résumé les mêmes postes. La recherche attend la confirmation de son identifiant et renvoie uniquement le ticket 42. Pour chaque plan, les quatre événements correspondent. Cet essai ne valide ni une installation cliente réelle ni les échanges avec un serveur métier.
