# Rejouer les mesures de composants

Ce protocole utilise des questions et tickets synthétiques de `GenerationSweep` et de `tests/TicketResolutionChecks/fixtures/bibliotheque.json` à la révision `335bb7234abaa9bbb70610cb9a71c68bab0ce4ab`. Les sources C# de production et le banc du dépôt sont compilés directement. Les points d’entrée de cet hôte d’essai utilisent les bibliothèques natives arm64 de llama.cpp b13077 via les mêmes alias que le banc Linux. L’application Windows sélectionne ses processus avec ses propres contrôles de plateforme.

## Installation des fichiers du banc

Depuis la racine du clone privé, avec le SDK de `global.json`, Python 3.9 ou ultérieur, `curl` et `tar`, choisir un dossier neuf sur le disque de la machine. Les quatre poids du Mac occupent 9,64 Go. Les poids IQ3_XXS et la table n-gram Q8_0 du 35B occupent 37,30 Go sur le Spark. Aucun modèle n’entre dans les ZIP de l’application.

```sh
protocol=docs/benchmarks/evidence/2026-12-12-modeles-locaux/protocole
bench_root="$(mktemp -d)"
python3 "$protocol/preparer.py" macos "$bench_root"
dotnet build "$protocol/Mesures.csproj" -o "$bench_root/hote"
```

Le préparateur vérifie chaque taille et SHA-256 du catalogue et des archives officielles avant extraction. Pour le Spark, employer `spark` à la place de `macos` sur Linux arm64. La préparation utilise le disque et peut faire varier le cache système. Attendre la stabilisation de la pression mémoire avant la génération.

## Génération et recherche sur le Mac

Lancer les parcours successivement. Un processus mesure le délai de chargement des poids et la première sortie de génération. « Froid » indique un moteur fraîchement déchargé, avec le cache de fichiers de l’OS en service. Les 4B direct et 9B utilisent la graine 42.

```sh
runner="$bench_root/hote/Mesures.dll"
dotnet "$runner" questions "$bench_root/questions-generation.json"
dotnet "$runner" recherche "$bench_root" "$bench_root/recherche.json"
dotnet "$runner" sweep "$bench_root" qwen3.8-4b-distill "$bench_root/generation-4b.json" \
    --modes=off --cases=6 --pairs=1 --minutes=60 --turn-seconds=240
dotnet "$runner" parcours "$bench_root" qwen3.8-4b-distill "$bench_root/parcours"
cases=adresse,version-recente,absence,contradiction,instruction-dans-source,valeur-document
dotnet "$runner" catalogue "$bench_root" qwen3.8-9b-distill "$bench_root/generation-9b.json" fast,balanced,deep "$cases"
dotnet "$runner" recherche-inverse "$bench_root" "$bench_root/recherche-inverse.json"
```

Pour relever la mémoire des générations ou du parcours sur macOS, démarrer la commande voulue en arrière-plan, puis exécuter `python3 "$protocol/mesure-rss.py" "$!" "$bench_root/rss.json"`. Le script échantillonne la RSS du processus et de ses descendants à 0,5 s. Le maximum échantillonné donne une borne basse de la pointe. Le système partage la mémoire entre CPU et GPU. Le runtime de cet essai demande zéro couche GPU.

- `sweep` reprend les six situations, l’évaluation et la comparaison de profils existantes, deux passages par situation et une annulation avec reprise par profil. Le mini désactive la réflexion pour les trois choix de profondeur.
- `catalogue` conserve les profils de production pour rapide, équilibré et approfondi. Chaque mode commence après déchargement du moteur. Le premier cas paie le chargement, les autres peuvent utiliser le moteur résident. La reprise répète la première question. Les critères de citation, valeur, source et abstention proviennent du même `GenerationSweep.Assess`.
- `recherche` classe par cosinus les vecteurs BGE des passages, puis utilise le reclasseur sur les dix premiers candidats. Une question VPN complète les cas à réponse documentée du banc de génération. `recherche-inverse` enchaîne pour chacune des cinq questions le parcours avec reclassement puis une recherche dense indépendante sans reclasseur.
- `parcours` utilise douze tickets numérotés de 10001 à 10012 et le cœur `TicketLibraryRelaisAssistant.AskAsync` avec la politique de preuve stricte du Technicien. Le thème change, une question poursuit le fil précédent. Les fiches générales sont désactivées dans les deux passages. Chaque question conserve l’appel réel au reclasseur, le délai de recherche, les passages anticipés quand le modèle en montre et les sources citées. Les rapports de travail restent dans le dossier du banc.

### Vérifier un fichier BGE après réparation

Pour le contre-essai de remise en service sur le Mac, `bge_repare` désigne le fichier rendu par l’installateur. Dans un répertoire neuf du même volume, lier ce fichier et le reclasseur au runtime déjà vérifié. Le dossier initial du banc conserve son propre fichier BGE.

```sh
controle="$(mktemp -d)"
mkdir "$controle/models"
ln -s "$bench_root/bin" "$controle/bin"
ln "$bge_repare" "$controle/models/bge-m3-q4_k_m.gguf"
ln "$bench_root/models/bge-reranker-v2-m3-q8_0.gguf" "$controle/models/"
test "$bge_repare" -ef "$controle/models/bge-m3-q4_k_m.gguf"
printf '%s  %s\n' 6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06 "$controle/models/bge-m3-q4_k_m.gguf" | shasum -a 256 --check -
dotnet "$runner" recherche-inverse "$controle" "$bench_root/recherche-inverse.json"
```

## Génération sur le Spark partagé

Le 12 décembre, une limite de trois cœurs, 19 Gio de mémoire, une limite souple à 17 Gio et aucun swap pour le groupe préservaient la machine partagée. Une pression mémoire globale `full avg10` supérieure à 0,5 % ou moins de 8 Gio disponibles arrêtait le seul essai. Les compteurs de la carte décrivent tous les travaux de l’hôte. Vérifier la marge et la charge avant de recommencer.

```sh
systemd-run --user --scope -p MemoryMax=19G -p MemoryHigh=17G -p MemorySwapMax=0 \
    -p CPUQuota=300% -p CPUWeight=10 -p IOWeight=10 \
    bash "$protocol/essai-spark.sh" "$bench_root"
```

Le script suppose le client .NET installé dans `~/.dotnet`. Les journaux, le rapport éventuel de génération et les poids restent dans le dossier de qualification choisi.

## Comparer les résultats

Pour attribuer les rapports dérivés à un exécutable, passer `--commit` avec les 40 caractères de sa révision de construction. Quand cette provenance est inconnue, le rapport omet le champ.

Le comparateur de la PR #14 a également servi pour les relevés publiés. Depuis un clone qui possède la révision, les commandes suivantes créent les rapports du banc, vérifient les questions et critères puis enregistrent le code de sortie de chaque paire. Sans `--banc`, le script prend `build-tools/relais_bench.py` du clone courant.

```sh
git show 071defca89c48f03988ee3bada195afc86c5d74a:build-tools/relais_bench.py > "$bench_root/compare-pr14.py"
python3 "$protocol/comparer.py" "$bench_root" --banc "$bench_root/compare-pr14.py"
```

Pour les deux questions de résolution du parcours, chaque citation doit appartenir à la solution du ticket qu’elle attribue. Au moins une doit aussi provenir d’un des tickets attendus. Pour le sujet absent, une réponse explicite d’abstention du produit sans source ni passage est requise. La question de suite du corpus a une attente vide et reste observée. Le comparateur du 9B conserve les six questions des trois modes et écarte les réponses de récupération de ce décompte.
