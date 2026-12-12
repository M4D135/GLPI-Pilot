# Rapports comparables du banc

Les fichiers JSON de ce dossier sont les entrées de `relais_bench.py compare --strict`. Ils contiennent les questions synthétiques, les critères attendus et obtenus, le verdict et les durées. Le texte des réponses du modèle demeure dans le dossier local de qualification. Les noms de réglages correspondent aux conditions effectivement mesurées.

| Contrôle | Avant | Après |
| --- | --- | --- |
| Mini, douze passages par profil | `mini-officiel.json` | `mini-extraction.json` |
| BGE sur onze passages | `bge-sans.json` | `bge-avec.json` |
| BGE réparé en ordre inverse | `bge-inverse-avec.json` | `bge-inverse-sans.json` |
| Bibliothèque, relevé avec reclasseur arrêté au troisième tour | `parcours-sans.json` | `parcours-avec-interrompu.json` |
| Bibliothèque, quatre tours achevés dans les deux réglages | `parcours-sans.json` | `parcours-avec.json` |
| 9B, six situations par mode | `neuf-rapide.json` | `neuf-equilibre.json` |
| 9B, six situations par mode | `neuf-equilibre.json` | `neuf-approfondi.json` |

Depuis la racine du dépôt, ces commandes rejouent un contrôle sans charger les modèles. Le comparateur correspond à la révision utilisée dans les preuves finales.

```sh
controle="$(mktemp -d)"
git show 071defca89c48f03988ee3bada195afc86c5d74a:build-tools/relais_bench.py > "$controle/comparer.py"
dossier=docs/benchmarks/evidence/2026-12-12-modeles-locaux/comparables
python3 "$controle/comparer.py" compare --strict "$dossier/parcours-sans.json" "$dossier/parcours-avec.json"
```
