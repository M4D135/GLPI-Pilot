# Relectures de la PR 21

Code à relire : branche `agent/codex-59-cadrage-qwen4`, commit 8404b4e. Lecture seule.

Règles pour chaque mission NN :
- Ne modifie aucune branche existante. Pas de PR, pas de commentaire, aucun workflow lancé.
- Livre un seul fichier `RELECTURE.md` à la racine, sur une branche neuve `relecture/u-NN` créée depuis ce commit, avec le message « relecture u-NN [skip ci] ».
- 25 lignes au plus. Pour chaque défaut réel : fichier:ligne, entrée qui le déclenche, effet, correctif minimal, et CERTAIN ou PROBABLE.
- Suis le code pas à pas avant d'affirmer. Aucun avis de style. S'il n'y a rien, écris RIEN.
- Les exemples sont inventés : aucun nom de personne, de site ou de client.

Missions (fichiers sous `src/GlpiPilot/Core` sauf mention) :
- 01 RelaisAttribution : relances courantes qui sortent à tort du ticket, autres sujets qui y restent à tort.
- 02 RelaisIncidentIntent.Query : façons courantes de demander si un ticket existe, non reconnues.
- 03 RelaisIncidentIntent.Query : questions de procédure prises à tort pour une recherche de ticket.
- 04 RelaisIncidentIntent.MatchAsync et RelaisThresholds : seuils, ordre, doublons, scores incomplets.
- 05 RelaisIncidentIntent.MatchWordsAsync : mots vides, pluriels, accents, sigles, fautes de frappe.
- 06 Recherche de tickets : statut demandé (ouvert, résolu, clos) et période, filtrage oublié ou inversé.
- 07 Message affiché avec les cartes : cas où il contredit le nombre ou le contenu des tickets montrés.
- 08 TicketLibraryRelaisVectors : toutes les requêtes qui lisent la table, avec `published` à 0, 1 ou 2.
- 09 RelaisVectorIndex : reprise après interruption, boucle sans fin, travail jamais terminé.
- 10 Index des descriptions : ticket modifié, supprimé ou changé d'installation, vecteur périmé.
- 11 Coût sur 50 000 tickets : temps et mémoire de la recherche par le sens.
- 12 Confidentialité : le profil Utilisateur ne voit jamais un ticket interne, en partant de TicketLibraryRelaisAssistant.AskAsync.
- 13 Confidentialité : même question en partant de RelaisAnswer.AskAsync, historique de conversation compris.
- 14 RelaisAnswer : réponse qui affirme un fait absent des sources.
- 15 RelaisAnswer : réponse qui cite le mauvais ticket ou mélange deux tickets.
- 16 RelaisAnswer : réponse vide, tronquée ou arrêtée par la limite de tokens.
- 17 RelaisPrompts : consignes ambiguës ou contradictoires pour un petit modèle de 4 à 9 milliards de paramètres.
- 18 Texte d'un ticket qui contient des instructions : peut-il détourner la réponse ?
- 19 RelaisLocalModel : annulation, délais, processus du moteur laissé en vie.
- 20 Reclasseur et modèle chargés ensemble sur un PC de 16 Go sans carte graphique.
- 21 RelaisCudaRuntime : téléchargement, empreintes, reprise, repli sans CUDA.
- 22 Accès concurrents : deux questions à la fois, index en construction, fermeture de l'application.
- 23 RelaisIncidentDescriptions : texte vide, très long, HTML, citations de courriels.
- 24 Expressions régulières des fichiers Relais : coût excessif sur un texte long, accents, apostrophes droites et courbes.
- 25 SQL des fichiers Relais : paramètres, transactions, verrous, base absente ou ancienne version.
- 26 Questions à plusieurs sujets, négations, et « lequel des deux ? ».
- 27 Numéros : ticket, téléphone, date, code erreur ou adresse IP confondus.
- 28 `src/GlpiPilot/Runtime/PilotApplication.RelaisWritten.cs` : erreurs avalées, état incohérent côté interface.
- 29 `tests/TicketResolutionChecks/RelaisAttributionChecks.cs` et `RelaisIncidentIntentChecks.cs` : contrôles qui passeraient avec un code faux.
- 30 `tests/TicketResolutionChecks/RelaisAnswerChecks.cs` et `RelaisCudaChecks.cs` : même question.
