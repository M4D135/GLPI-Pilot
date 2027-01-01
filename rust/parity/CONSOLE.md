# Console de GLPI Pilot et liaison avec Relais

## Lire un relevé depuis Bash

La première ligne de l’entrée standard contient uniquement une projection déjà autorisée. Le filtre travaille hors connexion. Il ne consulte aucun profil GLPI. Une projection n’octroie aucun droit sur l’application ouverte.

```bash
glpi-pilot commands
printf '%s\n' '{"revision":7,"readAt":"2027-01-01","rows":18,"ticket":{"id":42,"title":"Exercice"}}' \
   | glpi-pilot ticket show 42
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

Dans la fenêtre principale, ouvrir **Journal** puis saisir `help`. La console accepte les quatre lectures ci-dessous sur un relevé courant vérifié. Le technicien ou l’administrateur doit avoir choisi une identité locale. Une simulation, une archive, un profil demandeur ou un relevé ambigu ne confèrent aucun droit.

| Commande | Nom dans l’API | Résultat |
| --- | --- | --- |
| `inventory count` | `inventory.count` | Nombre de lignes |
| `inventory summary` | `inventory.summary` | Date et nombre de lignes |
| `workspace sections` | `workspace.sections` | Rubriques disponibles dans la projection |
| `ticket show 42` | `ticket.summary` | Numéro et titre du ticket autorisé |

La session de GLPI demeure dans le processus du portail. **Ouvrir Relais** demande un accord avant tout partage. Sans relevé, la fenêtre peut être ouverte seule. Avec un relevé, l’aperçu indique les données proposées. Le titre éventuel provient de la ligne unique résolue dans GLPI. Le destinataire ne choisit aucun autre ticket. Durée maximale de 15 minutes. Un changement de révision, de source, de profil ou d’identité retire la liaison.

Le dossier voisin `Relais-Assistant` doit contenir `relais-assistant.exe`. Le portail compare son empreinte aux versions admises dans `host/assistant.rs`. Le binaire Windows [e4741ca6](https://github.com/M4D135/Relais-Assistant/actions/runs/53118472318) accepte le catalogue paginé. Le binaire [9cef73a5](https://github.com/M4D135/Relais-Assistant/actions/runs/53116075950) reçoit seulement l’extrait approuvé. Le modèle local facultatif appartient au dossier de l’application autonome.

Les lectures n’acceptent aucun argument externe. Les 537 noms de la matrice figurent dans le catalogue avec l’effet `unavailable`. Ils ne constituent pas des commandes exécutables par Relais. Le lien n’autorise ni écriture, ni procédure de connexion distante, ni script libre. Il ne communique aucun cookie. Le lancement d’une connexion à une session GLPI existante depuis Relais seul reste à réaliser.

## Vérifier la corrélation

L’événement de commande contient uniquement `ts`, `app`, `revision`, `id`, `name`, `origin` et `status`. Rapprocher l’application, la révision et le numéro d’appel dans une même liaison. Le numéro de plan est propre à Relais. La fenêtre conserve 500 messages en mémoire. Les résultats s’affichent séparément. Le mode de comparaison historique conserve ses propres journaux.

Le banc du 1er janvier a exécuté un plan de lecture avec le programme Relais, le gestionnaire Rust de GLPI Pilot et celui de WAPTEXT dans deux connecteurs d’essai. Les deux relevés fictifs contenaient 18 lignes et deux postes. Les quatre événements correspondent. Cet essai ne valide ni une installation cliente réelle ni les échanges avec un serveur métier.
