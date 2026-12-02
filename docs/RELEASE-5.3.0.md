# GLPI-AIPilot 5.3.0 · Un modèle local qui reste chargé

La 5.3.0 fait répondre le modèle local par un moteur résident : le modèle reste en mémoire entre deux générations, et la partie constante des demandes n’est lue qu’une fois. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache et les modèles installés sont conservés.

## Un moteur résident

- `GLPI-Pilot.exe` lance un processus privé qui charge le `llama.dll` du pack, la même version de llama.cpp (b12921) que `llama-completion`. Demandes et réponses passent par deux canaux anonymes hérités : aucun port, aucun service.
- Le moteur lit le même prompt, avec les mêmes lots, et applique les mêmes grammaires JSON que `llama-completion`. Avec le 2B, les contrôles obtiennent octet pour octet la sortie de `llama-completion`.
- Le modèle se charge à la première question, puis reste en mémoire. Un seul modèle est chargé à la fois : le moteur résident ne tourne jamais à côté d’un processus court.
- Rien d’une demande ne reste pour la suivante, en dehors de la partie constante décrite plus bas.

## La partie constante lue une seule fois

- Chaque demande au modèle commence par un texte fixe de l’application : les consignes système, puis le protocole de planification ou de synthèse. Le moteur garde l’état de llama.cpp à la fin de ce texte et le reprend aux demandes suivantes, qui ne lisent plus que la question et les observations.
- Seule l’application déclare cette partie constante, et seulement quand la demande commence exactement par elle. L’état gardé ne contient ni question, ni observation, ni brouillon, ni donnée GLPI : un contrôle échoue si un texte variable y entre.
- Le plan, la synthèse et la relecture ont chacun leur état : un plan qui suit une synthèse retrouve le sien. Huit états et 512 Mio au plus ; le moins récemment servi sort le premier. Tout est vidé quand le modèle est déchargé.
- Une demande reprise rend la même sortie que la même demande sur un moteur neuf.

## Quand le modèle est libéré

Le moteur résident s’arrête et rend sa mémoire :

- après cinq minutes sans génération ;
- au verrouillage de la session Windows ;
- au choix d’un autre modèle ;
- avant l’import ou l’installation d’un modèle, et avant une mise à jour ;
- à la fermeture de l’application.

L’arrêt attend toujours la fin de la génération en cours. La question suivante recharge le modèle.

## Annulation et arrêts inattendus

- **Interrompre** rend la main tout de suite. Le moteur arrête sa génération à l’étape de calcul suivante et garde le modèle. S’il ne répond pas dans la demi-seconde, il est arrêté de force, comme avant. Une annulation ne lance jamais de génération de repli.
- Après un arrêt inattendu du moteur résident, le processus court répond à la demande en cours et le moteur redémarre une fois, à la demande suivante. Après un second arrêt, le processus court répond jusqu’au redémarrage de l’application.
- Le processus court reste le repli quand le moteur résident ne peut pas reproduire exactement une demande, par exemple avec un périphérique de calcul choisi pour llama.cpp, et pendant l’import ou l’installation d’un modèle.

## Banc d’essai

- Chaque génération indique le moteur qui a répondu, les tokens repris de l’état gardé et si elle a payé le chargement du modèle. Les totaux comptent les générations de chaque moteur, les chargements payés et les tokens repris.
- La case **Répondre avec le processus court** passe un fichier de questions sur l’ancien moteur. `build-tools/relais_bench.py compare` met les deux rapports côte à côte. La [notice du banc d’essai](Banc-Relais.md#comparer-les-deux-moteurs) explique la comparaison et le sens du chargement pour chaque moteur.
- Le chargement du processus court est désormais la durée de son exécution hors lecture du prompt et génération. La 5.2.0 reprenait la ligne `load time` de llama.cpp, qui recouvre la lecture du prompt.

## Ce qui est mesuré

Sur un runner Windows x64 de GitHub Actions, processeur seul, avec Qwen3.5-2B Q4_K_M et le réglage actuel (`-b 256 -ub 128`) :

| Demande | Processus court | Moteur résident |
| --- | ---: | ---: |
| Premier plan, chargement compris | 7,5 s | 7,1 s, dont 1,0 s de chargement |
| Plan d’une autre question | 7,6 s | 1,5 s : 512 tokens repris, 57 lus |
| Synthèse | 6,7 s | 5,3 s |
| Premier plan de nouveau, après la synthèse | 7,5 s | 1,5 s : 512 tokens repris, 55 lus |
| Synthèse d’une autre question | 5,7 s | 3,1 s : 128 tokens repris, 109 lus |
| Équilibré, brouillon puis plan, second passage | 21,1 s | 8,3 s : 512 tokens repris deux fois |

Sur le 2B, l’état gardé pèse 26,5 Mo pour la tête du plan (512 tokens) et 21,8 Mo pour celle de la synthèse (128 tokens). Sa copie prend 24 ms, sa relecture 2 ms. Le moteur résident lancé par l’exécutable publié en fichier unique répond comme le processus court.

## Ce qui n’est pas mesuré

- Le 4B et le 9B. Pour le 9B, l’état gardé est estimé à 70 Mo pour la tête du plan et 57 Mo pour celle de la synthèse, d’après la structure du modèle.
- Un poste de travail réel : les durées ci-dessus viennent d’un runner de CI. Le banc d’essai permet de les mesurer sur votre poste, avec et sans la case du processus court.
- Le verrouillage réel d’une session Windows : les contrôles déclenchent le déchargement par l’état de session de l’application, pas par l’événement de Windows.
