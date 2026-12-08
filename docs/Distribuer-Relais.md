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

<a id="assistant-approfondi-composant-facultatif"></a>

## OpenCode dans l’assistant

La 5.7.0 inclut également le lecteur documentaire local PDF/Word/texte/Excel. PdfPig 0.1.16 est épinglé dans les dépendances ; ses textes de licence et notices sont conservés dans le pack. Les documents importés et leurs index restent sous le dossier de données du compte Windows, dans une base séparée, et ne sont jamais ajoutés au ZIP applicatif ni au pack de poids. Voir [Documents dans l’assistant](Documents-assistant.md).

Le pack moteur contient `llama-server.exe` et `llama-server-impl.dll` de llama.cpp b12921, épinglés dans le même inventaire. Le composant lui-même, OpenCode (MIT), n’est pas distribué avec l’application. Depuis **Réglages › Assistant › OpenCode · Recherche et lecture**, il se télécharge à la demande ou s’importe depuis l’archive `opencode-windows-x64-baseline.zip` de la version épinglée dans `RelaisHarnessComponent.cs` (taille et SHA‑256 vérifiés, un seul exécutable extrait, revérifié à chaque session). Cette revérification compare l’exécutable au reçu écrit à côté de lui, et ce reçu à l’empreinte `ExecutableSha256` inscrite dans `RelaisHarnessComponent.cs` (relevée par le workflow de diagnostic) : un exécutable abîmé ou changé est refusé, même remplacé avec son reçu par un programme du même compte Windows.

Depuis la 5.7.0, une fois activé avec un modèle compatible, OpenCode intervient dans les trois modes de raisonnement sur les demandes prises en charge des profils Technicien et Administrateur, en direct et sur les fiches conservées. La conversation montre sa disponibilité, puis son utilisation effective ou le motif de repli pour chaque réponse. BGE-M3 sert les recherches par le sens de ses outils, avec le même suivi que les autres parcours. Le banc d’essai utilise le même routage ; une mesure explicite du moteur natif qui n’est pas applicable au serveur OpenCode reste signalée comme telle.

OpenCode reste désactivé jusqu’à son activation, qu’une nouvelle installation annule, écrit dans `%LOCALAPPDATA%` sous le dossier de l’application, n’écoute que `127.0.0.1` et s’arrête avec elle. Sur ce port local, OpenCode 2.4.2 sert sa page web sans mot de passe (la variable censée la couper n’existe pas dans cette version) ; son API répond 401 sans mot de passe. Un poste dont la stratégie (AppLocker, WDAC) interdit les exécutables du profil utilisateur ne pourra pas le lancer : le parcours habituel répond et le repli est affiché.

Le workflow manuel `assistant-approfondi-diagnostic.yml` éprouve le composant et le moteur réels sous Windows. Il ne fait pas partie de la qualification. Il échoue si le journal du pare-feu ne relève pas ses deux connexions témoins.

Le workflow de publication s’exécute explicitement sur `main` avec l’identifiant du run Windows complet, son numéro de tentative et le SHA‑256 inspecté du ZIP PROD-LIGHT. Il publie les octets qualifiés de l’application sous leurs noms versionné et stable, puis le ZIP optionnel et `SHA256SUMS.txt`. Il contrôle les octets des deux distributions après téléchargement depuis GitHub. Le SHA‑256 du ZIP Qwen3.5‑2B actuel est **74d00162e237ae0cdd353001d8a555941d74e1d1800ecf652b28ec55c7da74e1**.
