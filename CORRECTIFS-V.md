# GLPI-Pilot, correctifs de la série V

Base de chaque lot : commit de5fae9 (branche `agent/codex-59-cadrage-qwen4`). Les défauts sont décrits dans `RELECTURE.md` des branches `relecture/v-NN` ; « 07.2 » veut dire branche v-07, deuxième défaut dans l'ordre du fichier.

Règles pour chaque lot LN :
- N'exécute que le lot demandé. Branche neuve `correctif/v-N` depuis de5fae9. Aucune autre branche touchée, pas de PR, pas de commentaire, aucun workflow.
- Messages de commit en français, un sujet par commit, terminés par « [skip ci] ».
- Modifie seulement les fichiers du lot. S'il en faut un autre, n'y touche pas et dis-le.
- Relis chaque défaut dans le code avant de corriger. S'il ne se reproduit pas, laisse le code tel quel et dis-le.
- Corrige la cause par une règle générale, jamais par une liste des phrases d'exemple. Le plus petit changement qui suffit, aucune dépendance nouvelle, aucun remaniement, aucun fichier reformaté.
- Commentaires du code en anglais, courts, dans le style du fichier. Textes affichés en français.
- Pour chaque défaut, un contrôle qui échoue avant et réussit après, plus un cas voisin qui ne doit pas changer. Aucun contrôle existant supprimé, affaibli ou changé de sens.
- Si le SDK .NET 10 est disponible, lance `dotnet run -c Release --project tests/TicketResolutionChecks`. Sinon, écris que rien n'a été exécuté et relis deux fois la syntaxe.
- Exemples inventés : aucun nom de personne, de site ou de client.
- Réponse en 12 lignes au plus : défauts corrigés, non reproduits, laissés, résultat des contrôles.

Fichiers sous `src/GlpiPilot/Core` sauf mention ; contrôles sous `tests/TicketResolutionChecks`.

## L1 — Étapes citées telles qu'elles sont écrites
Fichiers : `RelaisAnswer.cs`, seulement `RelaisAnswerText.Steps` avec les expressions qu'il est seul à utiliser, `RelaisThread.Repeats` et `Told(Piece …)` ; contrôles dans `RelaisAnswerChecks.cs`.
Défauts : 13.1, 13.2, 13.3, 13.4, 13.6.
Décisions : une étape citée garde tous les caractères de la source, sauf le marqueur de liste. Un nombre suivi de « . » ou « ) » n'est un marqueur qu'en début de ligne, ou dans une ligne dont les marqueurs se suivent 1, 2, 3 depuis 1 ; « Choisir le bac 2. Relancer l'impression. » donne « Choisir le bac 2. » et « Relancer l'impression. ». Toute ligne non vide est gardée, même courte. La limite passe de 1 600 à 4 000 caractères ; au-delà, coupe à la fin d'une étape entière et ajoute la ligne « La suite se lit dans la source. ». Pour 13.4, retire seulement les dernières phrases que `RelaisAdministrativeClosure.Only` reconnaît, et seulement s'il reste une étape. Pour 13.6, « la piste reste la même » exige les mêmes mots dans le même ordre.

## L2 — Ticket nommé par son numéro
Fichiers : `RelaisNamedTickets.cs` ; `RelaisAnswer.cs`, seulement le bloc qui calcule `unread` et ce qu'il faut pour répondre à une question d'état avant la rédaction ; `RelaisAttribution.cs`, seulement la phrase de la ligne 399 et sa condition ; contrôles dans `RelaisNamedTicketsChecks.cs`.
Défauts : 07.1 à 07.7, 15.8 à 15.11.
Décisions : une question qui demande seulement l'état de tickets nommés (`AsksState`, un numéro au moins, aucune procédure demandée) se répond avec le relevé de la bibliothèque, sans appeler le modèle pour rédiger, que le ticket ait une solution ou non ; la carte de la solution reste montrée. Un numéro absent est toujours dit, même si un autre numéro a sa solution citée. Dix numéros au plus ; au-delà, dis combien n'ont pas été vérifiés. « n'est pas résolu » est réservé aux codes 1 à 4 dont le libellé n'est ni Résolu ni Clos. Si aucun numéro demandé n'existe, seule la phrase d'absence reste. En profil Utilisateur, rien ne dit si un ticket privé existe, ni ce qu'il contient. Un suivi n'est montré que si le détail du ticket est à jour (`TicketLibraryRules.IsContentConfirmed`).

## L3 — Journal d'essai, enregistrement
Fichiers : `RelaisJournal.cs`, `src/GlpiPilot/Runtime/PilotApplication.RelaisJournal.cs` ; `RelaisAnswer.cs`, seulement `Remembered` et les appels à `RelaisJournal.Judged` ; contrôles dans `RelaisJournalChecks.cs`, sauf la méthode `Reviews`.
Défauts : 01.1, 02.1, 02.2, 02.3, 02.5, 02.6, 02.7, 02.8, 15.1, 15.2, 15.3. Ne traite pas 01.2 ni 02.4.
Décisions : tenir le journal ne change, ne retarde et n'interrompt jamais une réponse. Toute erreur d'écriture termine l'essai et se voit dans la page. Le début précis écrit dans la ligne « debut » ordonne les essais. La suppression n'efface que les fichiers que l'application a écrits, puis le dossier s'il est vide. Contrat avec la page : la vue de l'essai porte `id` (nom du dossier) ; chaque réponse enregistrée porte `journal` (numéro) et `essai` (id), les préparations d'action comprises ; `relais.journal.mark` refuse un `essai` fourni qui n'est pas celui en cours avec « Cette réponse appartient à un essai terminé. ».

## L4 — Journal d'essai, relecture et rapport
Fichiers : `RelaisJournalReview.cs` ; contrôles dans la méthode `Reviews` de `RelaisJournalChecks.cs`.
Défauts : 03.1 à 03.18, 04.1, 04.2, 04.3, 15.4. Ne traite pas 04.4 : les textes ne sortent que sur demande explicite.
Décisions : un avis sans « oui » ni « non » n'est ni un refus ni un accord. Une question arrêtée n'a pas à montrer de ticket. Dans le rapport à transmettre, aucune chaîne du journal ne sort telle quelle : liste fermée, format strict (date, version, empreinte) ou alias, sinon « autre ». Les codes et les libellés existants ne changent pas.

## L5 — Journal d'essai, page de l'Assistant
Fichiers : `web/js/pages/relais-journal.js`, `web/js/pages/relais.js`, `web/css/assistant.css` ; contrôles dans les fichiers de `tests/TerrainWebChecks` ou le contrôle d'interface qui couvre déjà ce bloc.
Défauts : 05.1 à 05.7.
Décisions : même contrat que le lot L3 ; `mark` envoie `essai`. À l'arrêt de l'essai, les formulaires d'avis restent lisibles mais désactivés, avec « Essai terminé ». Un avis modifié après enregistrement affiche « Modifié, à noter de nouveau ». Les envois d'une même réponse se suivent, jamais en parallèle. Un double clic sur « Envoyer » n'arrête pas la question.

## L6 — Juge local du journal
Fichiers : `build-tools/relais_journal.py` ; contrôles dans `tests/ReleasePackChecks/test_relais_journal.py`.
Défauts : 06.1 à 06.10.
Décisions : Python 3.10 sans dépendance. Une ligne abîmée est comptée et ignorée, jamais fatale. Un vote compte seulement s'il contient les cinq points, chacun avec un booléen. Égalité des votes : « indéterminé », compté à part. Lance les contrôles.

## L7 — Moteur et matériel
Fichiers : `RelaisLlamaNative.cs`, `RelaisLlamaWorker.cs`, `RelaisLocalModel.cs`, `RelaisGraphicsRuntime.cs`, `RelaisDecisionHardware.cs`, `RelaisGenerationOutput.cs` ; contrôles dans `RelaisGraphicsChecks.cs` et `RelaisLlamaChecks.cs`.
Défauts : 09.1, 09.2, 09.4, 09.5, 10.1 à 10.5, 11.2, 11.3, 15.5, 15.6, 15.7. Ne traite pas 09.3 ni 11.1.
Décisions : un manque de mémoire passager ne retire jamais un modèle pour toute la session ; réessaie une fois sur le processeur, puis au plus une fois toutes les dix minutes. Pour 11.2 et 11.3, si la réflexion a été coupée et que le texte restant est vide ou sans en-tête valide, une seule nouvelle rédaction sans réflexion. La réponse d'un moteur sain ne change pas d'un caractère.

## L8 — Mots joints et dates
Fichiers : `RelaisPresent.cs`, `RelaisIncidentDescriptions.cs`, `TicketLibraryResolutionService.cs` pour les mots joints seulement ; contrôles dans `RelaisPresentChecks.cs`.
Défauts : 12.1 à 12.4.
Décisions : deux mots ne sont joints que si le mot écrit d'un bloc existe tel quel dans le texte du ticket. La date d'un relevé se dit « relevé du … », jamais comme la date du ticket.

## L9 — Temps perdu
Fichiers : `RelaisSearch.cs`, `RelaisDocumentRecall.cs`, `TicketLibraryRelaisAssistant.cs` ; contrôles dans `RelaisSearchChecks.cs` et `RelaisDocumentAnswerChecks.cs`.
Défauts : 14.4, 14.5, 14.6. Les trois premiers sont traités ailleurs.
Décisions : même réponse, même ordre, mêmes sources, seulement moins de lectures ; le contrôle compte les lectures avant et après.
