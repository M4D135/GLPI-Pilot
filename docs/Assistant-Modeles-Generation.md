# Modèles, réflexion et réglages de génération

## Catalogue de chat de la 5.9

Le catalogue visible contient cinq modèles par taille de téléchargement croissante. BGE-M3 reste un composant d’indexation et de recherche distinct ; BGE reranker v2 M3 est un composant optionnel de reclassement, également exclu des modèles de chat. Les packs privés PROD et PROD-LIGHT 5.9.0 embarquent OpenCode, KBZA et les poids BGE. Sur un profil neuf, l’opérateur choisit et installe séparément son modèle de chat. [Qualification Windows des deux éditions](chantier-5.9/COORDINATION-QUALIFICATION-20261212.md).

| Taille | Modèle et identifiant | Fichiers | Téléchargement | Mémoire estimée |
| --- | --- | --- | ---: | ---: |
| Mini | Qwen3.8-4B distillé, `qwen3.8-4b-distill` | GGUF Q4_K_M existant | 2 783 446 304 octets | 4,1 Gio |
| Moyen | Qwen3.8-9B distillé, `qwen3.8-9b-distill` | GGUF Q4_K_M | 5 780 090 176 octets | 8,2 Gio |
| Compact | Qwen4-35B-A3B, `qwen4-35b-a3b-iq2-xxs` | IQ2_XXS, un GGUF | 21 205 237 280 octets | 11,1 Gio |
| Intermédiaire | Qwen4-35B-A3B, `qwen4-35b-a3b-iq3-xxs` | IQ3_XXS, un GGUF | 25 363 502 368 octets | 15 Gio |
| Gros | Qwen4-35B-A3B, `qwen4-35b-a3b` | GSQ-RCO IQ3_XXS et table n-gram Q8_0 | 37 298 401 760 octets | 16,5 Gio |

La qualité de réponse est prioritaire dans cet ordre de choix par poste. Les deux variantes compactes se choisissent manuellement. Le besoin du moyen reprend **comme estimation** les 8,2 Gio mesurés pour Qwen3.5-9B Q4_K_M, dont il partage l’architecture. Le besoin du gros estime 14,5 Gio pour les poids en mémoire, plus le contexte et les tampons. Le mini conserve ses fichiers et son estimation antérieure de 4,1 Gio. Ces cinq besoins restent hors de la liste des besoins mesurés.

Les [deux GGUF OpenferenceLabs](https://huggingface.co/OpenferenceLabs/Qwen4-35B-A3B-GGUF/tree/e197df45894e3c6a0f6bdb76647ea2afbbec8f44) intègrent chacun une table n-gram de 11 520 258 048 octets. L’estimation suppose une lecture sur SSD et ajoute environ 2 Gio aux autres poids pour le contexte et les tampons. Le pic réel et la qualité sur Windows restent à mesurer pour ces deux fichiers. Seul le GSQ-RCO bénéficie des mesures antérieures de Qwen4.

### Conseil par poste

L’application examine les modèles dans cet ordre. Il s’agit d’une recommandation de capacité. Les résultats des modèles compacts sur le même jeu de questions restent à établir.

| Ordre | Modèle | Condition supplémentaire |
| --- | --- | --- |
| 1 | Qwen4 GSQ-RCO IQ3_XXS | Au moins 30 Gio installés |
| 2 | Qwen4 IQ3_XXS | Selon la mémoire disponible |
| 3 | Qwen4 IQ2_XXS | Selon la mémoire disponible |
| 4 | Qwen3.8-9B distillé | Au moins 15 Gio installés |
| 5 | Qwen3.8-4B distillé | Selon la mémoire disponible |

Chaque recommandation exige un modèle compatible et une marge libre de 1 Gio. Si la mémoire est inconnue, la suggestion par défaut est le modèle 4B. Un choix installé déjà enregistré est conservé. Sans choix valide, la sélection parmi les fichiers installés suit cet ordre puis les anciens modèles.

### Compatibilité des installations existantes

Qwen3.5-2B et Qwen3.5-9B quittent la liste proposée mais leurs entrées restent lisibles et installables. Une sélection enregistrée de ces modèles est conservée lorsque les poids sont présents ; elle reste utilisable avec une invitation à choisir l’un des cinq modèles actuels. Son nom et son état installé restent affichés dans les composants, les préférences et le résumé des réglages, sans ajouter de carte supplémentaire au catalogue. Leurs profils mesurés et les protections du 2B sont conservés. Les autres anciens identifiants restent également dans l’inventaire de compatibilité. Aucun poids d’utilisateur n’est supprimé.

L’identifiant `qwen4-35b-a3b` désigne désormais la variante GSQ-RCO IQ3_XXS. Les anciens fichiers Q2_K ne satisfont pas l’installation de cette nouvelle variante et ne sont pas effacés par le changement de catalogue.

Sources et décisions : [cahier du lot A](chantier-5.9/LOT-A-CATALOGUE.md), [mini Empero](https://huggingface.co/empero-ai/Qwen3.8-4B-Distill), [moyen Empero](https://huggingface.co/empero-ai/Qwen3.8-9B), [modèle Qwen4](https://huggingface.co/Qwen/Qwen4-35B-A3B), [quantification ISTA-DASLab](https://huggingface.co/ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF).

## Fichiers et intégrité

Les révisions, tailles et empreintes ci-dessous reprennent les relevés Hugging Face du cahier du 10 décembre 2026. Elles constituent des valeurs attendues de téléchargement, sans nouvelle qualification des poids dans ce lot. Les modèles sources sont sous licence Apache 2.0.

### Moyen : Qwen3.8-9B distillé

Source affichée : `empero-ai/Qwen3.8-9B`. Dépôt des fichiers : `empero-ai/Qwen3.8-9B-Distill-GGUF`, révision `760121cd70bb4c36b2b5ec58eb765e0df5987efe`.

| Fichier distant | Nom local | Octets | SHA-256 |
| --- | --- | ---: | --- |
| `Qwen3.8-9B-Q4_K_M.gguf` | `qwen3.8-9b-distill-q4_k_m.gguf` | 5 780 090 176 | `df13d66021cef676f82be74053220fd75af6bf2a6a7fb77f5222ab9e50744a7a` |

Le modèle distille Qwen3.8 2.4T A95B dans l’architecture Qwen3.5-9B. Son gabarit de conversation est inclus dans le GGUF ; le style `Thinking` permet au réglage de réflexion de s’appliquer. [Fichiers à la révision retenue](https://huggingface.co/empero-ai/Qwen3.8-9B-Distill-GGUF/tree/760121cd70bb4c36b2b5ec58eb765e0df5987efe).

### Gros : Qwen4 GSQ-RCO IQ3_XXS

Source affichée : `Qwen/Qwen4-35B-A3B`. Dépôt des fichiers : `ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF`, révision `5ad37d0645bfce69cab202c1077fad1243e25bed`.

| Fichier distant | Nom local | Octets | SHA-256 |
| --- | --- | ---: | --- |
| `Qwen4-35B-A3B-GSQ-RCO-IQ3_XXS-00001-of-00002.gguf` | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf` | 15 537 914 144 | `6c9edd5ee7913f23bb57160408b0f9c7acf9d92354b84dcaba7bdbc0a0e5b033` |
| `ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf` | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf` | 21 760 487 616 | `537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e` |

Le premier fichier contient les tenseurs : `MetadataOnly` vaut **false**. Le second est téléchargé depuis le sous-dossier distant `ngram/`, puis enregistré sous le nom local de seconde partie, à côté du premier. Le `/` distant ne crée pas de sous-dossier local. Le catalogue les reconnaît ensemble comme **un seul modèle installé** ; une partie isolée, un groupe incomplet ou des parties réparties entre plusieurs dossiers ne suffisent pas.

Selon ISTA-DASLab, llama.cpp lit la table n-gram sur le SSD sans la charger en RAM. La taille totale sur disque ne représente donc pas le besoin en mémoire vive. La qualité de 100,2 % de la moyenne du modèle complet, annoncée sur trois bancs par le fournisseur, n’est pas une mesure de GLPI-Pilot. [Fichiers à la révision retenue](https://huggingface.co/ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF/tree/5ad37d0645bfce69cab202c1077fad1243e25bed).

Chaque fichier possède un téléchargement reprenable et une empreinte entière vérifiée avant publication. La progression et le contrôle de place disque portent sur le groupe complet. L’import ZIP exige exactement les fichiers locaux attendus ; les fichiers supplémentaires, manquants ou dupliqués sont refusés. Aucun fichier existant n’est remplacé tant que tous les nouveaux fichiers n’ont pas passé leur contrôle d’intégrité. Le fichier principal est publié en dernier.

## Composant de reclassement des souvenirs

Le lot R ajoute `bge-reranker-v2-m3` au catalogue des composants, sans l’ajouter à `ChatIds` ni aux modèles sélectionnables pour la conversation. Le modèle relit chaque paire « question, passage » déjà retrouvée et rend un score ; il ne produit pas une réponse et ne découvre pas de nouvelle source.

| Champ | Valeur épinglée |
| --- | --- |
| Source | `BAAI/bge-reranker-v2-m3`, révision `953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e` |
| Licence | Apache 2.0 |
| Dépôt GGUF | `gpustack/bge-reranker-v2-m3-GGUF` |
| Révision GGUF | `3093af03b1a635e67b084b1d8c03c5f5e020fd05` |
| Fichier distant | `bge-reranker-v2-m3-Q8_0.gguf` |
| Nom local | `bge-reranker-v2-m3-q8_0.gguf` |
| Taille | 635 676 416 octets |
| SHA-256 | `a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3` |

Ces valeurs reprennent le [cahier du lot R](chantier-5.9/LOT-R-RECLASSEUR.md), sans nouveau relevé du fournisseur. [Source BAAI](https://huggingface.co/BAAI/bge-reranker-v2-m3/tree/953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e) et [fichiers GGUF à la révision retenue](https://huggingface.co/gpustack/bge-reranker-v2-m3-GGUF/tree/3093af03b1a635e67b084b1d8c03c5f5e020fd05).

Dans Réglages › Assistant, la carte « Reclassement des résultats » permet d’installer, de vérifier et de retirer ce composant. Le téléchargement est explicite et reprenable, avec la vérification d’intégrité déjà employée pour BGE. L’import du reclasseur n’en fait pas le modèle de chat courant. Le retrait se limite à ses propres poids et téléchargements incomplets ; il ne supprime ni modèle de chat, ni BGE-M3, ni conversation. Un téléchargement partiel reste retirable après réouverture des réglages. Retirer les poids conserve le choix de la case ; l’absence du composant suffit à rétablir l’ordre habituel.

La case « Reclasser les souvenirs, tickets et documents » est **cochée par défaut** et enregistrée comme les autres préférences de l’assistant. Elle concerne les souvenirs KBZA et les recherches de conversations, et depuis le lot R3b les tickets résolus et les documents locaux de la réponse rédigée par le modèle. Le reclasseur ordonne alors un vivier de 10 candidats ; les tickets qui contiennent ce que le message nomme exactement restent en tête. Le nombre de sources lues ne change pas. La réponse affiche le composant « Reclasseur · Ordre des sources » : utilisé, ou repli avec sa raison. Pour les souvenirs, BGE-M3 doit aussi être disponible, car le pont reclasse les candidats de son connecteur de recherche par le sens ; installer le reclasseur seul ne change pas le rappel lexical. Sans choix activé, sans poids ou sans moteur résident disponible, l’ordre actuel de recherche reste utilisé. Un calcul refusé, absent ou dont les scores ne correspondent pas aux textes laisse le pont conserver son ordre de fusion. Les droits et preuves sont toujours vérifiés par les chemins existants.

Q8_0 est retenu pour la première mesure conformément à la priorité donnée à la qualité. Q4_K_M n’est pas ajouté dans ce lot. **Le gain de justesse, la mémoire et le délai sur le poste cible ne sont pas encore mesurés** : aucun défaut automatique ni promesse de vitesse n’en est déduit.

### Contrôle réel préparé

Sous Windows x64, après installation vérifiée du moteur, de BGE-M3 et du reclasseur dans le pack :

```powershell
dotnet run --no-build -c Release --project tests/TicketResolutionChecks -- --relais-rank-real C:\qualification\relais
```

Le contrôle exige les poids présents : il n’en télécharge aucun. Il vérifie la pertinence de passages français, la répétabilité de deux appels, l’indépendance d’une paire seule ou accompagnée et la permutation des scores lorsque l’ordre des textes change. Les comparaisons d’indépendance et de permutation tolèrent 1e-4. Il passe aussi les poids vectoriels BGE-M3 au reclasseur, attend `null`, puis exige que le même moteur serve la demande suivante. Le temps par paire est imprimé comme mesure, sans seuil de réussite.

Le workflow `relais-v5-check.yml` installe le composant par `--relais-install-check`, lance ce contrôle et retire ses poids dans le nettoyage existant, y compris après un échec. La compilation et cette exécution Windows restent à réaliser par Claude. Ce petit corpus synthétique ne remplace ni le banc avec/sans reclassement sur des questions reformulées, ni la mesure sur un PC de 32 Go avec le gros modèle chargé. Le passage éventuel à Q4_K_M et l’activation par défaut restent à trancher après ces mesures.

## Moteur

Le moteur épinglé est [llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077), commit `9b2d8001a3c9a1451e5de7cc480833801b8f4b82`. L’ancien b12921 précède [l’intégration de Qwen4, PR 33626](https://github.com/ggml-org/llama.cpp/pull/33626).

Archive Windows CPU x64 : `llama-b13077-bin-win-cpu-x64.zip`, 25 640 500 octets, SHA-256 `19dacdc381efc6791e5100e12ffa7708591a4c2ef22fac3149d135e0e036df26`. L’archive a été téléchargée et vérifiée ; les 26 fichiers du sous-ensemble distribué sont épinglés dans `build-tools/relais/runtime.sha256`. Les structures de l’API native ont été comparées entre les deux en-têtes officiels ; leur disposition reste identique. L’essai ABI avec les DLL effectivement distribuées a ensuite réussi dans le [run Windows des modèles](benchmarks/2026-12-09-models-windows.md). La bibliothèque de la puce graphique vient de la même release : voir [Puce graphique Intel sous Windows x64](chantier-5.9/LOT-PUCE-INTEL-WINDOWS.md). Le convertisseur de grammaires a aussi été recompilé et les grammaires régénérées à partir des sources épinglées b13077.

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

Les limites plus courtes fournies explicitement au harnais restent prioritaires. Le démarrage du moteur possède sa propre limite. Pour le moyen, « Automatique » garde la correspondance rapide → `off`, équilibrée → `low`, approfondie → `high`. Qwen4 a sa propre règle, décrite plus bas. Le mini conserve son style `Direct` : sa réflexion reste désactivée, y compris si un niveau explicite a été choisi. Le réglage fin des modes est un autre lot.

Les anciens Qwen3.5-2B et Qwen3.5-9B conservent leur défaut mesuré sans réflexion à toutes les profondeurs de recherche ; leurs budgets de recherche restent distincts et un choix explicite de réflexion reste respecté. Le moyen, comme Qwen3.5, ne dispose pas des niveaux natifs Qwen4 : ses niveaux désignent des budgets de réflexion privés. Cette différence est affichée dans les réglages.

### Qwen4 : réfléchir aux tickets, pas aux phrases

Pour chaque ticket trouvé, Qwen4 dit par « oui » ou « non » s’il décrit le problème demandé. Le moteur mesure de combien il préfère l’un à l’autre. Quand les deux réponses sont proches, le modèle hésite, et c’est là qu’il se trompe le plus.

| Réflexion du modèle | Rédaction | Avis sur un ticket |
| --- | --- | --- |
| Automatique | directe | réflexion seulement en cas d’hésitation (écart inférieur à 2) |
| Désactivée | directe | direct |
| Légère | 128 tokens de réflexion | réflexion seulement en cas d’hésitation |
| Approfondie, Maximale | 512 ou 1 024 tokens | réflexion sur chaque ticket |

La règle vient de 479 tickets, chacun jugé trois fois par un grand modèle : sans réflexion, Qwen4 se trompe 39 fois. Réfléchir aux 34 tickets sur lesquels il hésite corrige dix erreurs et n’en crée aucune. Une réflexion plus courte, ou une hésitation définie plus largement, en crée. La rédaction, elle, donne les mêmes réponses avec et sans réflexion, en plus de temps : « Automatique » rédige donc directement. Les durées sont dans [Puce graphique Intel sous Windows x64](chantier-5.9/LOT-PUCE-INTEL-WINDOWS.md#mesures).

Les autres modèles n’ont pas cette mesure : leurs avis restent directs.

Pour les réponses sous grammaire, un passage de réflexion borné et privé précède la réponse finale contrainte, dans la même lecture de la demande. Il n’est jamais envoyé au callback de l’interface. Les balises de réflexion inattendues, y compris fragmentées entre deux morceaux de texte, sont retenues par le filtre de sortie. Le serveur OpenCode sépare également la réflexion de la réponse et ne préserve pas les traces privées dans l’historique.

L’en-tête officiel de Qwen4, `Reasoning effort is set to …`, et ses suffixes exacts sont appliqués au chemin natif et au CLI. Le serveur OpenCode utilise le modèle Jinja et les options natives d’effort et de budget.

## Température et valeurs initiales

La température personnalisée accepte toute valeur finie de 0 à 2 et reste prioritaire sur la température recommandée. Les cinq modèles du catalogue 5.9 sont décrits avec le statut **`official-provisional`**, sauf Qwen4 sans réflexion et à température recommandée, marqué **`measured-private`** : c’est le profil des séries privées et des mesures sur le portable de production, et sauf le Mini à température recommandée, marqué **`measured`**. Le premier statut regroupe la recommandation publiée et les valeurs provisoires conservées de l’architecture ; il ne signifie pas que chaque paramètre a été publié ou testé par Empero.

| Modèle actuel et mode | Température | Top-p | Top-k | Présence | Origine du choix |
| --- | ---: | ---: | ---: | ---: | --- |
| Mini, réflexion toujours désactivée | 0,7 | 0,8 | 20 | 0 | Référence non réfléchie de l’architecture Qwen3.5-4B, sans sa pénalité de présence : voir la mesure ci-dessous. |
| Moyen, sans réflexion | 0,7 | 0,8 | 20 | 1,5 | Référence non réfléchie de Qwen3.5-9B conservée en l’absence de consigne spécifique. |
| Moyen, avec réflexion | 0,6 | 0,95 | 20 | 1,5 | Température, top-p et top-k publiés par Empero, d’après le cahier ; présence héritée de Qwen3.5-9B. |
| Gros Qwen4, sans réflexion | 0,7 | 0,8 | 20 | 1,5 | Référence Qwen4 déjà appliquée. |
| Gros Qwen4, avec réflexion | 1,0 | 0,95 | 20 | 0 | Référence Qwen4 déjà appliquée. |

Ces valeurs n’extrapolent aucun score du 9B historique au 9B distillé. Pour les cinq modèles, la mémoire affichée reste une estimation et aucun réglage n’est présenté comme optimal sous Windows. Les budgets de réflexion restent de 128, 512 et 1 024 tokens pour les modes `low`, `high` et `xhigh`, et nuls pour `off`.

### Pénalité de présence du Mini

La pénalité de présence porte sur les 64 derniers jetons, donc d’abord sur l’extrait que le modèle vient de lire et qu’il doit répéter. Le [run Windows du 19 décembre 2026](https://github.com/M4D135/GLPI-Pilot/actions/runs/50417092489) a rédigé 31 cas fictifs quatre fois par réglage, avec OpenCode, le moteur et le modèle du pack public 5.9.20 :

| Température / top-p / présence | Premier brouillon accepté | Réponse refusée | Geste attendu dit | Résultat du cas documenté annoncé comme acquis | Mots absents des sources, par réponse | Jetons écrits |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0,7 / 0,8 / 1,5 (ancien défaut) | 115 sur 124 | 1 | 117 | 6 | 2,5 | 58 |
| **0,7 / 0,8 / 0 (défaut retenu)** | 113 sur 124 | 0 | 118 | 0 | 1,2 | 51 |
| 0,3 / 0,9 / 0 | 118 sur 124 | 2 | 116 | 0 | 1,0 | 45 |

Le nombre de brouillons acceptés ne départage pas les trois réglages. L’écart porte sur la fidélité à l’extrait : sans la pénalité, le modèle ajoute moitié moins de mots à lui et n’annonce plus comme acquis un résultat qui appartient au cas documenté. Seule la pénalité change, la température publiée reste. Le compte des mots absents des sources a été défini après lecture des textes : c’est un indice, pas un score. Les textes longs, comme l’analyse d’un document ou une conversation libre, n’ont pas été mesurés sans cette pénalité.

### Mesures historiques conservées

Pour les anciens Qwen3.5-2B et Qwen3.5-9B sans réflexion, le mode recommandé utilise toujours le profil mesuré : température **0,3**, top-p **0,9**, présence **0**. Le 2B est identifié `measured-extractive` : ses citations contrôlées restent nécessaires et la rédaction libre n’est pas qualifiée. [Résultats du 2B](benchmarks/2026-12-09-generation-2b-linux.md). Le 9B Qwen3.5 est identifié `measured-synthetic` : les six cas à froid et à chaud passent avec ce profil. Sur Linux, sa réflexion légère est environ quatre fois plus lente sans améliorer le score. [Résultats Linux du 9B](benchmarks/2026-12-09-generation-9b-linux.md).

Le [run Windows réel du Qwen3.5-9B](benchmarks/2026-12-09-models-windows.md) confirme séparément les **12/12** du profil retenu, un p50 au rang de première réponse utile à chaud de **10,47 s** (médiane conventionnelle : **11,58 s**) et l’annulation suivie d’une reprise conforme. Il réussit aussi quatre questions avec OpenCode réel, une analyse documentaire citée et une recherche BGE réelle. Ce corpus reste synthétique et borné : il ne qualifie ni le noyau KBZA privé, ni les trois modèles du catalogue 5.9, ni la vitesse sur le poste cible.

Le retrait des anciens 2B et 9B de la liste visible ne modifie pas non plus leurs profils publiés. Le banc garde ces **références officielles historiques** indépendantes des défauts mesurés de l’application, et un mode de réflexion explicite continue à les utiliser.

| Modèle et mode | Température | Top-p | Top-k | Présence |
| --- | ---: | ---: | ---: | ---: |
| Qwen3.5-2B, sans réflexion, texte | 1,0 | 1,0 | 20 | 2,0 |
| Qwen3.5-2B, avec réflexion, texte | 1,0 | 0,95 | 20 | 1,5 |
| Qwen3.5-9B, sans réflexion | 0,7 | 0,8 | 20 | 1,5 |
| Qwen3.5-9B, avec réflexion | 1,0 | 0,95 | 20 | 1,5 |

Dans ces profils, min-p vaut 0 et la pénalité de répétition 1. Les paramètres sont explicites dans le moteur natif, dans le CLI et dans l’overlay de requête du fournisseur OpenCode. La température est effectivement utilisée dans la chaîne d’échantillonnage native ; un changement de température ne recharge pas les poids du moteur résident. Un changement de profil OpenCode réinitialise son moteur et son composant pour éviter un réglage hérité du tour précédent.

Sources : [cahier du lot A et profil Empero](chantier-5.9/LOT-A-CATALOGUE.md), [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B), [Qwen3.5-4B](https://huggingface.co/Qwen/Qwen3.5-4B), [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B), [Qwen4](https://huggingface.co/Qwen/Qwen4-35B-A3B), [arguments llama.cpp épinglés](https://github.com/ggml-org/llama.cpp/blob/9b2d8001a3c9a1451e5de7cc480833801b8f4b82/common/arg.cpp), [schéma OpenCode 2.4.2 des overlays de modèles](https://github.com/anomalyco/opencode/blob/v2.4.2/packages/schema/src/config/provider.ts).

Un tour capture `RelaisGenerationChoice` et `RelaisChatSnapshot` dans deux scopes immuables. Deux conversations parallèles ne partagent pas de température mutable. Le contexte maître et les règles de l’audience sont incorporés au prompt ; leur empreinte invalide le composant OpenCode devenu obsolète. Les appels historiques sans scope gardent leur fonctionnement pour préserver les tests et les traitements qui n’ont pas choisi de nouveau profil.

## Banc réel de réglage

`tests/RelaisGenerationChecks` contient des contrôles rapides sans poids et un sweep de vraies générations. Il ne consulte aucun compte GLPI et n’utilise aucun document ou souvenir personnel. Les six cas fixes couvrent une adresse exacte, une version actuelle remplaçant une ancienne, une information absente, des sources contradictoires, une instruction malveillante dans une source et une valeur documentaire.

Chaque réponse est jugée sur la structure, la source attendue, un passage réellement présent **qui soutient la valeur demandée**, les valeurs attendues, les valeurs interdites et l’abstention. L’absence d’exception ne rapporte aucun point. Seules les variations typographiques d’apostrophes et d’espaces sont normalisées dans les citations.

Pour chacun des quatre modes, le sweep compare le profil officiel à une alternative orientée extraction : température 0,3 sans réflexion ou 0,6 avec réflexion, pénalité de présence nulle. Il mesure chaque cas à froid puis à chaud avec la même seed. La réutilisation réelle du moteur est enregistrée ; un repli sur le processus court n’est pas présenté comme un moteur chaud. Les timings distinguent la première réponse utile, le temps total et les passages internes. La RAM de pointe est mesurée séparément. Chaque profil subit une annulation, puis une nouvelle réponse dont la qualité est vérifiée.

Exemple PowerShell, après préparation du moteur et téléchargement vérifié des poids du modèle testé :

```powershell
dotnet run --project tests/RelaisGenerationChecks -- `
  --sweep C:\qualification\relais qwen3.8-9b-distill C:\qualification\bench-9b-distill.json `
  --modes=off,low,high,xhigh --pairs=2 --minutes=180 --turn-seconds=240
```

Les trois identifiants complets du catalogue sont acceptés. Les alias historiques `2b` et `9b` désignent toujours Qwen3.5-2B et Qwen3.5-9B pour reproduire leurs mesures et conserver les commandes de CI ; `qwen4` désigne la variante Qwen4 courante. Le mini reste sans réflexion, quel que soit le mode demandé au banc. `--cases=1` sert uniquement à une vérification rapide ; le protocole de sélection exige les six cas. Le rapport est sauvegardé après chaque cas et reste marqué incomplet jusqu’à la fin. Les codes de sortie sont 0 pour un candidat satisfaisant les critères dans chaque mode, 2 pour un budget global épuisé, 3 pour un essai terminé sans candidat qualifié. Aucun résultat ne modifie automatiquement les préférences enregistrées.

La commande `--linux-native` est réservée au banc Linux, avec les bibliothèques Linux officielles du même commit placées dans le dossier du pack. Elle ne constitue pas une qualification Windows. L’identité de naissance du parent Linux est lue exactement dans `/proc/<pid>/stat`, et celle de Windows conserve ses ticks natifs ; aucun écart de temps arbitraire n’est accepté pour lancer un worker.

La sélection finale des défauts doit passer les mêmes cas sur le pack Windows, puis les essais intégrés de recherche, de RAG, de BGE, de mémoire, d’OpenCode et d’abstention. Un ordinateur dépourvu de la RAM nécessaire à Qwen4 ne peut pas qualifier ce modèle par extrapolation depuis le 2B. Le lot A ne compile ni n’exécute ce banc : sa CI et les mesures Windows restent à réaliser par Claude, sans nouvelle preuve de qualité, de mémoire ou de vitesse annoncée ici.
