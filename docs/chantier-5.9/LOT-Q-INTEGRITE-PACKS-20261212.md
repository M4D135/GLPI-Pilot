# GLPI-Pilot IA — intégrité des packs et relais Codex

## État de cette livraison

Audit du 12 décembre 2026 à partir de `main`, commit `0519cb4b7453908639503bde306f5eb5399f71ad`.
Travail proposé sur `agent/chatgpt-59-integrite-20261212`, pour relecture en PR brouillon.
Cette livraison ne construit ni ne publie de pack 5.9. Elle corrige trois défauts vérifiés et précise les conditions de la qualification suivante.

Trois agents ont travaillé en parallèle sur le pack, le runtime et les bancs de mesure. Le banc et le contrat KBZA ont reçu une seconde lecture indépendante. Aucun contact direct avec la session Claude Code de l'application Codex sur le Mac n'a été établi depuis l'environnement Linux utilisé ici. Ce document et la PR servent de passation sur le dépôt.

## 1. Le banc strict refusait trop peu de pertes de preuve

Dans [`build-tools/relais_bench.py`](../../build-tools/relais_bench.py), la comparaison ne considérait que les questions communes aux deux rapports et les transitions d'une réussite vers un échec ou une erreur. Une question réussie devenue ignorée, simplement observée ou absente du nouveau rapport laissait `compare --strict` sortir avec le code 0. Un rapport explicitement interrompu pouvait lui aussi passer.

Le comportement devient :

| Situation | Comparaison descriptive | Comparaison `--strict` |
| --- | --- | --- |
| Anciennes réussites conservées | Code 0 | Code 0 |
| Réussite devenue échec ou erreur | « RÉGRESSION », code 0 | Code 1 |
| Réussite ignorée, observée ou absente | « PREUVE PERDUE », code 0 | Code 1 |
| Un rapport déclare `complet: false` | « COMPARAISON PARTIELLE », code 0 | Code 2 |

L'interruption prend la priorité sur le code 1, mais les pertes déjà constatées restent affichées. Les anciens rapports sans champ `complet` restent compatibles. Ajouter une question, retirer une question auparavant non réussie ou changer le nom du modèle ne suffit pas à créer une régression. Un identifiant réutilisé doit toujours désigner la même question et les mêmes critères.

Les nouveaux contrôles invoquent la vraie CLI avec des fichiers JSON temporaires. Avant correction, ils reproduisent sept assertions en échec ; après correction, les treize tests du fichier passent. Le [guide du banc](../Banc-Relais.md) décrit les codes de sortie et leurs limites.

## 2. Le staging KBZA doit appliquer le contrat du démarrage Windows

[`tools/kbza/stage.py`](../../tools/kbza/stage.py) acceptait un lanceur sans `inventorySha256` et un inventaire sans exécutable de rôle `id`. Or [`RelaisKbzaWindows.PrepareAsync`](../../src/GlpiPilot/Core/RelaisKbzaWindows.cs) exige les deux avant de préparer la mémoire privée du compte. Un composant pouvait donc être accepté par le staging puis refusé au démarrage.

La vérification du runtime est isolée dans `runtime_files`, toujours appelée par la vérification complète du composant. Elle exige désormais :

- le même `inventorySha256` que l'inventaire approuvé indépendamment ;
- exactement un exécutable pour chacun des rôles Python, Cygwin, Git, cygpath et id.

Les contrôles des 135 sources épinglées, de la notice, des empreintes, des fichiers supplémentaires, des données utilisateur et de la qualification Windows restent dans la vérification complète. Le producteur `build-tools/kbza_cygwin.py` était déjà conforme : aucun pin ni composant produit n'est modifié.

Les cinq tests `RuntimeContract` utilisent des octets synthétiques non exécutables. Ils prouvent le contrat de staging, pas le fonctionnement de Cygwin ou de KBZA sur Windows. Les trois tests intégrés existants gardent leur exigence de vraies sources `GLPI_KBZA_SOURCE` ; ils ne sont pas transformés en tests ignorés lorsque ces sources manquent.

## 3. Un reçu OpenCode partiel doit permettre une réinstallation

Dans [`RelaisHarnessComponent.Read`](../../src/GlpiPilot/Core/RelaisHarnessComponent.cs), `receipt.Archive.Equals(...)` levait une `NullReferenceException` lorsque le JSON ne contenait pas `Archive` ou lui donnait la valeur `null`. L'erreur pouvait remonter pendant la lecture du statut de l'assistant.

La comparaison statique `string.Equals` refuse maintenant ce reçu sans exception inattendue. Le contrôle des autres champs et des empreintes reste appliqué.

Le test existant de l'installation OpenCode couvre désormais huit reçus incomplets : quatre champs, chacun absent puis nul. Il vérifie le refus de l'installation annoncée, du démarrage et de l'activation, y compris après une vérification mise en cache, puis la réinstallation et l'activation normales. Ce test C# est écrit et relu, mais n'a pas été exécuté ici : aucun SDK .NET n'est installé.

## Validation réalisée

Environnement des contrôles exécutés : Linux x86_64, Python 3.12. Aucune qualification distante n'a été lancée manuellement.

| Suite | Résultat |
| --- | --- |
| `python3 -B -m unittest discover -s tests/ReleasePackChecks -p 'test_*.py'` | 98 tests réussis, contre 93 avant les ajouts |
| Depuis `tools/kbza` : `python3 -B -m unittest test_stage.RuntimeContract -v` | 5 tests réussis |
| `python3 -B -m unittest discover -s tests -p test_kbza_cygwin.py -v` | 12 tests réussis |
| `python3 -B -m unittest discover -s tools/kbza/windows -p 'test_*.py' -v` | 16 tests réussis |
| **Total des suites ci-dessus** | **131 tests Python réussis** |

Les tests du dossier `windows` ont tourné sous Linux : ils vérifient notamment qu'un autre système ne se déclare jamais qualifié Windows. Ils ne constituent pas une qualification du runtime Windows.

Le push de la branche a ensuite déclenché automatiquement le [contrôle court d'interface 48956950740](https://github.com/M4D135/GLPI-Pilot/actions/runs/48956950740), sur `61ee53335648d0dc6fd2d57041c0ada9fda7f927`. Ses cinq jobs n'ont exécuté aucune étape : GitHub Actions signale un paiement échoué ou un plafond de dépenses insuffisant, sans préciser laquelle de ces causes s'applique. Ce run ne constitue donc ni une validation ni un échec fonctionnel du candidat. Aucune relance, modification de facturation ou de visibilité n'a été effectuée.

À exécuter avec le SDK .NET du dépôt :

```bash
dotnet run --project tests/TicketResolutionChecks/TicketResolutionChecks.csproj -- --harnais
```

## Blocage de reconstruction : révision KBZA absente du dépôt accessible

Le pin [`tools/kbza/upstream.json`](../../tools/kbza/upstream.json) désigne `eb476750d385bd7911fe1b364b14ba60db80aec8`. Lors du contrôle du 12 décembre, l'API du dépôt privé `M4D135/kbza` répond « No commit found » pour ce SHA. Son `main` accessible reste à `01dd0682aec02d75b2daf6be92910b8eada50c0e`.

Huit blobs de l'allowlist épinglée ne sont pas accessibles non plus ; les 127 autres correspondent à la version distante précédente :

1. `product/src/kbza_core/assets/workbench.html`
2. `product/src/kbza_core/assets/workbench.js`
3. `product/src/kbza_core/conversation_api.py`
4. `product/src/kbza_core/conversation_import.py`
5. `product/src/kbza_core/conversation_import_native.py`
6. `product/src/kbza_core/host_registry.py`
7. `product/src/kbza_core/transcript_antigravity.py`
8. `product/src/kbza_core/transcript_native.py`

Il faut retrouver les sources exactes dans le travail local de Claude et rendre cette révision disponible dans le circuit privé autorisé, puis vérifier toutes les empreintes. L'absence distante peut venir d'un commit local non poussé ; cette cause n'a pas été établie. Ne pas remplacer le pin par une ancienne version pour obtenir un contrôle vert.

Une fois la source exacte disponible, depuis la racine GLPI-Pilot :

```bash
GLPI_KBZA_SOURCE=/chemin/source-audit python3 -m unittest discover -s tools/kbza -p 'test_*.py' -v
```

La qualification du vrai composant et des deux packs doit ensuite tourner sur Windows, avec les commandes et garde-fous du dépôt. Le candidat actuel n'apporte aucune preuve de ce parcours.

## Politique du pack et CUDA

Les packs 5.9 doivent conserver la politique depuis la 5.8 : KBZA, BGE et OpenCode inclus, aucun poids de modèle de chat ni donnée personnelle. L'archive séparée Qwen3.5-2B appartient à l'ancien inventaire ; `release58_policy.model_archive()` ne la propose plus à partir de 5.8. Les [notes 5.9](../RELEASE-5.9.0.md) sont corrigées sur ce point.

Le runtime embarqué reste CPU. Les chemins résident, embeddings, reclasseur et OpenCode ne deviennent pas GPU par le seul ajout de DLL. Le choix du runtime et du périphérique devra être transmis de façon cohérente, avec retour CPU explicite et diagnostic du backend réellement utilisé.

La [release officielle llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077) contient déjà des archives publiques Windows CUDA 12.4 et 13.5 ainsi que leurs runtimes. Leurs tailles et SHA-256 ont été vérifiés dans les métadonnées officielles ; les archives n'ont pas été téléchargées ni inspectées dans ce lot. Un nouvel hébergement n'est donc pas nécessairement requis. Le contenu, les licences présentes, la sélection du pilote, l'installation atomique et les cas d'échec restent à qualifier.

## Relais pour Codex et Claude

1. Lire la PR et les changements locaux en cours avant de réserver des fichiers ; conserver un worktree distinct pour la revue.
2. Exécuter le test C# du harnais et corriger toute erreur de compilation ou de comportement avant fusion.
3. Retrouver la révision KBZA exacte, puis exécuter les contrôles intégrés sur les vraies sources.
4. Construire et démarrer les packs PROD et PROD-LIGHT sur Windows avec KBZA réel, BGE et OpenCode, sans LLM de chat embarqué. Vérifier conversations, reprise et isolement des profils.
5. Mesurer les modèles et le reclasseur sur le poste cible, puis seulement ajuster les modes de réflexion. Les essais du Spark sont complémentaires ; ils ne remplacent pas Windows ni le budget mémoire d'un PC de 32 Go.
6. Implémenter et qualifier CUDA comme un lot distinct. Reporter le backend réellement utilisé et ses erreurs ; ne pas masquer un échec GPU par un succès CPU présenté comme GPU.

Le dépôt reste privé. Cette livraison n'autorise ni publication du noyau KBZA, ni changement de visibilité, ni dépense Actions, ni fusion automatique.
