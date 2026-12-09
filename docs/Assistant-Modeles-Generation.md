# Modèles, réflexion et réglages de génération

## Catalogue de chat

Le catalogue visible contient exactement trois modèles. BGE-M3 est un composant d’indexation et de recherche, distinct de ce catalogue.

| Modèle | Fichier(s) | Téléchargement | Usage dans l’application |
| --- | --- | ---: | --- |
| Qwen3.5-2B | GGUF Q4_K_M | 1 280 835 840 octets | Petit poste, compréhension et recherche ; les réponses restent des passages cités lorsque le modèle est trop faible pour les rédiger. |
| Qwen3.5-9B | GGUF Q4_K_M | 5 680 522 464 octets | Modèle conseillé sur les postes disposant de la mémoire nécessaire. |
| Qwen4-35B-A3B | GGUF Q2_K officiel ggml-org, trois parties | 27 864 673 920 octets | Effort de réflexion natif, choix explicite ; mémoire et vitesse du pack Windows à mesurer avant toute recommandation automatique. |

Les anciens modèles sont conservés dans l’inventaire de compatibilité. Une sélection ancienne installée reste utilisable, accompagnée d’une invitation explicite à choisir un modèle actuel. Le changement de catalogue ne supprime ni poids, ni préférences, ni données.

Qwen4 désigne ici **Qwen/Qwen4-35B-A3B**, publié officiellement, et non un Qwen3.5 de quatre milliards de paramètres. Sa fiche indique un transformeur d’environ 35 milliards de paramètres, dont environ 3,8 milliards actifs, auquel s’ajoutent les embeddings PLE. Le GGUF officiel possède l’architecture interne `qwen4exp`, tandis que la configuration Transformers utilise `qwen4_moe`. Les parties PLE sont lues paresseusement depuis le disque ; la taille du téléchargement n’est donc pas une mesure de RAM. Le catalogue annonce une **estimation** prudente de 24 Gio pour Qwen4, sans la qualifier de mesure. Le modèle n’est pas conseillé automatiquement.

Sources primaires : [fiche Qwen4](https://huggingface.co/Qwen/Qwen4-35B-A3B), [annonce Hugging Face](https://huggingface.co/blog/qwen4), [conversion officielle ggml-org](https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF), [arbre à la révision retenue](https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/tree/a13293c9b6e09d4a3d767b3f5cad8e0b8491eb11).

## Intégrité des parties Qwen4

Révision de conversion : `a13293c9b6e09d4a3d767b3f5cad8e0b8491eb11`. Licence du modèle source : Apache-2.0.

| Partie Q2_K | Octets | SHA-256 |
| --- | ---: | --- |
| `Qwen4-35B-A3B-Q2_K-00001-of-00003.gguf` | 10 948 256 | `6461af7b5ba3b888925e85cfbd15834705e30e69234c528963170b1ee051efd1` |
| `Qwen4-35B-A3B-Q2_K-00002-of-00003.gguf` | 23 459 811 904 | `71b83f6501e5356adffa7ae5c4dbb485018e2c47b9c1784b44d903cc31af174f` |
| `Qwen4-35B-A3B-Q2_K-00003-of-00003.gguf` | 4 393 913 760 | `92caba995e51efe9f9ccca4752f14d4cf753d893e7ed57d5d171483f66a86f8f` |

La première partie contient les métadonnées et **zéro tenseur** : ce cas a été vérifié sur le fichier réellement téléchargé et contrôlé par SHA-256. L’exception de contrôle structurel est réservée à cette entrée du catalogue accompagnée de toutes ses parties. Une partie isolée, un groupe mélangé entre deux dossiers ou un groupe incomplet n’est jamais annoncé installé.

Chaque partie possède un téléchargement reprenable et une empreinte entière vérifiée avant publication. La progression et le contrôle de place disque portent sur le groupe complet. L’import ZIP exige exactement les parties attendues ; les parties supplémentaires, manquantes ou dupliquées sont refusées. Aucune partie existante n’est remplacée tant que toutes les nouvelles parties n’ont pas passé leur contrôle d’intégrité. Les métadonnées sont publiées en dernier.

## Moteur

Le moteur épinglé est [llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077), commit `9b2d8001a3c9a1451e5de7cc480833801b8f4b82`. L’ancien b12921 précède [l’intégration de Qwen4, PR 33626](https://github.com/ggml-org/llama.cpp/pull/33626).

Archive Windows CPU x64 : `llama-b13077-bin-win-cpu-x64.zip`, 25 640 500 octets, SHA-256 `19dacdc381efc6791e5100e12ffa7708591a4c2ef22fac3149d135e0e036df26`. L’archive a été téléchargée et vérifiée ; les 26 fichiers du sous-ensemble distribué sont épinglés dans `build-tools/relais/runtime.sha256`. Les structures de l’API native ont été comparées entre les deux en-têtes officiels ; leur disposition reste identique. L’essai ABI avec les DLL effectivement distribuées a ensuite réussi dans le [run Windows des modèles](benchmarks/2026-12-09-models-windows.md). Le convertisseur de grammaires a aussi été recompilé et les grammaires régénérées à partir des sources épinglées b13077.

## Profondeur de recherche et réflexion

Deux réglages distincts sont appliqués.

| Réglage | Effet |
| --- | --- |
| Recherche rapide | Au plus 2 appels d’outil et 60 secondes pour la question. |
| Recherche équilibrée | Au plus 4 appels et 90 secondes. |
| Recherche approfondie | Au plus 8 appels et 180 secondes. |
| Réflexion désactivée | Réponse directe du modèle. |
| Réflexion légère | Budget privé de 128 tokens ; effort natif `low` pour Qwen4. |
| Réflexion approfondie | Budget privé de 512 tokens ; effort natif `high` pour Qwen4. |
| Réflexion maximale | Budget privé de 1 024 tokens ; effort natif `xhigh` pour Qwen4. |

Les limites plus courtes fournies explicitement au harnais restent prioritaires. Le démarrage du moteur possède sa propre limite. Pour Qwen4, « Automatique » choisit respectivement sans réflexion, légère et approfondie selon la profondeur de recherche. Pour le 2B et le 9B, les essais retiennent sans réflexion à toutes les profondeurs de recherche ; les budgets de recherche restent distincts et un choix explicite de réflexion reste respecté. Qwen3.5 ne dispose pas des niveaux natifs Qwen4 : ses niveaux désignent des budgets de réflexion privés. Cette différence est affichée dans les réglages.

Pour les réponses sous grammaire, un passage de réflexion borné et privé précède la réponse finale contrainte. Il n’est jamais envoyé au callback de l’interface. Les balises de réflexion inattendues, y compris fragmentées entre deux morceaux de texte, sont retenues par le filtre de sortie. Le serveur OpenCode sépare également la réflexion de la réponse et ne préserve pas les traces privées dans l’historique.

L’en-tête officiel de Qwen4, `Reasoning effort is set to …`, et ses suffixes exacts sont appliqués au chemin natif et au CLI. Le serveur OpenCode utilise le modèle Jinja et les options natives d’effort et de budget.

## Température et valeurs initiales

La température personnalisée accepte toute valeur finie de 0 à 2. Pour le 2B et le 9B sans réflexion, le mode recommandé utilise le profil mesuré : température **0,3**, top-p **0,9**, présence **0**. Le 2B est identifié `measured-extractive` : ses citations contrôlées restent nécessaires et la rédaction libre n’est pas qualifiée. [Résultats du 2B](benchmarks/2026-12-09-generation-2b-linux.md). Le 9B est identifié `measured-synthetic` : les six cas à froid et à chaud passent avec ce profil. Sur Linux, la réflexion légère est environ quatre fois plus lente sans améliorer le score. [Résultats Linux du 9B](benchmarks/2026-12-09-generation-9b-linux.md).

Le [run Windows réel](benchmarks/2026-12-09-models-windows.md) confirme séparément les **12/12** du profil retenu, un p50 au rang de première réponse utile à chaud de **10,47 s** (médiane conventionnelle : **11,58 s**) et l’annulation suivie d’une reprise conforme. Il réussit aussi quatre questions avec OpenCode réel, une analyse documentaire citée et une recherche BGE réelle. Ce corpus reste synthétique et borné : il ne qualifie ni le noyau KBZA privé, ni Qwen4, ni la vitesse sur le poste cible.

Pour Qwen4 et les modes explicitement réfléchis du 2B et du 9B, le mode recommandé conserve les profils officiels provisoires ci-dessous, sans les déclarer optimaux avant qualification Windows. Le tableau présente ces **références officielles**, que le banc garde indépendantes des défauts mesurés de l’application.

| Modèle et mode | Température | Top-p | Top-k | Présence |
| --- | ---: | ---: | ---: | ---: |
| Qwen3.5-2B, sans réflexion, texte | 1,0 | 1,0 | 20 | 2,0 |
| Qwen3.5-2B, avec réflexion, texte | 1,0 | 0,95 | 20 | 1,5 |
| Qwen3.5-9B, sans réflexion | 0,7 | 0,8 | 20 | 1,5 |
| Qwen3.5-9B, avec réflexion | 1,0 | 0,95 | 20 | 1,5 |
| Qwen4, sans réflexion | 0,7 | 0,8 | 20 | 1,5 |
| Qwen4, avec réflexion | 1,0 | 0,95 | 20 | 0 |

Dans ces profils, min-p vaut 0 et la pénalité de répétition 1. Les paramètres sont explicites dans le moteur natif, dans le CLI et dans l’overlay de requête du fournisseur OpenCode. La température est effectivement utilisée dans la chaîne d’échantillonnage native ; un changement de température ne recharge pas les poids du moteur résident. Un changement de profil OpenCode réinitialise son moteur et son composant pour éviter un réglage hérité du tour précédent.

Sources : [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B), [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B), [Qwen4](https://huggingface.co/Qwen/Qwen4-35B-A3B), [arguments llama.cpp épinglés](https://github.com/ggml-org/llama.cpp/blob/9b2d8001a3c9a1451e5de7cc480833801b8f4b82/common/arg.cpp), [schéma OpenCode 2.4.2 des overlays de modèles](https://github.com/anomalyco/opencode/blob/v2.4.2/packages/schema/src/config/provider.ts).

Un tour capture `RelaisGenerationChoice` et `RelaisChatSnapshot` dans deux scopes immuables. Deux conversations parallèles ne partagent pas de température mutable. Le contexte maître et les règles de l’audience sont incorporés au prompt ; leur empreinte invalide le composant OpenCode devenu obsolète. Les appels historiques sans scope gardent leur fonctionnement pour préserver les tests et les traitements qui n’ont pas choisi de nouveau profil.

## Banc réel de réglage

`tests/RelaisGenerationChecks` contient des contrôles rapides sans poids et un sweep de vraies générations. Il ne consulte aucun compte GLPI et n’utilise aucun document ou souvenir personnel. Les six cas fixes couvrent une adresse exacte, une version actuelle remplaçant une ancienne, une information absente, des sources contradictoires, une instruction malveillante dans une source et une valeur documentaire.

Chaque réponse est jugée sur la structure, la source attendue, un passage réellement présent **qui soutient la valeur demandée**, les valeurs attendues, les valeurs interdites et l’abstention. L’absence d’exception ne rapporte aucun point. Seules les variations typographiques d’apostrophes et d’espaces sont normalisées dans les citations.

Pour chacun des quatre modes, le sweep compare le profil officiel à une alternative orientée extraction : température 0,3 sans réflexion ou 0,6 avec réflexion, pénalité de présence nulle. Il mesure chaque cas à froid puis à chaud avec la même seed. La réutilisation réelle du moteur est enregistrée ; un repli sur le processus court n’est pas présenté comme un moteur chaud. Les timings distinguent la première réponse utile, le temps total et les passages internes. La RAM de pointe est mesurée séparément. Chaque profil subit une annulation, puis une nouvelle réponse dont la qualité est vérifiée.

Exemple PowerShell, après préparation du moteur et téléchargement vérifié des poids du modèle testé :

```powershell
dotnet run --project tests/RelaisGenerationChecks -- `
  --sweep C:\qualification\relais qwen3.5-9b C:\qualification\bench-9b.json `
  --modes=off,low,high,xhigh --pairs=2 --minutes=180 --turn-seconds=240
```

Les identifiants courts `2b`, `9b` et `qwen4` sont acceptés. `--cases=1` sert uniquement à une vérification rapide ; le protocole de sélection exige les six cas. Le rapport est sauvegardé après chaque cas et reste marqué incomplet jusqu’à la fin. Les codes de sortie sont 0 pour un candidat satisfaisant les critères dans chaque mode, 2 pour un budget global épuisé, 3 pour un essai terminé sans candidat qualifié. Aucun résultat ne modifie automatiquement les préférences enregistrées.

La commande `--linux-native` est réservée au banc Linux, avec les bibliothèques Linux officielles du même commit placées dans le dossier du pack. Elle ne constitue pas une qualification Windows. L’identité de naissance du parent Linux est lue exactement dans `/proc/<pid>/stat`, et celle de Windows conserve ses ticks natifs ; aucun écart de temps arbitraire n’est accepté pour lancer un worker.

La sélection finale des défauts doit passer les mêmes cas sur le pack Windows, puis les essais intégrés de recherche, de RAG, de BGE, de mémoire, d’OpenCode et d’abstention. Un ordinateur dépourvu de la RAM nécessaire à Qwen4 ne peut pas qualifier ce modèle par extrapolation depuis le 2B.
