# Mission 15 — citations de tickets
Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Exemples inventés ; tickets résolus aux sources à jour ; profil technique.

## 1. CERTAIN — deux solutions opposées fusionnées
- Code : `src/GlpiPilot/Core/RelaisSearch.cs:174–178` ; `src/GlpiPilot/Core/RelaisAnswer.cs:912–914`.
- Entrée : #15001 et #15002, titre « Imprimante E742 », description « L’imprimante affiche E742. », solutions « Il faut redémarrer l’imprimante réseau. » / « Il ne faut pas redémarrer l’imprimante réseau. » ; question « Comment corriger E742 sur l’imprimante ? », lecture `recherche`, `Quotes=true`.
- Trace : `RelaisContentWords` retire `ne/pas` (`TicketLibraryResolutionService.cs:17,195,241`) ; les clés sont identiques, donc `CasesAsync` met l’autre ticket dans `Also`. E742 rend les deux tickets précis ; `Choose` et `CitationCases` les conservent.
- Effet : `Quote` reproduit seulement la solution du premier ticket, mais `Cards` crédite les deux sous la même référence ; le ticket contradictoire paraît corroborer la procédure. La revérification valide chaque extrait séparément et laisse passer ce mélange.
- Correctif minimal : grouper par égalité du texte intégral de `Best.Parts`, avec normalisation des seuls espaces, sans retirer négations, chiffres, répétitions ni ordre.

## 2. CERTAIN — une référence dans le titre mène à un autre ticket
- Code : `src/GlpiPilot/Core/RelaisAnswer.cs:893` ; `src/GlpiPilot/Core/RelaisPrompts.cs:210–214` ; `web/js/pages/relais.js:342–348`.
- Entrée : « Compare les solutions des tickets #8101 et #8102. », `Quotes=true`, sources retenues dans cet ordre : #8101 « Imprimante [2] bloquée », solution « Le câble réseau a été remplacé. » ; #8102 « Imprimante réseau indisponible », solution « Le pilote a été réinstallé. ».
- Trace / effet : `Told → TicketTold → StepByStep` conserve le titre et produit « Le ticket résolu « Imprimante [2] bloquée » dit [1] : ». `answerBlocks` transforme le [2] du titre de #8101 en renvoi vers la carte de #8102, même en mode strict, sans rédaction du modèle.
- Correctif minimal : neutraliser les [n] des libellés de sources avant `StepByStep`, comme `RelaisAnswerText.Steps` le fait déjà pour les solutions ([n] → (n)).
