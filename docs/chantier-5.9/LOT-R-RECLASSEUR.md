# GLPI-AIPilot 5.9 — lot R : reclasseur

Cahier du chantier, rédigé le 10 décembre 2026 par Claude Code à partir des décisions de David.
Branche de travail : `feat/59-reclasseur`, créée depuis `integration/5.9.0`.

## Pourquoi

- L'application n'a aucun reclasseur. La recherche par le sens ordonne ses candidats par fusion des rangs lexicaux et vectoriels (BGE-M3), pour les tickets, les documents et les conversations.
- Un reclasseur relit chaque paire « question, passage » et lui donne un score de pertinence. Il ne trouve rien de nouveau : il choisit, parmi les passages déjà trouvés, ceux qui passent en premier.
- Seule mesure disponible, côté KBZA (lot vitesse, 19 novembre 2026, 105 vraies questions) : 42 questions avec le bon passage dans les cinq premiers résultats avec reclassement, 32 sans. Cette mesure porte sur des conversations et sur un autre modèle. Elle indique un gain possible, elle ne le prouve pas pour GLPI.
- Décision de David (10 décembre 2026) : la qualité de réponse passe avant la vitesse.

## Modèle

Relevé sur l'API Hugging Face le 10 décembre 2026.

| Champ | Valeur |
| --- | --- |
| Modèle | `BAAI/bge-reranker-v2-m3`, révision `953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e` |
| Licence | Apache 2.0 |
| Dépôt des fichiers | `gpustack/bge-reranker-v2-m3-GGUF`, révision `3093af03b1a635e67b084b1d8c03c5f5e020fd05` |
| Fichier Q8_0 | `bge-reranker-v2-m3-Q8_0.gguf`, 635 676 416 octets, SHA-256 `a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3` |
| Fichier Q4_K_M | `bge-reranker-v2-m3-Q4_K_M.gguf`, 438 376 864 octets, SHA-256 `e186a244ed455b4ab66ec64339ce7427a6ae13f5c0b5e544de96e50f0f8b3673` |

- Même famille et même éditeur de fichiers que le BGE-M3 déjà embarqué (`gpustack/bge-m3-GGUF`) : même architecture, même découpage en jetons, même chaîne de téléchargement et de vérification.
- La quantification se tranche par la mesure : Q8_0 d'abord pour la qualité, Q4_K_M si la mémoire ou le délai l'imposent.
- Écartés : les reclasseurs Jina (`jina-reranker-v2-base-multilingual`, celui de KBZA, et `jina-reranker-v3`) sont sous licence CC-BY-NC, donc non commerciale. `Qwen3-Reranker-0.6B` (Apache 2.0, 639 153 184 octets en Q8_0 chez `ggml-org`) passe par un gabarit de génération, un autre chemin du moteur : à comparer plus tard, pas dans ce lot.

## Ce que le moteur sait déjà faire

Vérifié dans les sources de llama.cpp `b13077`, la version épinglée par le pack :

- `LLAMA_POOLING_TYPE_RANK = 4` attache la tête de classement ; `llama_get_embeddings_seq` rend alors `float[n_cls_out]`, le score de la paire ; `llama_model_n_cls_out` donne ce nombre.
- Pour un modèle sans gabarit `rerank`, le serveur de llama.cpp compose la paire ainsi (`tools/server/server-common.cpp`, `format_prompt_rerank`) : `[BOS] question [EOS] [SEP] passage [EOS]`, chaque jeton spécial n'étant ajouté que si le vocabulaire le demande (`llama_vocab_get_add_bos`, `_eos`, `_sep`). Question et passage sont découpés sans jeton spécial.
- Le moteur résident de l'application charge déjà un second modèle à côté du modèle de chat pour les vecteurs (`RelaisLlamaNative.Vectors`) et lie déjà `llama_get_embeddings_seq`.

## Étapes

| Étape | Contenu | État |
| --- | --- | --- |
| R0 | Pont KBZA : `HostReranker`, appel `rerank`, drapeau `--rerank`, repli sur l'ordre de fusion. | Fait, `fa4fc60`, 42 contrôles locaux |
| R1 | Moteur : emplacement de classement dans `RelaisLlamaNative`, protocole du processus de travail, `RelaisLocalModel.RankAsync` ; contrôles statiques des liaisons. Aucun appelant. | Fait, `22a1b62` ; liaisons vérifiées sur le vrai `llama.dll` (run 48598375567) |
| R2 | Composant : catalogue Q8_0, installation explicite, vérification, reprise, retrait et réglage de conversation désactivé par défaut. | Fait, `61547b2` à `f418a91` ; qualifié par windows.yml (run 48640172163) et intégré. |
| R3a | Conversations : l’hôte KBZA répond à `rerank` et passe `--rerank` avec le choix activé, les poids et le moteur résident disponibles. | Fait, `f6dcf1d`, et intégré. Côté hôte, qualifié par windows.yml (`KbzaRankingChecks`, run 48640172163). Le parcours avec le vrai noyau KBZA (`KbzaRuntimeChecks`) passe sur le Mac depuis le 12 décembre 2026 (dernière section) ; son volet Windows reste à rejouer dans la qualification privée. |
| R3b | Tickets et documents : reclasser les premiers candidats avant de choisir les sources. | Fait, `20ce081` et `80d18ed` ; qualifié par windows.yml (run 48755931277) et intégré. Aucun gain mesuré : R4. |
| R4a | Contrôle réel Windows `--relais-rank-real`, installation du reclasseur et exécution dans `relais-v5-check.yml`. | Fait, `b6df0b7` ; vert avec les poids exacts (run 48640163675), puis à chaque qualification par windows.yml. |
| R4 (suite) | Banc avec/sans reclassement, mémoire et délai sur le poste cible, puis décision du réglage par défaut. | À faire ; aucun gain ni défaut nouveau annoncé. |

## Lot confié à l'agent qui écrit le code : R2, R3a et R4a

Pour ChatGPT, depuis GitHub. Les règles du dépôt sont celles du lot A (`LOT-A-CATALOGUE.md`, « Règles du dépôt ») : tu ne peux pas compiler, relis chaque signature ; Claude lance la CI et te rapporte les erreurs.

### Où travailler

- Base : branche `feat/59-reclasseur`. Tes commits : branche `agent/chatgpt-59-reclasseur`, créée depuis elle.
- Livraison : une PR **brouillon** vers `feat/59-reclasseur`. Ne pousse ni sur `main`, ni sur `integration/5.9.0`, ni sur `feat/59-reclasseur`. Ne fusionne rien.

### Ce qui existe déjà, à ne pas refaire

- Pont (`tools/kbza/glpi_bridge.py`) : `HostReranker`, drapeau `--rerank`, `RERANK_PROFILE = "glpi-bge-reranker-v2-m3/1"`. L'appel `rerank` envoie `{query, texts, profile}` (64 textes au plus, 1 200 caractères chacun, question de 4 096 caractères au plus) et attend `{profile, scores}`, un nombre fini par texte. Tout autre résultat rend l'ordre de fusion.
- Moteur : `RelaisLocalModel.RankAsync(packRoot, weights, question, passages, ct, background)` rend `float[]?`. `null` veut dire « pas de classement ici » : l'appelant garde son ordre.

### À faire

1. **Catalogue (R2)**, `RelaisModelCatalog.cs` : `RankingId = "bge-reranker-v2-m3"` et `Ranking`, calqué sur `Meaning`, avec le fichier Q8_0 du tableau ci-dessus (dépôt, révision, nom distant, nom local `bge-reranker-v2-m3-q8_0.gguf`, octets, SHA-256). `Get(id)` le rend. Il n'entre ni dans `ChatIds` ni dans ce qui se sélectionne comme modèle de langage. `RankingOption(packRoot)` calqué sur `MeaningOption`. Installation, vérification, reprise et retrait passent par les chemins existants, avec les mêmes contrôles que BGE.
2. **Statut et réglages** : l'état de l'assistant expose `ranking` à côté de `meaning`. Dans Réglages › Assistant, une carte « Reclassement des résultats » calquée sur celle de BGE (installer, vérifier, retirer), et une case « Reclasser les souvenirs de conversation », décochée par défaut et enregistrée comme les autres réglages de l'assistant. Le texte dit que le gain n'est pas encore mesuré.
3. **Hôte KBZA (R3a)** :
   - `RelaisKbza.cs` : un paramètre `rerank` ajoute l'argument `--rerank` ; l'appel `rerank` n'est accepté que si ce drapeau a été passé.
   - `PilotApplication.RelaisKbza.cs` : le drapeau est passé quand la case est cochée, que les poids sont installés et que le moteur résident sert. Le rappel valide le profil (une constante partagée, comme `RelaisKbza.VectorProfile`), la question et les textes aux bornes ci-dessus, puis appelle `RankAsync`. Sur `null` ou un nombre de scores différent, il lève une exception : le pont garde alors l'ordre de fusion. Mêmes règles que `embed` pour l'arrière-plan, la priorité et la vérification d'identité.
4. **Contrôle réel (R4a)**, `tests/TicketResolutionChecks` : `--relais-rank-real <pack>`, sous Windows seulement, poids installés exigés.
   - En français, un passage pertinent obtient un score supérieur à un passage hors sujet ; deux appels identiques rendent les mêmes scores.
   - Indépendance des paires : le score d'un passage est le même seul ou accompagné, à 1e-4 près, et l'ordre inversé des passages permute les scores.
   - Les poids de BGE-M3 passés comme reclasseur rendent `null`, et le moteur sert encore la demande suivante.
   - Le contrôle imprime le temps par paire : une mesure, pas un seuil.
   - `relais-v5-check.yml`, seul workflow que tu peux modifier : `bge-reranker-v2-m3` s'ajoute aux identifiants installés par `--relais-install-check`, puis une étape lance ce contrôle. Les poids sont retirés à la fin comme les autres.
5. **Contrôles sans modèle** : catalogue (identifiant unique, taille et empreinte au bon format, absent de `ChatIds`), statut et option, rappel de l'hôte avec un faux classement calqué sur `RelaisTestVectors` (scores transmis, refus sans drapeau, exception sur un nombre inexact), carte et case dans `relais-ui.cjs`.
6. **Documentation** : la ligne « Reclassement » de `docs/KBZA-INTEGRATION.md`, le composant dans `docs/Assistant-Modeles-Generation.md`, et les états R2, R3a et R4a de ce cahier.

### Ce que ce lot ne touche pas

- La recherche des tickets et des documents : c'est R3b, le lot suivant.
- Le noyau KBZA, et le pont sauf erreur avérée, à décrire dans la PR.
- `build.ps1`, `build-tools/`, les autres workflows, le numéro de version, la preuve stricte.

### Choix de réalisation R2, R3a et R4a

- Base retenue : `1a542393cbf3b4d3388ab39bc78deaea953cd729`, tête de `feat/59-reclasseur` contenant déjà le lot A et sa correction `5f1f77e`. Les changements du reclasseur restent sur `agent/chatgpt-59-reclasseur`.
- La préférence `rerank` utilise le stockage local existant des réglages de l’assistant (`glpi-pilot:relais:rerank`, valeur par défaut `off`) et voyage comme booléen dans les demandes de chat et de mémoire. Installer les poids ne l’active pas.
- Le raccord utilise le connecteur BGE existant du pont. BGE-M3 doit donc être disponible en plus du reclasseur ; aucun classement lexical séparé ni téléchargement automatique de BGE n’est ajouté.
- Le résident est évalué comme une capacité disponible : il peut démarrer au premier rappel après l’inactivité. Le mode processus court, le prêt au harnais, une modification du pack et les arrêts ayant rendu le résident indisponible empêchent son annonce. Un refus ultérieur de `RankAsync` conserve le repli du pont.
- Le classement reçoit un budget propre de deux minutes. Seulement lorsqu’il est annoncé, l’enveloppe KBZA ajoute ce budget aux 20 secondes de premier plan ou aux 45 secondes d’arrière-plan, afin que le pont puisse recevoir un échec du classement et rendre son ordre de fusion. Les annulations utilisateur et les budgets supérieurs existants des tours restent prioritaires.
- Le retrait des poids n’existait pas pour BGE dans cette interface. L’opération ajoutée est limitée au reclasseur, avec confirmation explicite, libération du moteur, verrouillage des dossiers concernés et refus des liens. Les modèles de chat, BGE-M3 et les données de mémoire ne sont pas retirés par cette opération.
- Le statut `removable` conserve le bouton de retrait lorsqu’il ne reste qu’un téléchargement `.partial`. Les copies du reclasseur reconnues par le catalogue sont retirées ensemble ; un dossier de pack sans fichier concerné ne reçoit aucun verrou d’écriture. Le choix de la case est conservé après le retrait.
- Le contrôle réel utilise une procédure VPN, un contexte général VPN et une recette hors sujet. Deux appels identiques exigent les mêmes scores ; l’indépendance, la permutation et la demande après refus acceptent un écart de `1e-4`. Une garde globale de huit minutes et une étape CI de dix minutes bornent les blocages, sans fixer de seuil de performance. Le nettoyage existant avec `if: always()` couvre déjà le nouveau GGUF.

Ces changements ont depuis été compilés et qualifiés sous Windows : contrôles C# sans modèle, vrai moteur avec les poids exacts et côté hôte du rappel KBZA (runs 48640163675 et 48640172163). Le parcours avec le vrai noyau KBZA a été joué ensuite sur le Mac (dernière section) ; son volet Windows reste à rejouer dans la qualification privée. Rien de cela ne mesure la qualité. La comparaison de justesse, la mémoire avec le gros modèle et le choix éventuel de Q4_K_M restent ouverts.

### Réalisation R3b, 11 décembre 2026

Premier jet écrit par le Spark, relu, corrigé et complété par Claude sur `feat/59-reclasseur-r3b`.

- **Branchement.** `RelaisTalk.Rank` porte le reclasseur de la question. `RelaisRankerOf` ne le fournit que si la case est cochée et que `KbzaRerankEnabled` confirme les poids et le moteur résident. Sinon il vaut `null`, et chaque recherche suit son code d'aujourd'hui.
- **Tickets.** `RelaisSearch.ReadAsync` lit un vivier de 10 cas (`RelaisThresholds.RerankTickets`), avec le même ordre, les mêmes exclusions et les mêmes regroupements par solution. Les cas qui contiennent ce que le message nomme exactement restent en tête, dans leur ordre, et aucun score ne les écarte. Les autres sont classés par score décroissant, l'ordre de fusion départageant les égalités, jusqu'à 3 cas au total. Le reclasseur lit le titre et l'extrait de la meilleure solution (1 200 caractères), avec la question bornée à 4 096 caractères.
- **Documents.** `RelaisDocumentRecall.SearchAsync` classe de la même façon un vivier de 10 passages (`RerankPassages`) et rend le même nombre de passages qu'aujourd'hui. Les droits, l'empreinte et l'activation de chaque passage sont revérifiés comme avant.
- **Repli exact.** Le chemin d'aujourd'hui est recalculé tel quel, sans approximation, dans ces cas :
  - moins de deux cas à classer ;
  - aucun score, un nombre de scores différent ou un score non fini ;
  - une erreur du moteur, un délai dépassé (30 s par recherche) ou des poids retirés.

  L'annulation de l'appelant reste une annulation.
- **Compte de la question.** `RelaisRankRun` publie le composant `rerank` à côté de BGE, OpenCode et KBZA :
  - en cours ;
  - utilisé, avec le nombre de sources ordonnées ;
  - repli, avec sa raison, y compris un reclasseur demandé mais indisponible.

  La réponse l'affiche (« Reclasseur · Ordre des sources ») et le banc l'enregistre dans chaque ligne.
- **Banc.** `relais.bench.start` accepte `rerank`, le transmet à chaque question et l'inscrit dans l'en-tête du rapport (`reclassement` : non demandé, demandé, ou demandé mais indisponible sur ce poste). Le tableau des composants gagne les colonnes « Reclasseur » et « Sources ordonnées ». Réglages › Assistant lance le banc avec la case du reclasseur.
- **Interface.** La case devient « Reclasser les souvenirs, tickets et documents ». Elle reste décochée par défaut, et sa clé ne change pas.
- **Chemins couverts.**
  - La réponse rédigée depuis la bibliothèque : `RelaisAnswer`, pour les tickets et les documents.
  - La recherche de tickets des outils OpenCode : `RelaisLibraryTools`.
  - La réponse rédigée en direct à partir des tickets conservés : `PilotApplication.RelaisWritten.cs`.
- **Non couverts.**
  - Le parcours sans modèle de langage : `TicketLibraryRelaisAssistant.FindAsync` reclasse ses documents, pas ses tickets.
  - L'appel de la bibliothèque par l'agent (`RelaisAgentTalk`) : il ne reçoit pas le choix de la question.
  - `RetellAsync` garde volontairement l'ordre de la réponse précédente qu'il raconte.
- **Contrôles sans modèle.**
  - `RelaisVectorChecks.RerankedAsync` : ordre inversé, égalités, cas exact en tête, quatre réponses inutilisables, annulation.
  - `RelaisVectorChecks.RankRun` : le compte de la question.
  - La partie reclassement de `RelaisDocumentAnswerChecks`.
  - `RuntimeSessionChecks --relais-ranking-only` : branchement, composant, repli et annulation.

  Aucun de ces contrôles ne mesure un gain : c'est l'objet de R4.

## Mesure (R4)

- Contrôle réel en CI Windows, avec les vrais poids : en français, un passage pertinent obtient un score supérieur à un passage hors sujet, et l'ordre de trois passages est celui attendu.
- Banc de l'assistant : le même fichier de questions rejoué avec et sans reclassement (« Comparer deux passages », `docs/Banc-Relais.md`). Les questions tirées de l'historique reprennent le titre exact du ticket : il faut un jeu de questions reformulées, sinon le taux sans reclassement est déjà au maximum.
- Sur un vrai PC de 32 Go : délai ajouté par question, mémoire de pointe avec le gros modèle chargé.
- Le reclassement n'est activé par défaut que si le banc montre un gain de justesse.

## Ce qu'il ne faut pas toucher

- La preuve stricte : un score de pertinence n'établit pas qu'un passage est vrai, et ne donne aucun droit sur une source. Les droits et les citations sont revérifiés comme aujourd'hui, après le reclassement.
- L'ordre actuel reste le repli : sans reclasseur installé, sans réglage, sur un refus ou un délai dépassé, la recherche rend exactement ce qu'elle rend aujourd'hui.
- Le noyau KBZA épinglé : le pont lui passe un reclasseur, il n'est pas modifié.
- Aucune nouvelle dépendance, aucun service, aucun appel réseau hors du téléchargement explicite du fichier épinglé.

## Vrai noyau KBZA sur le Mac, 12 décembre 2026

Le contrôle du reclasseur avec le vrai noyau n'avait jamais tourné, faute de composant privé. Il a été joué sur le Mac avec le noyau épinglé `eb47675`. Les 135 fichiers autorisés ont été extraits du dépôt KBZA de David sur son Forgejo, en lecture seule ; `prepare.py` a vérifié leurs empreintes. La copie GitHub `M4D135/kbza` n'a pas ce commit. Aucun des deux dépôts n'a été modifié.

- **Premier essai, en échec.** La recherche de base ne rendait rien. Le contrôle enregistrait son historique sans vecteurs : le moteur restait lexical, et la projection demandée ensuite ne traitait aucun message. L'application, elle, enregistre avec les vecteurs dès que BGE est installé, puis lance la projection : son ordre est le bon.
- **Contrôle corrigé.** L'historique est enregistré comme le fait l'application avec BGE. Le contrôle exige aussi que la projection traite les messages, et affiche la réponse reçue en cas d'échec. Les cinq contrôles KBZA de l'hôte passent (`--kbza-only`, avec le Python 3.14 de Homebrew).
- **Script de qualification Windows.** `Invoke-Qualification.ps1` exigeait exactement quatre contrôles KBZA. Le reclasseur en a ajouté un cinquième le 10 décembre : la qualification privée aurait échoué, même avec tout au vert. Le script en exige maintenant cinq.
- **Pont.** Les 42 contrôles Python passent contre les sources exactes. Avec un Python 3.12 autonome, dont SQLite est intégré à l'interpréteur, un contrôle de démarrage échoue, car il cherche le fichier du module SQLite. Ce n'est pas un défaut du noyau : ce contrôle visait le runtime Cygwin, où il passait en 5.8.

Reste le volet Windows : runtime Cygwin, BGE réel, second compte, packs et vrai exécutable. Il demande une machine Windows. Ce jour-là, le PC Windows de David ne répondait pas, et la CI d'un dépôt privé est bloquée.
