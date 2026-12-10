# GLPI-AIPilot 5.9 — lot A : catalogue des modèles

Cahier des charges pour l'agent qui écrit le code (ChatGPT, depuis GitHub).
Rédigé le 10 décembre 2026 par Claude Code, à partir des décisions de David.

## Où travailler

- Dépôt : `M4D135/GLPI-Pilot`.
- Base : branche `integration/5.9.0`. Elle part de `main`, où la 5.8 est fusionnée depuis le 10 décembre avec ses correctifs, et y ajoute ce cahier et la mise à niveau du noyau KBZA.
- Tes commits : branche `agent/chatgpt-59-catalogue`, créée depuis `integration/5.9.0`.
- Livraison : une PR **brouillon** de `agent/chatgpt-59-catalogue` vers `integration/5.9.0`.
- Ne pousse jamais sur `main`, `integration/5.9.0` ni `ci/packs-prives-5.8`. Ne fusionne rien.

## Décisions de David (10 décembre 2026)

1. La qualité de réponse passe avant la vitesse.
2. Le catalogue propose trois modèles de chat, de nouvelle génération :
   - **mini** : Qwen3.8-4B distillé (déjà au catalogue, `DistilledId`) ;
   - **moyen**, pour les PC de 16 Go de RAM : Qwen3.8-9B distillé (nouveau) ;
   - **gros**, pour les PC de 32 Go de RAM : Qwen4-35B-A3B en GSQ-RCO IQ3_XXS (remplace les fichiers Q2_K de la 5.8, sous le même identifiant `qwen4-35b-a3b`).
3. Qwen3.5 (2B et 9B) sort de la liste proposée. Ses entrées restent lisibles et installables pour les postes qui l'ont déjà : on ne supprime aucun poids d'utilisateur.
4. On réglera les modes de raisonnement plutôt que de multiplier les modèles. Ce réglage fin est un autre lot : ici, garde la correspondance actuelle (rapide → off, équilibré → low, approfondi → high).
5. Les cartes NVIDIA (CUDA) sont un autre lot. N'y touche pas.

## Fichiers des modèles (relevés sur l'API Hugging Face le 10 décembre 2026)

### Moyen — Qwen3.8-9B distillé

| Champ | Valeur |
|---|---|
| Identifiant | `qwen3.8-9b-distill` |
| Source affichée | `empero-ai/Qwen3.8-9B` |
| Dépôt des fichiers | `empero-ai/Qwen3.8-9B-Distill-GGUF` |
| Révision | `760121cd70bb4c36b2b5ec58eb765e0df5987efe` |
| Fichier distant | `Qwen3.8-9B-Q4_K_M.gguf` |
| Nom local | `qwen3.8-9b-distill-q4_k_m.gguf` |
| Octets | `5780090176` |
| SHA-256 | `df13d66021cef676f82be74053220fd75af6bf2a6a7fb77f5222ab9e50744a7a` |
| Licence | Apache 2.0 |

D'après sa fiche : distillation de Qwen3.8 2.4T A95B dans l'architecture Qwen3.5-9B ; modèle à réflexion (chaque réponse commence par un bloc `<think>`) ; gabarit de conversation inclus dans le fichier ; réglages conseillés `temperature=0.6, top_p=0.95, top_k=20`.

Style de demande : `RelaisPromptStyle.Thinking`, comme le Qwen3.5-9B dont il a l'architecture, pour que les modes de réflexion s'appliquent. Profil publié : température 0,6, top-p 0,95, top-k 20 quand il réfléchit. C'est provisoire tant que le banc ne l'a pas mesuré : ne le présente pas comme mesuré.

### Gros — Qwen4-35B-A3B, GSQ-RCO IQ3_XXS

Deux fichiers forment un seul modèle. Le premier contient les tenseurs : `MetadataOnly` vaut donc `false`.

| Champ | Fichier 1 (modèle) | Fichier 2 (table n-gram) |
|---|---|---|
| Dépôt | `ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF` | le même |
| Révision | `5ad37d0645bfce69cab202c1077fad1243e25bed` | la même |
| Fichier distant | `Qwen4-35B-A3B-GSQ-RCO-IQ3_XXS-00001-of-00002.gguf` | `ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf` |
| Nom local | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf` | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf` |
| Octets | `15537914144` | `21760487616` |
| SHA-256 | `6c9edd5ee7913f23bb57160408b0f9c7acf9d92354b84dcaba7bdbc0a0e5b033` | `537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e` |

- Source affichée : `Qwen/Qwen4-35B-A3B`. Licence Apache 2.0.
- La table n-gram est la même pour toutes les versions GSQ-RCO. Sa fiche demande de la placer à côté du modèle sous le nom du second fichier (`…-00002-of-00002.gguf`) : llama.cpp la lit alors sur le SSD, sans la charger en mémoire. Le nom local ci-dessus fait exactement cela.
- Attention : le fichier distant de la table est dans le sous-dossier `ngram/`. Vérifie que le téléchargement et le contrôle des noms acceptent un `RemoteFile` avec un `/`, et ajoute un test.
- Ces fichiers demandent llama.cpp avec le support de Qwen4 (PR ggml-org/llama.cpp#33626). Le moteur épinglé, **b13077** (`build-tools/relais_pack.py`), l'a déjà. **Ne change pas la version du moteur.**
- Qualité annoncée par ISTA-DASLab pour IQ3_XXS : 100,2 % de la moyenne du modèle complet sur trois bancs publics. Nous ne l'avons pas mesurée.

### Mini — Qwen3.8-4B distillé

Déjà au catalogue (`DistilledId`, `qwen3.8-4b-distill`). Rien à changer dans ses fichiers.

## Ce qu'il faut changer

1. `src/GlpiPilot/Core/RelaisModelCatalog.cs`
   - Ajoute l'entrée du moyen et remplace les fichiers de `Qwen4Id`.
   - `ChatIds` devient : mini, moyen, gros, dans cet ordre.
   - Mémoire nécessaire (`MemoryNeeds`), en estimation et donc hors de `MeasuredNeeds` : moyen 8,2 Gio (valeur mesurée du Qwen3.5-9B Q4_K_M de même architecture et de taille voisine) ; gros 16,5 Gio (14,5 Gio de fichier en mémoire, plus le contexte et les tampons).
   - Conseil par poste (`RecommendedId`, `Advised`, `LargeMemory`) : le gros à partir de 30 Gio de RAM installée, le moyen à partir de 15 Gio, sinon le mini. Garde la règle existante : un modèle « tight » n'est conseillé que si la mémoire libre du moment le couvre avec 1 Gio de marge. Aujourd'hui le 9B n'est pas conseillé sous 23 Gio : c'est ce seuil que la décision de David remplace.
   - Les replis qui rendent `FastId` quand rien n'est choisi ni installé rendent désormais le mini. `Preferred` : gros, moyen, mini, puis les anciens.
   - Descriptions en français simple, une ou deux phrases, sans chiffre de vitesse inventé. Écris « mémoire estimée » quand ce n'est pas mesuré.
2. `src/GlpiPilot/Core/RelaisGenerationSettings.cs`
   - Les profils « mesurés » restent ceux du 2B et du 9B Qwen3.5 : ils ne s'appliquent pas aux nouveaux.
   - Ajoute le profil publié du moyen. `Describe` rend `official-provisional` pour les trois modèles courants.
3. Tout autre endroit de `src/` qui suppose que le 2B ou le 9B Qwen3.5 sont les modèles courants (`FastId`, `BalancedId`, `IsCurrent`, `SelectionNotice`, `RelaisHarnessFits`…). Cherche-les tous et traite-les un par un.
4. Tests : mets à jour ceux qui vérifient la liste proposée, le conseil par poste et les profils. Ajoute des tests pour : identifiants uniques ; tailles et empreintes au bon format ; `ChatIds` égal aux trois modèles ; conseil à 8, 16 et 32 Gio de RAM ; les deux fichiers de Qwen4 reconnus comme un seul modèle installé ; un ancien modèle installé toujours utilisable.
5. `docs/Assistant-Modeles-Generation.md` : la liste des modèles de la 5.9, avec ce qui est mesuré et ce qui ne l'est pas.

## Ce qu'il ne faut pas toucher

- `tests/RelaisLiveChecks/WrittenJourney.cs`, `AgentHarnessJourney.cs`, `AgentJourney.cs`, `SupportFallbackChecks.cs`, `Program.cs` et `tests/LibraryCollectionJourneyChecks/TargetedCollectionJourneyChecks.cs` : ils viennent d'être alignés sur la 5.8 et qualifiés. N'y change que ce que le catalogue impose (un identifiant de modèle), et dis-le dans la PR.
- `.github/workflows/`, `build.ps1`, `build-tools/` : le modèle livré en pack et le modèle par défaut de la CI restent le Qwen3.5-2B dans ce lot. Leur passage au mini est le lot C.
- Le numéro de version (5.8.0), le moteur, KBZA, la politique de preuve stricte.
- Aucun comportement hors du catalogue, du conseil par poste et des profils de génération.

## Règles du dépôt

- C# : `TreatWarningsAsErrors` et `Nullable` sont actifs dans les projets de tests. Une variable inutilisée ou une annotation de trop casse la compilation.
- Commentaires de code en anglais, qui expliquent le pourquoi. Textes affichés en français, avec l'apostrophe typographique `’`.
- Pas de nouvelle dépendance. Pas de test affaibli ni supprimé pour faire passer la CI : si un test te semble faux, dis-le dans la PR.
- Messages de commit en français, à l'impératif, un sujet par commit.
- Tu ne peux pas compiler : relis chaque signature que tu appelles. Claude lance la CI (`relais-v5-check.yml` et le contrôle court des PR) et te rapporte les erreurs.

## Ce que la PR doit dire

- Les fichiers modifiés et pourquoi.
- Chaque choix que ce cahier ne tranchait pas.
- Ce qui n'est pas vérifié : aucune mesure de qualité, de mémoire ni de vitesse n'existe encore pour le moyen et le gros sous Windows.
- Les changements dont tu aurais besoin dans les fichiers interdits, décrits sans les faire.
