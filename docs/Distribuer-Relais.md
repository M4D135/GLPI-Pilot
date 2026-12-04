# Distribution Windows de Relais

Le ZIP applicatif PROD-LIGHT contient les lanceurs Standard et Admin, llama.cpp pour processeurs x64 et le classifieur d’intentions français. Le classifieur utilise OpenVINO sur un NPU Intel pris en charge ou le calcul CPU de l’application. Les poids GGUF de génération se choisissent et s’installent dans Relais.

Pour installer Qwen3.5‑2B sur un poste hors ligne, importer **GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip** depuis les modèles de Relais. L’import place les poids dans le profil utilisateur. La mise à jour applicative peut ainsi remplacer le dossier `wad`. Le ZIP contient 1 280 835 840 octets de poids, leur licence Apache‑2.0 et leur provenance. Les autres poids du catalogue et ceux de la recherche par le sens s’importent de la même façon : voir [Poser une question à Relais](Collecte-des-tickets.md#poser-une-question-à-relais).

## Reconstruction et vérification

Utiliser Python 3.11 ou plus récent. La commande de préparation écrit les DLL et le petit modèle de décision dans le dossier passé à `--output`. Ce dossier doit devenir `wad/relais` dans la distribution applicative, avant la création du manifeste applicatif.

```sh
python build-tools/relais_pack.py runtime --download --cache cache --output stage/wad/relais
python build-tools/relais_pack.py model --download --cache cache --output GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip
python build-tools/relais_pack.py verify-model GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip
```

Hors connexion, passer `--llama` et `--wheel` à `runtime`, et `--model` à `model`, avec les fichiers d’origine téléchargés. Le script vérifie les empreintes des trois sources et les membres extraits. Les données d’entraînement du petit classifieur et sa préparation se trouvent dans `build-tools/decision`. Les DLL et avis tiers d’OpenVINO proviennent de la roue officielle Windows x64, les DLL llama.cpp et la licence OpenMP de la distribution b12921. [llama.cpp b12921](https://github.com/ggml-org/llama.cpp/releases/tag/b12921) · [OpenVINO 2026.3.0](https://pypi.org/project/openvino/2026.3.0/) · [GGUF Qwen3.5‑2B](https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/tree/f6d5376be1edb4d416d56da11e5397a961aca8ae)

`build.ps1 -AllowOnlineRestore` récupère les deux dépendances natives épinglées. `-RelaisInputsDirectory` permet de fournir un cache hors connexion contenant `llama-b12921-bin-win-cpu-x64.zip` et `openvino-windows.whl`. Le test de reconstruction DEV réutilise le runtime qualifié de son archive. Les empreintes de l’inventaire natif se trouvent dans `build-tools/relais/runtime.sha256`.

Le workflow de publication s’exécute explicitement sur `main` avec l’identifiant du run Windows complet, son numéro de tentative et le SHA‑256 inspecté du ZIP PROD-LIGHT. Il publie les octets qualifiés de l’application sous leurs noms versionné et stable, puis le ZIP optionnel et `SHA256SUMS.txt`. Il contrôle les octets des deux distributions après téléchargement depuis GitHub. Le SHA‑256 du ZIP Qwen3.5‑2B actuel est **74d00162e237ae0cdd353001d8a555941d74e1d1800ecf652b28ec55c7da74e1**.
