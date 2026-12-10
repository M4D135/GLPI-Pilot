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
| R1 | Moteur : emplacement de classement dans `RelaisLlamaNative`, protocole du processus de travail, `RelaisLocalModel` ; contrôles statiques des liaisons. Aucun appelant. | À faire |
| R2 | Composant : entrée de catalogue calquée sur `RelaisModelCatalog.Meaning`, téléchargement à la demande, réglage « Reclasser les résultats », désactivé tant que le gain n'est pas mesuré. | À faire |
| R3 | Branchements : l'hôte KBZA répond à `rerank` et passe `--rerank` ; la recherche des tickets et des documents reclasse ses premiers candidats avant de choisir ses sources. | À faire |
| R4 | Mesure, puis décision du réglage par défaut. | À faire |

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
