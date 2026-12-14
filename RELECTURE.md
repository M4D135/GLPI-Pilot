# R11 — Réflexion et rédaction
Chemins relatifs à `src/GlpiPilot/Core`. Les sorties ci-dessous sont simulées.

## CERTAIN — L’avis en mode automatique dépend du moteur
RelaisGenerationSettings.cs:67-73, RelaisLocalModel.cs:367-371,419
Entrée — Qwen4 en auto ou low, avis SameProblem sur un ticket ambigu, moteur résident indisponible.
Le premier avis est direct. Le processus court renvoie toujours une préférence nulle. Le test ligne 370 rend donc cet avis sans jamais réexaminer le doute, même si les deux réponses sont équiprobables.
Effet — Un ticket pertinent refusé au premier avis perd la seconde chance annoncée pour les cas incertains.
Correctif — Si la préférence manque en mode adaptatif, refaire l’avis avec l’effort prévu ou fournir l’écart depuis le processus court.

## CERTAIN — Une réflexion interrompue peut effacer la réponse
RelaisLocalModel.cs:403-408,680, RelaisGenerationOutput.cs:19-23, RelaisAnswer.cs:651-654
Entrée — Talk en high, moteur résident, ThoughtCut vrai et sortie finale `suite du raisonnement</think>`.
Visible efface le préfixe. Written rend une chaîne vide. Le drapeau de coupure sert aux mesures et aucune nouvelle rédaction ne suit.
Effet — L’utilisateur reçoit une salutation de secours à la place de la réponse.
Correctif — Si la pensée a été coupée et le résultat nettoyé est vide, refaire une seule rédaction directe sans réflexion.

## PROBABLE — Une fermeture tardive change les sources retenues
RelaisPrompts.cs:224-225, RelaisLocalModel.cs:327,406-408, RelaisAnswer.cs:280,564-568
Entrée — Deux pièces, réflexion coupée, sortie `Utiles : 1\nsuite de la pensée</think>Redémarrez le terminal.` admise par la grammaire.
Le nettoyage supprime aussi la sélection. Le texte restant passe le contrôle ligne 565 et Split retient les deux pièces. La seconde peut apparaître comme source sans avoir été choisie.
Correctif — Exiger un en-tête valide après nettoyage pour Answer et relancer une fois en mode direct s’il manque après coupure.
