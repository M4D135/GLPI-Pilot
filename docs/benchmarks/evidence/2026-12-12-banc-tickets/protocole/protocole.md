# Retrouver un ticket à partir de trois mots

Le banc appelle la méthode `TicketLibraryStore.SearchAsync` de la version évaluée. La base SQLite de test est une copie privée et cohérente de la bibliothèque projetée depuis 878 tickets pseudonymisés. Toutes les requêtes cherchent parmi les 878 tickets, sans filtre de statut. Aucun modèle génératif n’intervient dans cette mesure.

## Constitution des requêtes

Le dictionnaire compte 189 mots du support informatique. Pour chaque description initiale, le banc sélectionne trois mots distincts du dictionnaire rencontrés dans au moins deux tickets. Il choisit le mot hors titre le moins fréquent, puis le plus rare et le plus courant des mots restants. Il exclut une suite identique à un titre. Sur les 878 tickets, 425 remplissent ces conditions. Les 453 autres restent indexés et peuvent apparaître dans les résultats.

Une seconde version remplace un seul indice par un terme associé prédéfini lorsque le dictionnaire le permet. Les deux versions sont comparées sur les mêmes 236 tickets. Certaines paires de mots sont des reformulations approximatives. Le jeu est figé avant consultation des rangs. Les deux révisions utilisent les mêmes requêtes et la même copie de départ.

## Lecture des résultats

Pour chaque ticket de départ, le banc relève sa présence parmi les 1, 5 et 10 premiers résultats. Le rang réciproque moyen compte 1/rang si le ticket se trouve parmi les dix premiers, et zéro sinon. Le temps porte sur un appel de recherche ramenant dix résultats au maximum, extraits compris. Chaque requête distincte est chronométrée une fois sur CPU. Les requêtes identiques de plusieurs tickets partagent le même classement. La mesure porte sur des indices tirés des descriptions. D’autres tickets de la liste peuvent être pertinents. Les questions libres et la justesse des réponses sont évaluées à part.

## Rejeu sur une copie de travail

1. Préparer la projection privée et la bibliothèque avec le protocole du banc conversationnel.
2. Exécuter `python3 preparer.py DOSSIER_PROJECTION DOSSIER_BANC` dans un dossier vide disposant de droits privés. Le script produit la copie SQLite et le jeu de requêtes.
3. Dans ce dossier, compiler avec `dotnet build -c Release Recherche.csproj`. Le projet lie les sources Core du dépôt à la révision évaluée et utilise le SDK de `global.json`.
4. Exécuter `dotnet bin/Release/net10.0/Recherche.dll DOSSIER_BANC`, puis `python3 resumer.py DOSSIER_BANC SHA_DU_CODE`. Pour comparer, conserver les fichiers privés d’origine, les réutiliser dans un nouveau dossier, exécuter l’hôte de la seconde révision et utiliser `python3 comparer.py DOSSIER_AVANT DOSSIER_APRES`.
5. Les fichiers `banc-recherche.json` et `comparaison.json` contiennent les mesures agrégées. Les correspondances de tickets et les résultats individuels demeurent dans les dossiers privés du banc.

## Contrôle avec des suivis absents de l’index

Un second jeu utilise le premier suivi de chaque ticket qui contient au moins trois mots distincts du dictionnaire. Le même algorithme sélectionne ensuite les indices. Le produit recrée une bibliothèque de 878 tickets en retirant l’intégralité des 2 014 suivis avant indexation. La rubrique utilisée pour former la requête est donc absente. La recherche doit retrouver l’incident par son titre, sa description ou sa solution. Les rubriques privées restent exclues comme dans le premier banc.

329 tickets ont pu fournir une requête de trois indices et 222 d’entre eux une variante reformulée. Chaque version du logiciel interroge la même copie. Cette mesure évalue une difficulté différente de la recherche d’un passage dont les mots sont encore présents.

Dans un dossier privé vide, placer uniquement la projection sous `projection.privee.json` puis lancer `dotnet bin/Release/net10.0/Recherche.dll --index-sans-suivis DOSSIER_PROJECTION_MASQUEE`. Utiliser ensuite `python3 preparer.py DOSSIER_PROJECTION_MASQUEE DOSSIER_BANC --depuis-suivis`, puis le même hôte et les mêmes commandes de comparaison.
