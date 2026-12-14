# Correctifs de la PR 21

Base de chaque correctif : commit 8404b4e (branche `agent/codex-59-cadrage-qwen4`).
Les défauts sont décrits dans le fichier `RELECTURE.md` des branches `relecture/u-NN` ; « 05.2 » veut dire branche u-05, deuxième défaut.

Règles pour chaque lot CN :
- Crée une branche neuve `correctif/cN` depuis 8404b4e. Ne touche à aucune autre branche. Pas de PR, pas de commentaire, aucun workflow lancé.
- Chaque message de commit est en français et finit par « [skip ci] ». Un sujet par commit.
- Modifie seulement les fichiers du lot. Si un correctif exige un autre fichier, n'y touche pas et dis-le dans ton compte rendu.
- Relis chaque défaut dans le code avant de corriger. S'il ne se reproduit pas, laisse le code tel quel et dis-le.
- Corrige la cause par une règle générale, jamais par une liste des phrases d'exemple. Le plus petit changement qui suffit. Aucune nouvelle dépendance.
- Commentaires du code en anglais, courts, dans le style du fichier. Textes affichés en français.
- Ajoute pour chaque défaut un contrôle qui échoue avant et réussit après, plus un cas voisin qui ne doit pas changer. Aucun contrôle existant n'est supprimé, affaibli ou changé de sens.
- Si le SDK .NET 10 est disponible ou installable dans ton environnement, lance `dotnet run -c Release --project tests/TicketResolutionChecks`. Sinon, écris clairement que rien n'a été exécuté.
- Exemples inventés : aucun nom de personne, de site ou de client.
- Compte rendu en 15 lignes au plus, dans ta réponse seulement : défauts corrigés, non reproduits, laissés, et résultat des contrôles.

Fichiers sous `src/GlpiPilot/Core` sauf mention ; contrôles sous `tests/TicketResolutionChecks`.

## C0 — Relances rattachées au ticket précédent
Fichiers : `RelaisAttribution.cs`, seulement `StaysOn`, `BringsIn`, `FollowsOn`, `Elsewhere`, `Following` et les expressions qu'ils sont seuls à utiliser ; les lignes de leur appel dans `RelaisAnswer.cs` ; contrôles dans `RelaisAttributionChecks.cs`.
Défauts : 01.1 à 01.8, 24.6.
Décisions : la règle générale ne change pas. Après une question sur un ticket nommé, la suivante reste sur ce ticket par défaut, et le quitte seulement si elle apporte un autre objet. « Pourquoi a-t-il été refusé ? » reste ; « Comment installer le pilote ? » quitte. Ajoute pour chaque règle deux phrases inventées, une qui reste et une qui quitte.

## C1 — Lecture de la question
Fichiers : `RelaisIncidentIntent.cs`, seulement ce qui précède `FindAsync` (expressions, `Query`, `Read`, `Asks`, `Build`) ; contrôles dans `RelaisIncidentIntentChecks.cs`.
Défauts : 02.1 à 02.5, 03.1 à 03.3, 05.1, 06.1 à 06.4, 26.1, 27.3.
Décisions : une période n'est un filtre que si elle porte sur le ticket (« créés ce matin ») ; dans la description d'une panne (« ce matin, l'imprimante est bloquée ») elle n'en est pas un. Une période que le parcours ne sait pas appliquer suit le même chemin que les autres filtres non pris en charge. Une année 20xx n'est une période qu'avec un contexte de temps. Pour 26.1, deux sujets distincts dans la même demande : rends la main (`null`) au lieu d'oublier le second.

## C2 — Recherche des incidents
Fichiers : `RelaisIncidentIntent.cs`, seulement à partir de `FindAsync` ; `RelaisIncidentDescriptions.cs` ; contrôles dans `RelaisIncidentIntentChecks.cs`.
Défauts : 04, 23.1, 23.3, 23.4, 23.5. Ne traite pas 23.2 : dans un ticket créé par courriel, le message transféré est souvent la vraie demande.
Décisions : pour 04, deux descriptions sont les mêmes si leur texte est égal aux espaces et à la casse près ; l'avance se mesure sur la première description différente. Pour 23.5, le passage donné au reclasseur ne change que si l'extrait retenu tombe au-delà de ce qu'il lit aujourd'hui ; dans tous les autres cas il reste identique à l'octet près, car les seuils ont été réglés dessus.

## C3 — Mots, numéros et doublons
Fichiers : `TicketLibraryResolutionService.cs`, `RelaisSearch.cs`, `RelaisMessage.cs`, `RelaisAdministrativeClosure.cs` ; contrôles dans `RelaisSearchChecks.cs`, `RelaisQualityChecks.cs` ou `RelaisAdministrativeClosureChecks.cs`.
Défauts : 05.2 à 05.5, 15.1, 24.4, 24.5, 27.1 pour `RelaisMessage.cs` seulement, 27.4, 27.5.
Décisions : une adresse IPv4 reste un seul mot, comparé en entier, dans la question comme dans le texte. Une valeur numérique ne se cherche jamais par préfixe. Deux solutions ne sont fusionnées que si leur texte complet est égal aux espaces et à la casse près. Les positions rendues restent celles du texte d'origine.

## C4 — Réponse et citations
Fichiers : `RelaisAnswer.cs` ; contrôles dans `RelaisAnswerChecks.cs`.
Défauts : 13, 14.1, 14.2, 15.2, 16.1, 16.2, 30.1, 30.2.
Décisions : une citation reproduit la source au caractère près, sauf les renvois [n] hors commandes. Pour 13, en mode public, un fil dont les sources ne sont plus toutes publiques et vérifiables est abandonné avant tout appel au modèle. Pour 16.2, reste dans ce fichier : si l'en-tête a choisi plusieurs sources et que le texte n'en rend qu'une partie, cite toutes les sources choisies.

## C5 — Références aux tickets et opérations notées
Fichiers : `RelaisAttribution.cs` ; contrôles dans `RelaisAttributionChecks.cs`.
Défauts : 24.1, 24.3, 26.2, 26.4, 27.1 pour ce fichier, 27.2, 29.1, 29.2, 29.3.
Interdit : `StaysOn`, `BringsIn`, `FollowsOn`, `Elsewhere`, `Following` et les expressions qu'ils sont seuls à utiliser. Un autre agent y travaille.
Décisions : pour 26.4, la question se limite aux tickets cités juste avant, et seulement s'ils sont au moins deux.

## C6 — Index des descriptions et reclasseur
Fichiers : `RelaisVectorIndex.cs`, `TicketLibraryRelaisVectors.cs`, `TicketLibraryRelaisAssistant.cs` pour `RelaisStamp` seulement, `RelaisLlamaNative.cs` et `RelaisLocalModel.cs` pour 20.1 seulement ; contrôles dans `RelaisVectorChecks.cs` et `RelaisLlamaChecks.cs`.
Défauts : 09, 11.1, 11.2, 20.1.
Décisions : l'index SQL s'ajoute aussi sur une base existante, sans la reconstruire. Pour 20.1, un échec passager peut être retenté, mais pas à chaque question : au plus une fois après chaque déchargement.

## C7 — Interface des réponses
Fichiers : `src/GlpiPilot/Runtime/PilotApplication.RelaisWritten.cs`, `src/GlpiPilot/Runtime/PilotApplication.RelaisAgent.cs`, `RelaisAgentHarness.cs`, `RelaisAgentProtocol.cs` ; contrôles dans `RelaisAgentHarnessChecks.cs`, `RelaisTicketRoutingChecks.cs` ou `tests/RuntimeSessionChecks`.
Défauts : 06.5, 18.1, 28.1, 28.2, 28.3.
Décisions : pour 18.1, dès qu'un ticket a été lu dans le tour, `clarify` ne peut plus afficher un texte libre du modèle ; la question de précision vient de l'application. Pour 28.1, une action (« ferme ce ticket ») ne vise jamais un autre ticket que celui de la dernière réponse ; en cas de doute, l'application demande le numéro.
