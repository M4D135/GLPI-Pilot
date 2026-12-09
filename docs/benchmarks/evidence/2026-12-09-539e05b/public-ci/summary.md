# CI publiques du candidat 539e05b

Source : `539e05b9e80674e4bf9351914b2cd83c7504560c` ; arbre : `2f46259af31a7fd2d06c5aaa1d6f185adf316fcb`.

Les deux runs sont terminés avec succès à leur **première tentative**, sans relance :

- [Chatbot 48311178834](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311178834) : 1/1 job.
- [Interface 48311179181](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311179181) : 5/5 jobs.

| Suite | Résultat dans le journal |
| --- | --- |
| Contrats maîtres Chatbot | 82/82 |
| Génération, parties de modèle et benchmark | 134 assertions |
| Harnais | 21/21 |
| Harnais User synthétique | 3/3 |
| Mémoire / sessions | 10/10 |
| Résolution de tickets | 76/76 |
| Pauses de travail de fond | 3/3, dont remplacement/annulation de simulation et fermeture sans reprise |
| Documents à l’exécution | 5/5, dont le premier import historiquement limité à 15 s |
| Navigation, pour chacun des deux profils | 43/43 |
| Palette, pour chacun des deux profils | 15/15 |
| Mouvement continu, pour chacun des deux profils | 34/34 |
| Bibliothèque, pour chacun des deux profils | 22/22 |
| Téléchargement de modèle | 3/3 |
| Sessions de modèle | 2/2 |
| Limites de pages natives | 24/24 |
| Acquisition de bibliothèque | 19/19 |
| Navigation native après création | 1/1 |
| Contrats Python des packs | 92 tests découverts, 1 ignoré, résultat OK |
| Probe Python | 10 tests découverts, 5 ignorés, résultat OK |

La pagination de 180 000 titres est explicitement réussie. Les scripts d’interface de conversations, effacement d’espace KBZA, mémoire, Assistant, documents et OpenCode/BGE ont leurs marqueurs PASS. Les 21 contrôles du harnais incluent le groupe des pannes mesurées ; les 5 contrôles documentaires incluent le premier import qui avait échoué sur une limite de temps dans un candidat précédent.

Les six journaux complets décodés sont conservés avec les métadonnées finales des runs et des jobs. `SHA256SUMS.txt` calcule les empreintes des fichiers locaux conservés. Les six digests d’artefacts dans les métadonnées sont **fournis par GitHub** : leurs archives n’ont pas été téléchargées ni leurs digests recalculés ici.

## Portée

Ces CI valident les contrats et interfaces publics avec leurs scénarios synthétiques. Elles ne qualifient ni les packs privés, ni une réponse du vrai 9B/OpenCode dans son délai, ni les performances Windows de BGE. Un contrôle Chromium auxiliaire est explicitement ignoré dans une invocation du job Chatbot faute de `GLPI_TEST_CHROMIUM` ; les suites d’interface dédiées s’exécutent ensuite. Les 34 contrôles de mouvement par profil ne remplacent pas l’expérience ciblée de 9 contrôles de pause du décor Accueil, réalisée séparément avant ce candidat. Aucun fichier du candidat n’a été modifié pendant ce suivi.

