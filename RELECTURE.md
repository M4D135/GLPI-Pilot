# Mission 20 — Reclasseur et modèle sur 16 Go sans GPU

Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Relecture statique ; consommation réelle sur le poste cible non mesurée.

## CERTAIN — Un échec d’allocation interdit les essais suivants

- Fichiers : `src/GlpiPilot/Core/RelaisLlamaNative.cs:764` et `:836` ; `src/GlpiPilot/Core/RelaisLocalModel.cs:619` et `:573`.
- Entrée : Windows x64, 16 Go sans GPU, moteur résident CPU sans harnais, modèle 9B chargé et reclassement activé ; « Comment rétablir l’impression ? » avec plusieurs sources ; faute de mémoire, `_initContext` du reclasseur retourne zéro. Libérer ensuite la RAM et réessayer après le déchargement d’inactivité.
- Chemin : contexte nul → `CreateRankContext` retourne `false` → `Rank` renvoie `unsupported` → chemin des poids ajouté à `ResidentRefused` → appels suivants refusés avant tout nouvel essai. Un chargement nul des poids suit le même chemin (`RelaisLlamaNative.cs:746`).
- Effet : le reclasseur reste inutilisable malgré la RAM redevenue disponible ; `StopResident` (`RelaisLocalModel.cs:477`) et le déchargement d’inactivité ne vident pas ce refus. La recherche continue sans reclassement.
- Correctif minimal : renvoyer `declined` pour les échecs transitoires de chargement, de contexte ou de lot ; réserver `unsupported` aux incompatibilités avérées.

## PROBABLE — Le budget CPU ignore le cumul des modèles

- Fichiers : `src/GlpiPilot/Core/RelaisLocalModel.cs:459` ; `src/GlpiPilot/Core/RelaisLlamaNative.cs:742` ; `src/GlpiPilot/Core/RelaisModelCatalog.cs:181`.
- Entrée : PC 16 Go sans GPU, moteur résident CPU sans harnais, 9,2 Gio libres à froid ; Qwen3.8-9B, BGE et reclasseur installés ; reclassement activé, même question avec recherche vectorielle puis rédaction.
- Chemin : le catalogue conseille le 9B à 8,2 Gio estimés + 1 Gio de marge ; BGE et reclasseur représentent déjà 1 073 454 912 octets de fichiers, hors contextes. `RetrievalFitsBesideHarness` retourne `true` sans consulter la RAM sur CPU ; `Rank` libère seulement l’ancien reclasseur et ajoute ses poids/contexte au chat et à BGE résidents.
- Effet : conseil sous-budgété et chargement supplémentaire sans contrôle ; pagination, fort ralentissement ou échec d’allocation probables lorsque la RAM manque. Les tailles de fichiers ne constituent pas une mesure de RAM : aucun épuisement systématique sur tout PC de 16 Go n’est affirmé.
- Correctif minimal : inclure les composants et leurs contextes dans le budget commun ; avant un chargement CPU supplémentaire, vérifier la marge et libérer un composant inactif ou poursuivre sans reclasseur.
