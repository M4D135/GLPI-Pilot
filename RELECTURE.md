# R13 — Rédaction et reprise après refus
En mode strict, avec une source certaine, « Utiles : 1 » suivi de « [1] » seul perd sa ligne de citation (RelaisAnswer.cs:338-342). Le refus conserve le numéro (585), puis QuoteRefused reprend les étapes de Told (925-926, 1039, 629-630, 607).

- **CERTAIN — RelaisAnswer.cs:395,419** — « Choisir le bac 2. Relancer l’impression. » est découpé avant et après « 2. », puis ce fragment disparaît. Avec « 30. », le numéro devient une étape distincte. Ne reconnaître un numéro de liste qu’en début de ligne ou dans une énumération attestée.

- **CERTAIN — RelaisAnswer.cs:419** — « Saisir le code suivant », « 07 », « Valider. » sur trois lignes. Le filtre de longueur supprime le code, la réponse demande de valider sans fournir la valeur. Conserver toute ligne non vide après retrait des marqueurs de liste.

- **CERTAIN — RelaisAnswer.cs:714-719,410-420** — Pour un extrait de 1 700 caractères dont la dernière ligne « Ne confirmer qu’après sauvegarde. » commence après le caractère 1 600, le modèle demande l’original, mais la citation se termine par des points de suspension sans la condition. Découper l’extrait entier ou renvoyer au texte intégral sans présenter le début comme procédure.

- **CERTAIN — RelaisAnswer.cs:883-884,1039,607** — « Rebrancher le câble. Nous clôturons votre ticket. » passe le filtre global car une action est présente. La clôture devient l’étape 2 et la réponse demande à quelle étape on bloque. Pour une procédure, écarter les phrases finales reconnues comme purement administratives avant numérotation.

- **CERTAIN — RelaisAnswer.cs:578-585,629** — Question sans numéro, trois pièces utiles, sortie « Utiles : 1, 2, 3 » puis « [1] [2] [3] » seuls sur une ligne. Uniform retire la ligne, aucun paragraphe ne correspond et Take(2) exclut la troisième pièce de la réponse et des cartes. Conserver toute la sélection explicite valide lors d’une demande d’originaux.

- **CERTAIN — RelaisAnswer.cs:40-43,356-359,595** — Relance avec une copie validée « Désactiver le module de synchronisation puis activer le module de sauvegarde. [1] » après « Activer le module de synchronisation puis désactiver le module de sauvegarde. ». Les ensembles de mots sont identiques. La réponse annonce « la piste reste la même » alors que les actions sont inversées. Réserver cette affirmation à une égalité du texte normalisé conservant l’ordre.
