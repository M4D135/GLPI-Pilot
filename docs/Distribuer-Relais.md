# Distribution Windows de Relais

Le candidat 5.8.0 prépare deux ZIP applicatifs, PROD et PROD-LIGHT, avec le moteur llama.cpp pour processeurs x64, le classifieur d’intentions français, BGE, OpenCode et le composant KBZA complet. Le classifieur utilise OpenVINO sur un NPU Intel pris en charge ou le calcul CPU de l’application. Les poids GGUF des modèles de conversation se choisissent et s’installent séparément dans l’Assistant ; ils ne font partie d’aucun des deux ZIP applicatifs. Voir les [notes du candidat 5.8.0](RELEASE-5.8.0.md) pour l’état réel de qualification.

L’import de poids hors connexion reste disponible depuis les modèles de l’Assistant. Le ZIP Qwen3.5‑2B des distributions précédentes reste compatible et place ses 1 280 835 840 octets de poids, leur licence et leur provenance dans le profil utilisateur. La publication 5.8 ne produit pas automatiquement de ZIP de modèle de chat. BGE est un encodeur distinct : ses poids épinglés sont inclus dans le pack complet.

## Reconstruction et vérification

Utiliser Python 3.11 ou plus récent. La commande de préparation écrit les DLL et le petit modèle de décision dans le dossier passé à `--output`. Ce dossier doit devenir `wad/relais` dans la distribution applicative, avant la création du manifeste applicatif.

```sh
python build-tools/relais_pack.py runtime --download --cache cache --output stage/wad/relais
python build-tools/relais_pack.py model --download --cache cache --output GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip
python build-tools/relais_pack.py verify-model GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip
```

Les deux commandes `model` sont uniquement une préparation optionnelle hors connexion ; elles ne font pas partie de la construction du pack 5.8 sans poids de chat. Hors connexion, passer `--llama`, `--graphics` et `--wheel` à `runtime`, et `--model` à `model`, avec les fichiers d’origine téléchargés. Le script vérifie les empreintes des trois sources et les membres extraits. Les données d’entraînement du petit classifieur et sa préparation se trouvent dans `build-tools/decision`. Les DLL et avis tiers d’OpenVINO proviennent de la roue officielle Windows x64, les DLL llama.cpp et la licence OpenMP de la distribution b13077. [llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077) · [OpenVINO 2026.3.0](https://pypi.org/project/openvino/2026.3.0/) · [GGUF Qwen3.5‑2B](https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/tree/f6d5376be1edb4d416d56da11e5397a961aca8ae)

`build.ps1 -AllowOnlineRestore` récupère les trois dépendances natives épinglées. `-RelaisInputsDirectory` permet de fournir un cache hors connexion contenant `llama-b13077-bin-win-cpu-x64.zip`, `llama-b13077-bin-win-vulkan-x64.zip` et `openvino-windows.whl`. Les empreintes de l’inventaire natif se trouvent dans `build-tools/relais/runtime.sha256`. Depuis 5.8, la construction exige aussi `-KnowledgePackDirectory`, `-KnowledgeRuntimeManifestSha256` et `-KnowledgeQualification` : un moteur seul ne constitue plus un pack complet. Le rapport doit provenir de la qualification Windows des sources et du runtime exacts.

Les sources du noyau KBZA restent privées, mais la diffusion publique des packs qui le contiennent est autorisée depuis le 17 décembre 2026. `-PrivateKnowledgeEvaluation` construit un pack pour évaluation privée ; il ne dispense d’aucun contrôle Windows. N’ajoutez jamais les sources du noyau à ce dépôt, ni un journal réel ou un souvenir personnel au dépôt, aux packs ou aux artefacts publics. Voir [Intégration KBZA](KBZA-INTEGRATION.md) et le [protocole de qualification](CHATBOT-QUALIFICATION.md).

<a id="assistant-approfondi-composant-facultatif"></a>

## OpenCode dans l’assistant

La 5.7.0 inclut également le lecteur documentaire local PDF/Word/texte/Excel. PdfPig 0.1.16 est épinglé dans les dépendances ; ses textes de licence et notices sont conservés dans le pack. Les documents importés et leurs index restent sous le dossier de données du compte Windows, dans une base séparée, et ne sont jamais ajoutés au ZIP applicatif ni au pack de poids. Voir [Documents dans l’assistant](Documents-assistant.md).

Le pack moteur contient `llama-server.exe` et `llama-server-impl.dll` de llama.cpp b13077, épinglés dans le même inventaire. Le pack complet 5.8 inclut OpenCode 2.4.2 (MIT) sous `wad/components/opencode-2.4.2`. Il est actif par défaut lorsque le bundle est vérifié, sauf désactivation explicite déjà enregistrée. L’installation ou l’import séparé restent disponibles depuis les réglages. Les tailles, SHA‑256 et reçus sont revérifiés : un exécutable changé est refusé, même si son reçu a aussi été remplacé.

Depuis la 5.7.0, une fois activé avec un modèle compatible, OpenCode intervient dans les trois modes de raisonnement sur les demandes prises en charge des profils Technicien et Administrateur, en direct et sur les fiches conservées. La conversation montre sa disponibilité, puis son utilisation effective ou le motif de repli pour chaque réponse. BGE-M3 sert les recherches par le sens de ses outils, avec le même suivi que les autres parcours. Le banc d’essai utilise le même routage ; une mesure explicite du moteur natif qui n’est pas applicable au serveur OpenCode reste signalée comme telle.

OpenCode travaille dans le dossier privé de l’application et s’arrête avec elle. Ses outils sont ceux autorisés par l’hôte GLPI ; le dossier de travail ne reprend pas les instructions ou mémoires personnelles d’un autre outil. Une politique AppLocker ou WDAC qui interdit son exécution produit un repli visible dans la réponse. Son état « actif » ne signifie pas qu’un tour l’a utilisé : le bilan de ce tour l’indique séparément.

Le workflow `chatbot-58-models.yml` exécute le 9B, OpenCode et BGE réels sous Windows sur des données synthétiques. Le noyau KBZA et le pack complet ont leur qualification privée séparée. Le workflow manuel `assistant-approfondi-diagnostic.yml` reste disponible pour son diagnostic réseau ; son exécution n’est pas remplacée par un test simulé.

La publication publique exige des ZIP et rapports effectivement qualifiés, leurs empreintes inspectées et une autorisation de redistribution du noyau privé. Cette autorisation est donnée depuis le 17 décembre 2026 (voir [Intégration KBZA](KBZA-INTEGRATION.md)). Une construction privée réussie ne publie rien automatiquement et ne remplace pas l’exécutable déjà installé sur un poste.
