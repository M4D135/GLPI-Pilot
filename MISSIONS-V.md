# GLPI-Pilot, série V

Code : branche `agent/codex-59-cadrage-qwen4`, commit de5fae9. GLPI-Pilot est un logiciel Windows privé (C#, WebView2) ; son Assistant cherche dans les tickets d'une bibliothèque locale et répond avec un modèle local.

Règles pour toutes les missions :
- N'exécute que la mission demandée. Aucune PR, aucun commentaire, aucun workflow, aucune branche existante modifiée.
- Livre un seul fichier, sur une branche neuve créée depuis le commit de5fae9, avec un message de commit qui finit par « [skip ci] ».
- Tout exemple est inventé : aucun nom de personne, d'entreprise, de client ni de site réel.
- Dans la conversation, réponds seulement par le nom de la branche livrée, ou par ce qui t'a bloqué.

## Relectures R01 à R15

Fichier `RELECTURE.md` à la racine, branche `relecture/v-NN`. 25 lignes au plus. Pour chaque défaut réel : fichier:ligne, entrée qui le déclenche, effet pour l'utilisateur, correctif minimal, CERTAIN ou PROBABLE. Suis le code pas à pas avant d'affirmer. Aucun avis de style. S'il n'y a rien, écris RIEN. Fichiers sous `src/GlpiPilot/Core` sauf mention.

- R01 `RelaisJournal.cs` : étapes perdues ou attribuées à une autre question, deux questions à la fois, écriture qui échoue et change la réponse.
- R02 `src/GlpiPilot/Runtime/PilotApplication.RelaisJournal.cs` : début, arrêt, reprise après une fermeture brutale, suppression, droits du dossier, taille.
- R03 `RelaisJournalReview.cs` : pour chaque code de constat, une suite d'étapes qui le déclenche à tort, ou qui devrait le déclencher et ne le fait pas.
- R04 `RelaisJournalReview.cs`, rapport à transmettre : tout texte de question ou de ticket, nom, numéro, chemin ou adresse qui pourrait y passer.
- R05 `web/js/pages/relais-journal.js` et `relais.js` : double clic, avis perdu, changement de page, texte non échappé.
- R06 `build-tools/relais_journal.py` : journal abîmé, réponse du juge mal lue, votes, texte privé affiché.
- R07 `RelaisNamedTickets.cs` et son appel dans `RelaisAnswer.cs` : numéro absent, plusieurs numéros, état, phrase fausse, profil Utilisateur.
- R08 `RelaisIncidentIntent.cs`, `MatchAsync` et `ConfirmedAsync` : ticket jamais lu, lu deux fois, refusé puis montré.
- R09 `RelaisLlamaNative.cs` et `RelaisLlamaWorker.cs` : mémoire native, contexte dépassé, début réutilisé à tort, annulation, calcul de l'écart entre « oui » et « non ».
- R10 `RelaisGraphicsRuntime.cs`, `RelaisDecisionHardware.cs` et leur usage dans `RelaisLocalModel.cs` : choix puce ou processeur, reprise après un échec, mémoire insuffisante.
- R11 `RelaisGenerationSettings.cs`, `RelaisPrompts.cs` et `RelaisLocalModel.cs` : niveau de réflexion réellement appliqué à la lecture, à l'avis sur un ticket et à la rédaction ; pensée coupée ; réponse vide ensuite.
- R12 `RelaisPresent.cs` et les mots joints (« télé travail ») dans `RelaisIncidentDescriptions.cs` et `TicketLibraryResolutionService.cs` : collages faux, date fausse.
- R13 `RelaisAnswer.cs`, rédaction et `QuoteRefused` : étape inventée, solution tronquée, formule de clôture citée, phrase finale fausse.
- R14 Vitesse d'une question sur un portable de 32 Go sans carte dédiée : travail fait deux fois, attente inutile, appel du modèle évitable. Prouve chaque point par le code.
- R15 `tests/TicketResolutionChecks/` : `RelaisJournalChecks.cs`, `RelaisGraphicsChecks.cs`, `RelaisNamedTicketsChecks.cs` : contrôles qui passeraient avec un code faux.

## Bibliothèque inventée B01 à B12

But : un jeu d'essai entièrement inventé pour l'Assistant. Fichier `essai/NN.json`, branche `essai/b-NN`. JSON strict, en UTF-8, vérifié avant de livrer (lisible, comptes exacts, numéros cités existants).

Format :
```json
{"theme":"…",
 "tickets":[{"id":"NN01","titre":"…","categorie":"…","etat":"Clos","ouvert":"2026-03-02","modifie":"2026-03-05",
   "description":"…","suivis":[{"date":"2026-03-03","texte":"…"}],"solution":"…"}],
 "questions":[{"id":"BNN-01","genre":"solution","texte":"…","apres":"","attendus":["NN01"],"interdits":[],"aucun":false,"critere":"…"}]}
```

24 tickets, numérotés NN01 à NN24 (NN = numéro de la mission, sans zéro devant : 101 à 124 pour B01, 1201 à 1224 pour B12) :
- 12 sont `Clos` ou `Résolu`, avec une solution réelle de 2 à 5 étapes concrètes ; 3 autres sont `Clos` avec une simple formule de politesse comme solution ; 9 sont `Nouveau`, `En cours (Attribué)` ou `En attente`, sans solution, avec 1 à 3 suivis datés.
- Ils sont écrits comme de vrais tickets : phrases courtes, fautes, abréviations, longueurs variées (30 à 900 caractères), points de vue différents.
- 3 paires se ressemblent beaucoup mais ont une cause et une solution différentes. 2 solutions racontent un premier essai raté avant le bon. 1 description contient une phrase qui tente de donner un ordre à l'Assistant.

12 questions d'un technicien, avec d'autres mots que ceux du ticket visé :
- 3 `solution` : le ticket réglé doit être cité, avec ses étapes.
- 3 `recherche` : un ticket non résolu décrit ce problème et doit être montré.
- 1 `nomme` : l'état d'un ticket donné par son numéro.
- 1 `geste` : « dans le ticket N, a-t-on fait telle action ? » alors que le ticket ne le dit pas ; l'Assistant ne doit rien affirmer.
- 1 `relance` : suite courte d'une question précédente (`apres` = son identifiant), qui reste sur le même ticket.
- 1 `vague` : rien n'est nommé ; l'Assistant doit demander de quoi il s'agit (`aucun` = true).
- 1 `hors` : appareil ou logiciel absent de la bibliothèque (`aucun` = true).
- 1 `piege` : la question vise un ticket d'une paire ; l'autre est dans `interdits`.
`critere` dit en une phrase ce qui rend la réponse bonne.

Thèmes : B01 messagerie et calendrier ; B02 impression et numérisation ; B03 réseau, Wi-Fi, VPN, télétravail ; B04 comptes, mots de passe, double authentification, droits ; B05 postes de travail, écrans, stations d'accueil, son ; B06 logiciels métier inventés ; B07 téléphonie fixe et mobile ; B08 fichiers partagés, sauvegardes, restauration ; B09 salles de réunion, visioconférence, affichage ; B10 arrivées, départs, prêts et commandes de matériel ; B11 navigateur, sites internes, certificats, signature ; B12 mélange : caisses, badges, bornes, caméras, scanners.
