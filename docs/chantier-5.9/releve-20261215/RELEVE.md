# GLPI-Pilot 5.9 · Relève Codex / Claude Code

15 décembre 2026 · [M4D135/GLPI-Pilot](https://github.com/M4D135/GLPI-Pilot) · [PR 21](https://github.com/M4D135/GLPI-Pilot/pull/21)

**Point de reprise — retrouver sur le Mac et le Spark les deux passages du jeu B, puis juger les réponses à l’aveugle avant de décider de publier.** L’utilisateur n’a aucun export à fournir. Poursuivre à partir des données existantes sur les machines. Aucun verdict global sur la version candidate à ce stade.

## À lire en premier par l’agent local

1. Préserver le travail de Claude. Examiner les répertoires de travail Git, les changements non enregistrés et les tâches de banc en cours. Ne pas réinitialiser un arbre existant. Identifier la tâche temporaire qui maintenait le HP éveillé, son propriétaire et son état. Éviter un second passage simultané. À la fin de la campagne, vérifier que le maintien temporaire a bien pris fin.
2. Chercher les objets locaux `d70cdf0` et `6ebb327`, les commandes de test, les manifests, les deux exports du **jeu fictif** et la consigne exacte du juge. Enregistrer les SHA complets, la filiation et les différences éventuelles entre les exécutables mesurés et les sources. Les deux SHA courts étaient introuvables sur GitHub au contrôle. La tête de la PR 21 était `32a964f79323a60ee1a4ac726305b0b47eb55c2b`. Ne pas supposer la filiation locale.
3. Comparer les 144 réponses de chaque version sous la même consigne, avec le même juge, sans dévoiler la version. Si la consigne historique reste introuvable, identifier clairement la nouvelle grille. Les données GLPI réelles, même pseudonymisées, restent sur le Spark. Ne faire sortir que les comptes agrégés des séries réelles.
4. Garder la série M inédite. Retrouver son protocole et son ordre de passage avant de la lancer. Ne pas lire ses questions pour ajuster le code. Ne pas déclarer la qualification terminée sur la seule base du nombre de cartes retrouvées.

## Charger les outils sans toucher à la copie de Claude

La branche de travail privée est [agent/releve-glpi-59-20261215](https://github.com/M4D135/GLPI-Pilot/tree/agent/releve-glpi-59-20261215/docs/chantier-5.9/releve-20261215). Le mode d’emploi détaillé est dans [LIRE-MOI.md](https://github.com/M4D135/GLPI-Pilot/blob/agent/releve-glpi-59-20261215/docs/chantier-5.9/releve-20261215/LIRE-MOI.md). Utiliser ce lot complet à la place du premier ZIP du juge.

Sur le Mac, depuis le dépôt GLPI-Pilot dont `origin` pointe sur M4D135/GLPI-Pilot, ouvrir un répertoire de travail séparé. Les commandes suivantes correspondent à un shell macOS.

```sh
git status --short --branch
git worktree list
depot=$(git rev-parse --show-toplevel)
branche=agent/releve-glpi-59-20261215
git fetch --no-tags origin "refs/heads/$branche:refs/remotes/origin/$branche"
racine=$(mktemp -d)
git worktree add --detach "$racine/controle" "refs/remotes/origin/$branche"
outils="$racine/controle/docs/chantier-5.9/releve-20261215"
cd "$outils"
python3 -B -m unittest -v test_reperer test_juge
python3 -B reperer.py --repo "$depot"
```

Garder le chemin de `racine` pour la session. Conserver les résultats durables dans un répertoire de campagne privé, hors de Git. Ne pas laisser les seules copies dans le répertoire temporaire. Sur le Spark, si nécessaire, placer uniquement les outils dans un emplacement de travail approuvé. Aucun accès distant, chemin machine ou identifiant n’est présumé ici.

## Mesures transmises par Claude

Ces chiffres proviennent de la relève initiale. Ils n’ont pas été recalculés à partir des sorties brutes dans cette session.

| Indicateur | d70cdf0 | 6ebb327 |
|---|---:|---:|
| Jeu fictif, compte annoncé | 134/144 | 141/144 |
| Durée totale du jeu fictif | 773 s | 752 s |
| Médiane du jeu fictif | 3,5 s | 3,1 s |
| Cartes interdites | non rapporté | 0 |
| Attendus réels N / D / U | 42 / 10 / 10 | 42 / 11 / 10 |
| Juge étendu N | 48/49 | 48/49 |
| Juge étendu D | 14/17 | 15/17 |
| Juge étendu U | 13/13 | 13/13 |
| Durées N / D / U | 564 / 202 / 190 s | 574 / 208 / 193 s |
| Juge Codex sur la candidate fictive | — | aucun avis fourni |

Claude rapporte D06 retrouvé et aucune perte d’attendu. Le gain annoncé sur le jeu fictif est de sept cas et sa durée diminue de 21 s. Les trois séries réelles totalisent 975 s contre 956 s, soit **19 s de plus**. Une seule comparaison ne suffit pas pour attribuer cette variation au changement de code. Contrôler la dispersion et la charge si elle se répète.

Le compte de 141/144 ne prouve pas que 141 tickets ont été montrés. La référence contient 120 questions avec un attendu et 24 sans carte, dont 12 vagues et 12 hors bibliothèque. Si les 24 abstentions ont réussi et si le calcul est identique, 141 correspondrait à 117/120 et 24/24. Vérifier cette décomposition sur les exports. L’absence de carte explicitement interdite ne garantit ni l’absence d’autres cartes hors sujet ni la fidélité des réponses.

## Ce qui est prêt sur la branche de relève

La branche part de `32a964f`, sans fusion ni changement de la PR 21, de `main`, du moteur de recherche, de KBZA ou des workflows. Aucun exécutable Windows ni release n’a été produit. Les commits sont indépendants par fonction. Avant tout report sur le travail de Claude, vérifier localement ce qui existe déjà.

| Révision | Fonction | Validation |
|---|---|---|
| [31b8066](https://github.com/M4D135/GLPI-Pilot/commit/31b806627bc84d0d198e034da580f59cc88fbb12) | Option `--strict-tickets` du comparateur, documentation et tests | 3 nouveaux tests, dont deux questions dont les tickets échangent leur résultat à total et verdicts constants |
| [c2ddc09](https://github.com/M4D135/GLPI-Pilot/commit/c2ddc09e83ed8f0622bbf038270ded11ea638192) | Le journal privé garde les incidents listés et les cartes proches locales, y compris les passages. Le score natif et le rapport à transmettre gardent leur logique. | Diff et types relus, application et retour arrière du correctif vérifiés sur les fichiers sources. Test C# ajouté, à compiler et exécuter. |
| [c1fe728](https://github.com/M4D135/GLPI-Pilot/commit/c1fe728a6f3019bcfaa10d2f92ad95b8d579c40e) | Repérage local, 12 jeux fictifs figés, génération du rejeu, relecture à l’aveugle et vérification des avis | 15 tests du juge et 6 du repérage, sur des données simulées |

### Résultats vérifiés ici

- 30 tests Python d’origine réussis sur le banc et le journal. Trois nouveaux tests en échec avant ajout de l’option, puis 33 réussites. Sur l’ancien mode strict, deux questions déjà en échec pouvaient échanger le ticket retrouvé et garder 1/2 avec un code 0. Le nouveau contrôle signale la perte même si une autre question progresse. L’ancien mode reste disponible.
- **54 tests Python réussis** au second passage sur les fichiers relus depuis GitHub, dont 33 du dépôt et 21 des outils de relève. L’appel Codex est simulé dans ces tests. Ils ne mesurent aucune réponse de la candidate.
- Sur six exemples de contrôle fabriqués séparément, un premier lecteur a repéré deux inventions et une carte étrangère mais a omis le conflit de statut. Après clarification de la consigne, un second lecteur indépendant a repéré les deux inventions, la carte étrangère et le conflit. Ces exemples ne sont pas les sorties du HP.
- 57 modules JavaScript et trois scripts de test vérifiés par `node --check`. Le lanceur Chromium ne trouvait pas son exécutable et le navigateur de contrôle n’a pas rejoint la page locale. Aucun parcours visuel n’est validé ici. Le SDK .NET 10 était absent. Les contrôles C# et le raccord entre le banc et les cartes affichées restent ouverts.
- Aucun accès au Mac, au HP ni au Spark dans cette session. Aucun journal réel consulté, aucun jugement des 288 réponses historiques, aucune publication, aucune modification du maintien en éveil. Le refus de `gpt-6.3-astra` a été rapporté par Claude. Aucune disponibilité de modèle de remplacement n’a été vérifiée sur le compte local.

### Contrôles à exécuter dans le répertoire séparé

```sh
cd "$racine/controle"
python3 -B -m unittest discover -s tests/ReleasePackChecks -p 'test_relais_bench.py'
python3 -B -m unittest discover -s tests/ReleasePackChecks -p 'test_relais_journal.py'
dotnet --version
dotnet run -c Release --project tests/TicketResolutionChecks
dotnet run -c Release --project tests/RuntimeSessionChecks
dotnet build -c Release src/GlpiPilot/GlpiPilot.csproj
node tests/TicketResolutionChecks/relais-ui.cjs
```

Le dépôt indique .NET 10.0.401 avec `latestFeature`. Le test Web utilise Playwright et Chromium. Le cas échéant, utiliser les variables existantes `GLPI_TEST_PLAYWRIGHT_MODULE` et `GLPI_TEST_CHROMIUM` avec les chemins de l’installation locale.

Sur une bibliothèque de test, reproduire trois cas. Une réponse rédigée avec une carte secondaire doit conserver le numéro et les passages dans `cartesProches`. Une liste d’incidents sans source doit conserver `listed` dans l’ordre. Le même numéro présent dans les deux champs compte une seule fois. Une question vague sans carte doit rester vide. Contrôler que ces champs privés sont absents du rapport partageable. La capture détaillée vise la voie locale. En direct, seul le relevé des incidents listés est ajouté. Ce changement ne reconstruit aucune sortie historique.

## Déroulé de la qualification

### A. Rechercher les preuves sans rejouer d’abord

Sur chaque machine concernée, limiter le repérage aux répertoires des essais fictifs connus du projet. L’outil ignore les noms privés et les dossiers de séries réelles. Un résultat vide ne signifie pas que les journaux ont disparu. Pour des fichiers explicitement privés, vérifier sur leur machine de confiance la provenance du passage et la séparation du corpus avant toute extraction.

```sh
cd "$outils"
python3 -B reperer.py --repo "$depot" /chemin/essais-B
```

Pour chaque version, retrouver SHA complet, version exacte de l’exécutable, profil, modèle et quantification, réglages de réflexion, température, BGE, reclasseur, matériel, alimentation, charge, version de la bibliothèque et ordre des questions. Comparer les manifests et empreintes. Un nom de fichier ressemblant au commit ne suffit pas. Si les objets sont présents, comparer les différences locales depuis la base commune et s’assurer que le code a bien été mesuré sans changement non enregistré.

Le référentiel agrégé correspond aux 12 branches `essai/b-*`, dont l’exception `essai/b-9` et son fichier `essai/9.json`. Les URL immuables sont dans `reference.json`. Avec des fins de ligne LF, le fichier a pour empreinte SHA-256 `f581d582dae607205b5ee53743377ed33d7906813d9223a0107aaa26895542b0`. Il contient 288 tickets, 144 questions, 12 relances et 17 références interdites.

Six relances ne suivent pas immédiatement leur parent dans l’ordre numérique. Contrôler B01-09 → B01-01, B05-09 → B05-03, B07-09 → B07-01, B10-09 → B10-05, B11-09 → B11-06 et B12-09 → B12-05. B07-09 et B09-09 ont le même libellé et des parents différents. Ce risque est établi pour un rejeu naïf, pas pour la campagne historique dont l’ordre reste à vérifier.

### B. Si les réponses existent

Utiliser les sorties déjà produites. Renseigner les chemins authentifiés dans les commandes suivantes. Le répertoire de comparaison doit être neuf.

```sh
python3 -B juge_b.py preparer /essais-B/d70cdf0.jsonl /essais-B/6ebb327.jsonl /travail/comparaison
```

Les anciennes sorties privées du banc peuvent omettre les incidents listés. Ne pas transformer une donnée manquante en liste vide. Ne pas confondre candidat lu, source citée et carte effectivement affichée. Si seuls les comptes ont été conservés, la qualification sémantique reste impossible sur ces fichiers.

Utiliser 48 contextes indépendants de six réponses, en gardant la clé de correspondance à l’écart. Lancer le premier lot avec un juge disponible, vérifier la structure puis poursuivre avec le même modèle et la même consigne. Claude Code peut importer ses avis par lot. Le mode Codex accepte un modèle explicite et reprend les lots déjà contrôlés. Voir le guide pour les commandes. Aucune donnée réelle dans ces lots.

```sh
python3 -B juge_b.py bilan /travail/comparaison
```

Vérifier 288 avis distincts, les pertes par identifiant, les cartes interdites, les autres hors-sujets, les affirmations sans preuve, les citations tronquées, les réponses incomplètes et les verdicts contradictoires sur des contenus identiques. Arbitrer les incertitudes. Un code 0 du bilan atteste un calcul achevé. La décision de publication reste séparée.

Pour les seuls rapports natifs `glpi-aipilot-banc/1` comparables, exécuter localement la commande suivante. Elle vérifie le booléen `ticketAttendu` par identifiant de question. Elle ne reconnaît pas les exports de réponses brutes.

```sh
python3 -B "$racine/controle/build-tools/relais_bench.py" compare /travail/avant.json /travail/apres.json --strict-tickets
```

### C. Si les preuves sont incomplètes

Chercher en priorité le script de passage du Mac ou du Spark. Si nécessaire, refaire les deux versions dans des répertoires séparés avec les mêmes paramètres. Si le journal complet requiert une instrumentation supplémentaire, appliquer la même instrumentation contrôlée des deux côtés et identifier les nouveaux binaires. Garder les mesures historiques séparées. Pour un nouveau rejeu du banc natif, le fichier suivant conserve les libellés et place chaque relance immédiatement après son parent.

```sh
python3 -B juge_b.py rejeu /travail/questions-B.json
```

Le fichier généré a pour empreinte SHA-256 `261ac2850027597f3993a5f026ff5616bda56faee845e17c3da4fafb6ce1ad4d`. Les identifiants sont minuscules pour le parseur du produit. La commande génère les questions et les attentes de numéro. La bibliothèque fictive doit exister séparément. La création d’un nouveau banc ne récupère pas le code absent des deux versions.

## Les trois écarts à examiner

Les constats de code ci-dessous concernent exclusivement la base GitHub `32a964f`. Les traces de `6ebb327` sont nécessaires pour déterminer la cause sur le HP.

| Cas | Preuve | Diagnostic à conduire |
|---|---|---|
| [B02-06 · 218](https://github.com/M4D135/GLPI-Pilot/blob/72b7989067493b41ffd149dcf44eda1366741aad/essai/02.json#L471) | Le scan bloque à 98 % avec un fichier vide. Le suivi du 14 mai confirme seul la reproduction sur les deux clés. | [Le lecteur d’incidents](https://github.com/M4D135/GLPI-Pilot/blob/32a964f79323a60ee1a4ac726305b0b47eb55c2b/src/GlpiPilot/Core/RelaisIncidentIntent.cs#L354-L357) consulte titre et description. Repérer 218 dans la recherche, le classement, l’avis puis les cartes. Si la perte vient du contexte limité, comparer un extrait pertinent de suivi, sans changer les droits ni les critères de preuve. |
| [B08-05 · 817](https://github.com/M4D135/GLPI-Pilot/blob/aff1934d680e04aa580246528a315a0b02055377/essai/08.json#L459) | Demande « en cours » et ticket « en attente ». Le disque revient après dix secondes, cause indéterminée. | [Le filtre](https://github.com/M4D135/GLPI-Pilot/blob/32a964f79323a60ee1a4ac726305b0b47eb55c2b/src/GlpiPilot/Core/RelaisIncidentIntent.cs#L233-L242) distingue les états 2/3 et 4. Conserver le score brut. La nouvelle grille place ce cas en arbitrage et limite temporairement les bonnes réponses à 143/144. Tester « encore ouvert » seulement dans une variante distincte sur les deux versions. |
| [B09-02 · 907](https://github.com/M4D135/GLPI-Pilot/blob/164ba7dbab2e4cbce0e7206b41afa67948977806/essai/9.json#L360) | Le bas des diapositives est rogné. Solution documentée avec surbalayage désactivé, mode Pixel pour pixel et contrôle sur mire. | [Le reclasseur](https://github.com/M4D135/GLPI-Pilot/blob/32a964f79323a60ee1a4ac726305b0b47eb55c2b/src/GlpiPilot/Core/RelaisSearch.cs#L149-L170) reçoit le titre et un extrait. Vérifier le rang du 907 parmi les candidats, sa conservation, les pièces lues et la citation. Si le symptôme manque au classement, comparer un extrait de description sans modifier le texte utilisé comme preuve de solution. |

Une position absente dans une trace limitée ne prouve pas qu’un ticket n’a jamais été examiné. Mesurer chaque modification générale isolément, avec cas voisins et contre-exemples. Aucune exception par numéro, thème ou phrase du banc dans le moteur.

## Clôture à transmettre

Consigner les SHA complets et la provenance, les effectifs et scores par version, les gains et pertes individuels du seul jeu fictif, le juge réellement utilisé, les arbitrages, les essais C# et Windows, la décision motivée sur le candidat, l’état de M et du maintien en éveil. Pour les séries réelles, ne transmettre que les agrégats autorisés. Ne pas fusionner ni publier automatiquement. Conserver la branche de relève distincte du candidat tant que les vérifications restent ouvertes.
