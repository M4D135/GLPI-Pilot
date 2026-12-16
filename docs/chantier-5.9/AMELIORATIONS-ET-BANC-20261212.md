# GLPI Pilot IA 5.9 — corrections et qualification du 12 décembre 2026

Le candidat applicatif est `694db34b6a661009f6cdf61903c6c9e93eb9257a`, arbre `8c1056490dc4ed6c37267ab59c319ec238f618ba`. La comparaison sur le corpus privé part de `7f5ff2f5b2b4545c21df69ef5aa1474ae4377d04`. Le lot regroupe les correctifs des branches techniques au-dessus de la PR #13 et s’y ajoute sans fusion sur les branches de diffusion.

## Périmètres vérifiés

| Poste | Responsable du lot | Travail livré |
|---|---|---|
| Mac | Intégration Codex et lot mesures | Réunion des branches sur un worktree dédié, correctifs de recherche, contrôles Chromium, modèles 4B et 9B |
| Spark | Lot corpus et intégration | Source pseudonymisée corrigée, projection et lectures des passages, comparaison de classement, contrôle du profil Utilisateur et suites .NET |
| HP Windows Intel | Lot packs | Construction des deux éditions depuis l’objet Git exact, contrôles de contenu, harnais OpenCode et parcours natifs consignés ci-dessous |

## Changements applicatifs

| Fonction | Comportement vérifié | Commits du candidat |
|---|---|---|
| Bibliothèque plein texte | Un passage qui réunit tous les mots recherchés remonte avant un résultat partiel. Les familles de termes déjà connues du produit interviennent ensuite, puis le classement BM25 départage les résultats. Les cartes montrent le passage qui a justifié le classement, avec priorité aux solutions dans la vue Résolution. La pagination, les filtres et la recherche par numéro sont conservés. | `1d0b72f`, `dea5919` |
| Réponse et preuves | Les citations des dossiers regroupés restent attribuées au bon ticket. Si la demande porte sur une action, une clôture purement administrative ne compte plus comme procédure. Une demande de statut peut toujours utiliser cette clôture. | `e1293a4`, `7f5ff2f`, `694db34` |
| Tickets proches | Si le moteur ne confirme pas la solution mais a trouvé des dossiers voisins, il l’indique et peut afficher au technicien un extrait de description ou de solution avec sa rubrique. Les nouvelles cartes respectent les droits du profil et les vérifications de fraîcheur. | `50bacf8` |
| Génération locale | Le second passage de rédaction reprend la question et ses sources. Le brouillon reste borné, ses délimiteurs sont neutralisés et seule la réponse finale est diffusée dans ce mode. Le nettoyage préserve les phrases visibles entre deux blocs de réflexion. | `9f58b19`, `c2e8409`, `095f8d6`, `657c667` |
| Harnais OpenCode | Une annonce de recherche sans consultation ni réponse déclenche une seule relance dans la même session, sous le même budget. La réponse reste soumise au contrôle de ses sources. | `85a52b8`, `75c57db` |
| Préparation de KBZA | La copie et la relecture du contenu utilisent le même descripteur de destination. Les vérifications d’empreintes des deux côtés, les refus d’écrasement et l’annulation restent actifs. | `21f8b41` |
| Banc | Un scénario peut désormais exiger l’ensemble exact des tickets cités. Le rapport identifie la révision réellement évaluée. | `2f5c919`, `ea29093` |

## Recherche mesurée sur 878 tickets

Les 878 dossiers pseudonymisés ont été projetés en 5 614 fragments applicatifs. Le plein texte interroge tout le fonds. Dans le parcours de résolution, les 19 tickets résolus et les 16 clos ont reçu un vecteur BGE. Le profil utilisé est Technicien. Les 1 683 tâches marquées privées sont exclues de la projection.

| Épreuve | Nombre de tickets attendus | Premier rang avant → après | Parmi les dix premiers avant → après |
|---|---:|---:|---:|
| Trois indices tirés de la description | 425 | 166 → 348 | 356 → 424 |
| Un terme remplacé dans la description | 236 | 35 → 66 | 131 → 149 |
| Indices tirés d’un suivi exclu de l’index | 329 | 13 → 15 | 58 → 59 |
| Suivi exclu et un terme remplacé | 222 | 11 → 10 | 29 → 28 |

Les trois indices de description favorisent le recouvrement lexical. Le contrôle complémentaire retire les 2 014 suivis avant d’indexer les 878 tickets et mesure le rapprochement avec les autres champs. Un autre ticket remonté dans la liste peut aussi être pertinent. La réexécution du protocole livré a reproduit chaque rang agrégé sur les deux jeux.

Les compteurs et le projet de rejeu lexical sont conservés avec les preuves de cette campagne. [Données agrégées du dialogue](../benchmarks/evidence/2026-12-12-banc-tickets/dialogue.json), [comparaison du classement](../benchmarks/evidence/2026-12-12-banc-tickets/classement.json), [contrôle avec suivis masqués](../benchmarks/evidence/2026-12-12-banc-tickets/classement-suivis-masques.json), [protocole reproductible](../benchmarks/evidence/2026-12-12-banc-tickets/protocole/protocole.md).

## Qualité des réponses

| Épreuve sur le mini Qwen3.8-4B, CPU du Spark | Satisfaisantes | Partielles | En échec |
|---|---:|---:|---:|
| 14 questions sans reclasseur · référence | 4 | 3 | 7 |
| Les mêmes 14 questions · candidat | 6 | 6 | 2 |
| 4 questions avec reclasseur · référence | 0 | 1 | 3 |
| Les mêmes 4 questions · candidat | 1 | 2 | 1 |

Sur 18 passages appariés, huit verdicts progressent, neuf restent stables et un recule. Le candidat livre quinze extraits de cartes proches dont le texte a été confirmé dans les dossiers sources. Il répond correctement à une demande de procédure documentée qu’il refusait à la référence et peut maintenant reconnaître qu’un réglage précis reste inconnu. Il cite encore deux dossiers étrangers à une demande d’accès. Une formulation vague affiche désormais des tickets proches alors que la référence demandait de préciser. Les dossiers ouverts sont accessibles au plein texte, tandis que le parcours de résolution se limite aux résolus et clos.

La relecture est celle de Codex, à partir de questions et de passages attendus fixés avant l’exécution. Les quatre passages avec reclasseur constituent un sous-ensemble des quatorze questions. La médiane sans reclasseur passe de 29,9 à 17,9 secondes dans ces exécutions CPU sur machine partagée. Les deux recherches instrumentées font partie du chronométrage. Les quatre variantes reclassées déclenchent quatre appels et quarante paires pour chacune des versions.

## Contrôles automatisés

Sur le Spark, le candidat réussit 80/80 contrôles de résolution, 53/53 de bibliothèque SQLite, 17/17 de composants, 82/82 de dialogue, 16/16 de mémoire et 5/5 sessions KBZA avec le composant privé. La suite de génération valide 172 assertions. Les parcours spécifiques du harnais donnent 21/21 et le profil utilisateur 3/3. Ces suites se recouvrent en partie. Les suites Python des packs, de Cygwin et des scripts Windows donnent 101, 12 et 16 réussites. Les contrôles KBZA sur Mac avec les sources exactes donnent 47/47. L’interface de l’Assistant a passé ses scénarios dans Chromium, y compris les cartes d’extraits et l’isolement des profils.

Les commandes réellement utilisées comprennent les suivantes, exécutées avec le SDK épinglé par `global.json`, le composant privé et les sources vérifiées aux emplacements du banc.

```sh
dotnet run --no-build --project tests/TicketResolutionChecks
dotnet run --no-build --project tests/TicketResolutionChecks -- --harnais
dotnet run --no-build --project tests/TicketResolutionChecks -- --user-harness
dotnet run --no-build --project tests/TicketLibraryChecks
dotnet run --no-build --project tests/ComponentChecks
dotnet run --no-build --project tests/RelaisGenerationChecks
dotnet run --no-build --project tests/ChatbotMasterChecks
dotnet run --no-build --project tests/RuntimeSessionChecks -- --relais-memory-only
dotnet run --no-build --project tests/RuntimeSessionChecks -- --kbza-only
python3 -m unittest discover -s tests/ReleasePackChecks -p 'test_*.py'
python3 -m unittest discover -s tests -p test_kbza_cygwin.py
python3 -m unittest discover -s tools/kbza/windows -p 'test_*.py'
python3 -m unittest discover -s tools/kbza -p 'test_*.py' -v
node tests/TicketResolutionChecks/relais-ui.cjs
```

Le classement plein texte a une régression synthétique qui échoue sur le code précédent puis passe sur le candidat. Une première exécution de la suite Python KBZA sur Mac a rencontré le préfixe temporaire symbolique du système. La reprise en répertoire physique privé a exécuté les 47 contrôles.

## Contrôles sur les modèles locaux du Mac

Sur Apple M5, le parcours final du 4B réussit les trois questions jugées avec et sans reclasseur. Le suivi supplémentaire retrouve le contexte et reste observé sans verdict. La question sur le capteur CIS cite le seul ticket synthétique pertinent, avec un extrait exact. Elle prend 13,99 s sans reclasseur et 18,23 s avec, dont respectivement 4,75 s et 5,49 s avant le premier passage. La question hors sujet entraîne une abstention sans citation. Les cinq comparaisons strictes de ce parcours renvoient 0.

Le 9B a été éprouvé sur la révision intermédiaire `7f5ff2f`, qui contient les changements du moteur de rédaction. En mode approfondi il réussit 4/4 sur l’adresse, la version récente, l’absence de source et les sources contradictoires. Le mode équilibré réussit 1/4 avec trois expirations à 240 s. La comparaison stricte du mode équilibré signale une régression sur l’absence de source. Les deux reprises après annulation réussissent. La charge système observée sur dix cœurs a varié de 11,34 à 243,73 tâches sur une minute, médiane 39,47. Ces résultats ne justifient pas de changer le profil par défaut ni d’activer systématiquement le reclasseur.

Le 35B et une génération CUDA sur poste Windows NVIDIA restent hors qualification matérielle. Le précédent passage sur Windows Intel a établi le repli CPU. Les résultats Linux ou Mac ne constituent pas une mesure de la mémoire GPU de ce poste.

## Visibilité des tickets

Sur trois questions posées avec le profil Utilisateur, le même fonds ne comporte aucune solution dont la publication est attestée. Le candidat a rendu trois fois le message d’absence de solution publiée. Les réponses et cartes ne contenaient aucun extrait, lien ou identifiant de ticket. Pour deux des mêmes questions, le profil Technicien avait cité une source vérifiée. Le contrôle a exercé le cœur C# et ses données de sortie destinées à l’interface.

## Windows Intel et archives 5.9.0

Le HP de test utilise Windows 11 Pro x64, un Intel Core i5-1335U, un circuit graphique Intel et 16 Go de RAM. Les deux ZIP viennent du candidat exact. Ils ont été contrôlés par le vérificateur de contenu du dépôt et par les empreintes des archives. Le composant privé comprend BGE, OpenCode et KBZA. Les poids d’un modèle de conversation restent une installation volontaire. Les exécutables de ce banc privé sont sans signature Authenticode.

| Archive | Octets | SHA-256 | Contrôles natifs réussis |
|---|---:|---|---:|
| PROD | 2 006 994 809 | `d1fde62953a8b2e18fa65d4cb10d69eaebdd541e780c722f109c7756376cb470` | 108/108 |
| PROD-LIGHT | 1 552 233 837 | `642baecb3fec4bc8c20691b51d12161766e3d2e1f8473c9670912772bbc0db9f` | 108/108 |

Le parcours natif démarre le fichier exécutable extrait de chaque ZIP. Le reçu distingue les assertions observées, les chronométrages et l’état final de chaque édition. Les contrôles portent notamment sur la fenêtre visible, le réglage OpenCode, l’installation volontaire du modèle, la réouverture et la poursuite d’une conversation, les droits Utilisateur et le PDF.

| Préparation privée KBZA | Référence à froid | Candidat à froid | Référence sur profil conservé | Candidat sur profil conservé |
|---|---:|---:|---:|---:|
| PROD | 61,56 s | 30,85 s | 14,54 s | 159,54 s |
| PROD-LIGHT | 68,93 s | 30,91 s | 13,33 s | 161,45 s |

Le chronométrage compare le même événement `kbza-runtime-ready` sur ce HP à celui des ZIP précédemment testés du commit `5fcf6b4`. Une exécution par édition et par état de profil a été observée. Le scénario de conversation complet possède son propre compteur.

Le harnais OpenCode a utilisé le véritable moteur CPU et les poids mini du catalogue sur le poste. Les résultats par tour sont consignés dans les preuves.

- Tour 1 · réponse oui · appels 0 · recherche poursuivie non · citations comptées 0 · arrêt fin normale.
- Tour 2 · réponse oui · appels 1 · recherche poursuivie non · citations comptées 1 · arrêt fin normale.
- Tour 3 · réponse oui · appels 1 · recherche poursuivie non · citations comptées 1 · arrêt fin normale.
- Tour 4 · réponse oui · appels 0 · recherche poursuivie non · citations comptées 0 · arrêt fin normale.

Dans les quatre tours ACP réels, la salutation utilise le nom « GLPI-AIPilot ». La question VPN donne une procédure reliée au ticket synthétique 42, au lieu de l’annonce de recherche observée dans la référence. L’assistant y propose ensuite un aperçu de clôture alors que le ticket est déjà clos. Aucune action n’a été effectuée. La lecture explicite restitue bien « relancer le client » et la demande de météo est déclinée. Les quatre tours ont terminé en 113,58 s pour l’ensemble du diagnostic, avec deux consultations de la fixture et aucun processus restant. Le modèle a répondu directement à ces questions. La branche de relance après une annonce seule est couverte par les tests ciblés.

La préparation à froid de KBZA est plus rapide dans les deux éditions de ce passage. La reprise en fenêtre prend 159,54 s en PROD et 161,45 s en PROD-LIGHT. L’essentiel de l’attente, respectivement 156,20 s et 158,05 s, se situe entre les deux demandes de statut. Aucun motif de rejet du cache n’est enregistré sur ce chemin réussi.

La contre-mesure utilise `RuntimeSessionChecks --kbza-windows-prepare` hors interface. Un dossier privé neuf donne 65,33 s pour l’initialisation, puis 28,05 s et 8,45 s dans deux processus distincts du candidat. Les deux fichiers repères gardent leurs identités NTFS et aucun dossier de runtime n’a été invalidé. L’ancien exécutable `5fcf6b4`, relancé sur la même copie et le même composant, termine en 6,46 s. Ces essais confirment la réutilisation physique. La cause de l’attente plus longue dans le parcours graphique reste indéterminée.

Les deux éditions ont conservé leur empreinte après leur exécution. Le poste Windows conserve les ZIP testés dans le dossier `glpi-v2/694db34b6a66/src/artifacts/windows-ci/release` du compte de qualification.
