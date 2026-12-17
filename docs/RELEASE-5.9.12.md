# GLPI-Pilot 5.9.12 pour Windows x64

## Mettre à jour la 5.9.11

1. Fermez GLPI-Pilot et faites une copie du dossier de la 5.9.11.
2. Téléchargez le [correctif Windows x64](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.12/GLPI-Pilot_5.9.11-vers-5.9.12_Windows-x64.zip).
3. Extrayez le ZIP à la racine de la copie, là où se trouvent déjà `GLPI-Pilot.exe` et `wad`. Fusionnez les dossiers et acceptez le remplacement des fichiers. Conservez `models`.
4. Lancez l’exécutable de cette copie. L’ancienne installation reste disponible pour revenir en arrière.

Pour une première installation ou une version antérieure, utilisez les trois parties et `Assembler.cmd` de la [version complète](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.12). Extrayez le ZIP reconstitué dans un dossier neuf.

## Quelle part de GLPI est réellement consultée ?

| Indication | Signification |
| --- | --- |
| Total GLPI | Dernier décompte vérifié sur le portail, tous statuts hors corbeille dans les entités autorisées. Pour l’actualiser, utilisez **Accueil → Total GLPI → Compter dans GLPI**. |
| Tableau | Lignes du relevé chargé avec ses filtres. En direct, la recherche du chat technique dispose de ses propres filtres. |
| Index local | Titres ou solutions déjà conservés sur ce poste. Hors connexion, la recherche dispose uniquement des données locales autorisées. |
| Cette question | Résultats renvoyés par filtre et fiches effectivement relues. Deux filtres peuvent retrouver le même ticket. |

Pour un dépannage en direct, le chat technique peut chercher sur tous les statuts, en respectant les restrictions explicites de la question. Il sélectionne les fiches pertinentes puis lit leur chronologie. Un comptage ne télécharge aucune fiche. Un titre dans les résultats ne prouve aucune résolution. Le bilan signale les autres pages disponibles.

## Retrouver la solution dans l’historique

Une clôture faute de retour reconnue reste consultable pour expliquer l’historique d’un dossier. Elle ne sert plus de procédure. Quand la sélection contient de telles clôtures, l’Assistant examine d’autres candidats. S’il manque toujours une résolution, il peut examiner une page supplémentaire du même filtre en direct.

Sur une fiche résolue ou close dont la chronologie est complète, un suivi ou une tâche explicitement publique peut documenter à la fois l’intervention et son résultat. Par exemple, un changement de pilote suivi d’un test d’impression réussi. Le chat technique identifie alors la source par la mention **Résolution dans l’historique**.

En direct, deux entrées consécutives du même ticket peuvent aussi servir si les dates établissent leur ordre et que le résultat est compatible avec l’intervention. La carte conserve les deux passages séparés. Une contestation détectée après le geste ou dont la date est incertaine empêche cette validation. KBZA vérifie à nouveau les droits et les passages lors du rappel en direct.

La bibliothèque locale réexamine les suivis et tâches conservés avec les fiches confirmées. Hors connexion, le geste et son résultat doivent figurer dans la même entrée. Les entrées de plus de 800 caractères, les notes privées et celles dont la visibilité est incertaine ne sont pas validées automatiquement comme résolutions d’historique. Une tentative sans confirmation peut rester une piste. La reconnaissance du français repose sur des règles et peut manquer certaines formulations.

Version d’évaluation. La qualification fonctionnelle sur un poste Windows et sur le portail de l’équipe reste manuelle.
