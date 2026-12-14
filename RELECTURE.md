# Mission 13 — confidentialité de RelaisAnswer.AskAsync

Base relue : 8404b4e179a5ea159b1e4f886d9e13272300a006. Analyse statique, sans exécution .NET.

## CERTAIN — Un fil devenu privé reste réutilisé et renvoyé en mode public

Localisation : src/GlpiPilot/Core/RelaisAnswer.cs:716,726,759,819,863-866 ; src/GlpiPilot/Core/RelaisDocumentRecall.cs:128-132.
Entrée inventée : `publicOnly=true`, politique Utilisateur active, ancien fil du ticket #7301 avec `Subject="Code de maintenance 4826"`, `Cited=[clé du ticket]` ; sa seule solution, auparavant publique, est désormais privée ; aucune fiche intégrée ni autre source.
Relance : « j’ai rien compris » ; sortie du lecteur : `{"genre":"suite","objet":"rien","recherche":"","echec":"non"}`.

1. `CurrentThreadAsync` ne vérifie que les clés `document:` : le fil du ticket reste intact et part dans `UnderstandText` (RelaisAnswer.cs:78 ; RelaisPrompts.cs:227-228).
2. `RelaisReading.From` reconnaît la demande de reformulation et impose lui-même `Search=thread.Subject` (RelaisAnswer.cs:136-140), sans que le modèle doive recopier le code.
3. `RetellAsync` ne retrouve plus de solution publique et retourne `null` (RelaisAnswer.cs:924-933) ; la recherche reprend avec cet ancien sujet.
4. Le retour sans citation expose néanmoins « Code de maintenance 4826 » dans `Steps` et `Thread.Subject` (RelaisAnswer.cs:759,819,863-866), même si `Message` refuse de répondre ; la vérification des sources à la ligne 875 n’est pas atteinte.

Effet : des informations d’un ticket désormais privé ressortent du contrat `publicOnly=true` par l’historique ; `StrictEvidence` ne protège pas ces champs.
Correctif minimal : avant tout prompt, rejeter le fil public si les passages dont il provient ne sont plus vérifiables et autorisés dans l’installation courante ; à défaut de provenance suffisante, mettre le fil à `null`. Vérifier seulement qu’une autre solution du même ticket est publique ne suffit pas.
Portée : défaut de cet appel local ; aucune fuite par le chat Utilisateur en direct n’est établie. Le bridge lui interdit `library.relais.ask` (src/GlpiPilot/Runtime/PilotApplication.OperatorProfile.cs:39-49) et le chemin direct dispose de contrôles distincts.
