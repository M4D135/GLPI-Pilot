# Contre-mesure du 9B, fenêtre ouverte à 12 h 20 (Paris)

Le 12 décembre 2026 sur le même Apple M5, le 9B a réussi 2/3 en mode équilibré et 2/3 en mode approfondi sur les trois premières questions du banc. Pour ces trois identifiants, la campagne initiale avait obtenu 1/3 en équilibré et 0/3 en approfondi. Le suivi effectué toutes les 15 secondes donne 25 observations de charge moyenne à une minute, de 6,70 à 28,14, médiane 16,89. La campagne initiale avait relevé de 224,46 à 801,27 dans sa fenêtre de suivi tardive. Les plages horaires, le cache système et l’ordre des essais limitent l’attribution des écarts à une cause unique.

| Mode | Question | Verdict initial | Temps initial | Verdict du contre-essai | Temps du contre-essai |
| --- | --- | --- | ---: | --- | ---: |
| Équilibré | `adresse` | délai expiré | 240,02 s | réussie | 41,50 s |
| Équilibré | `version-recente` | abstention malgré la source | 218,79 s | abstention malgré la source | 29,80 s |
| Équilibré | `absence` | réussie | 35,59 s | réussie | 19,90 s |
| Approfondi | `adresse` | délai expiré | 240,05 s | réussie | 98,31 s |
| Approfondi | `version-recente` | délai expiré | 240,03 s | abstention malgré la source | 55,07 s |
| Approfondi | `absence` | délai expiré | 240,00 s | réussie | 19,04 s |

Les deux modes ont rendu une abstention structurée pour `version-recente`, alors que la fiche courante donne la version 4.6. Dans ce contre-essai, ces deux réponses ont été obtenues bien avant le délai de quatre minutes et leur source est vide.

Les deux demandes d’annulation à 750 ms ont rendu la main. Délais et reprises observés en équilibré (12,52 ms après échéance, reprise réussie) et approfondi (2,96 ms après échéance, reprise réussie). Le maximum RSS échantillonné du processus fils est 8,55 Gio. Les durées de la table portent sur tout l’appel du composant. [Relevé de génération, profils et charge](mesures.json)

Les comparaisons strictes de la révision `071defca` utilisent exactement `adresse`, `version-recente`, `absence`, dans cet ordre. Chaque paire conserve les questions et les critères de `GenerationSweep.Assess`. Les contrôles rapprochent [l’équilibré initial et l’équilibré rejoué](compare-reference-balanced.txt) (code 0), [l’approfondi initial et l’approfondi rejoué](compare-reference-deep.txt) (code 0), puis [les deux modes du contre-essai](compare-9b-balanced-deep.txt) (code 0). Les questions de reprise sont exclues des dénominateurs de qualité.

## Reproduction

Le banc a réutilisé l’hôte `Catalogue.dll`, le modèle Q4_K_M et l’archive llama.cpp b13077 de la première campagne. L’hôte et le GGUF ont été vérifiés par SHA-256 avant la nouvelle série. Le cache de fichiers macOS restait en service. Les modes ont démarré chacun avec le moteur déchargé, avec la graine 42, les paramètres du catalogue et un délai de quatre minutes par appel. La garde de charge fixée pour cette fenêtre aurait interrompu le seul essai à deux observations consécutives de charge à une minute d’au moins 60, ou une observation d’au moins 150.

Après la préparation décrite dans le [protocole de la campagne](../protocole/README.md), choisir un dossier neuf pour les résultats. Les commandes suivantes utilisent l’hôte regroupé `Mesures` qui reproduit les appels de `Catalogue`.

```sh
controle="$(mktemp -d)"
dotnet "$runner" catalogue "$bench_root" qwen3.8-9b-distill "$controle/generation-9b.json" balanced,deep adresse,version-recente,absence
git show 071defca89c48f03988ee3bada195afc86c5d74a:build-tools/relais_bench.py > "$controle/compare-pr14.py"
python3 "$protocol/comparer.py" "$controle" --banc "$controle/compare-pr14.py" --reference-9b "$protocol/../comparables"
```
