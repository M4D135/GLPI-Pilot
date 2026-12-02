# Routeur d’intentions Relais

Le routeur apprend sept opérations de lecture en français à partir des 112 phrases de `intents.txt`. Un classifieur linéaire à 512 caractéristiques utilise les mots, paires de mots et trigrammes de caractères. Le score le plus probable doit atteindre 0,50. En dessous, le routeur propose une clarification. Les opérations d’écriture passent par le mécanisme de cible, de formulaire et de confirmation des tickets.

## Préparer le pack

Avec Python 3.11 ou ultérieur sur la machine de construction, lancer depuis la racine du dépôt :

```sh
python3 build-tools/decision/prepare.py --output /pack/wad/relais/decision
```

Le script produit les métadonnées et empreintes `intent.json`, le graphe OpenVINO IR `intent.xml` et les coefficients `intent.bin`. Le moteur .NET lit les mêmes coefficients pour le calcul CPU.

Pour ajouter la prise en charge d’Intel AI Boost sous Windows x64, fournir la roue officielle OpenVINO 2026.3.0 CPython 3.12 win_amd64 avec `--wheel chemin/vers/openvino.whl`. Le script vérifie son SHA-256 `865d2e7e947e544d67117cf79dc160241584ce2138dd5a878e91053ba4f50bf0`, puis copie les DLL C, les plugins IR et NPU, le compilateur NPU, oneTBB et les licences. L’installation sur le poste utilisateur consiste à extraire le pack qui contient `wad/relais/decision/`. Le pilote matériel Intel du poste doit exposer le NPU à OpenVINO. [Distribution officielle](https://pypi.org/project/openvino/2026.3.0/)

## Vérifier

```sh
dotnet run --project tests/RelaisDecisionChecks -- /pack/wad/relais
```

Les 14 formulations de validation sont distinctes du corpus d’apprentissage. Le test vérifie les sept classes, le moteur effectivement utilisé, l’annulation, le modèle absent et les empreintes des fichiers. Pour comparer le calcul C# au graphe OpenVINO exécuté par son plugin CPU, ajouter `--native chemin/absolu/vers/la/bibliothèque_C_OpenVINO` en utilisant une distribution OpenVINO qui fournit aussi ce plugin.

Sur un portable équipé du NPU, placer les DLL du pack sous `wad/relais/decision/runtime/`, exécuter le même test et vérifier la ligne `NPU request: NPU · OpenVINO`. Elle décrit une inférence effectivement réussie. En cas d’indisponibilité du périphérique ou de son pilote, le même test doit signaler `CPU · repli .NET`.
