# Mission 26 — plusieurs sujets, négations, « lequel des deux ? »
Code relu : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Exemples entièrement fictifs.

- **CERTAIN — src/GlpiPilot/Core/RelaisIncidentIntent.cs:102-104 — Second sujet supprimé.**
  Entrée sans historique : « Y a-t-il un ticket sur l’imprimante ? Et sur le scanner ? »
  Trace/effet : `Asked` reconnaît les deux clauses, puis le premier `?` coupe tout le suffixe ; `Build` rend `Text="imprimante"`. L’appel direct à `FindAsync` (TicketLibraryRelaisAssistant.cs:314-316) ne recherche jamais le scanner.
  Correctif minimal : ne supprimer qu’un suffixe intégralement reconnu comme reformulation (« Je cherche le ticket correspondant. ») ; conserver ou traiter séparément toute autre demande.

- **CERTAIN — src/GlpiPilot/Core/RelaisAttribution.cs:64-65,288-290 — Référence niée traitée comme exclusive.**
  Entrée : « Je ne parle pas du ticket 4101. Comment réinitialiser le scanner ? » ; 4101 documente « Redémarrer le routeur. », 4102 « Réinitialiser le scanner depuis son panneau. » ; les deux tickets sont complets, résolus, confirmés et de la même installation.
  Trace/effet avec modèle actif : `ReferencedIds=[4101]` force la recherche (RelaisAnswer.cs:71), puis `Exclusive=true` exclut 4102 ; l’action manque dans 4101, donc `Evidence=[]` et refus « Je ne peux pas confirmer cette action… » (:314-331), malgré la solution disponible.
  Correctif minimal : distinguer références positives et identifiants exclus avant le routage et `Exclusive`, puis retirer les identifiants exclus des candidats.

- **CERTAIN — src/GlpiPilot/Core/RelaisIncidentIntent.cs:301-310,338-353 — Exclusion lexicale inversée.**
  Entrée : « Liste les tickets sur le scanner, pas sur l’imprimante. » ; sans vecteurs ni reclasseur ; deux tickets complets confirmés de la même installation : A « Scanner » / « Le scanner ne démarre plus. », B « Scanner et imprimante » / « Le scanner et l’imprimante ne démarrent plus. »
  Trace/effet : `pas` disparaît des mots vides (TicketLibraryResolutionService.cs:16-17,241) ; `scanner/imprimer` deviennent deux sujets positifs. Les scores couverture/sujets/passage sont A=1/1/1, B=2/2/2 ; `TakeWhile` ne garde que B, précisément le sujet exclu.
  Correctif minimal : extraire la portée de la négation avant suppression des mots vides et filtrer les exclusions avant classement ; sinon demander une clarification.

- **CERTAIN — src/GlpiPilot/Core/RelaisAttribution.cs:54-61,253-274 — Les deux sources disparaissent à la relance.**
  Contexte : deux solutions d’imprimante citées, 7101 « Bourrage papier » / « Retirer le papier coincé puis relancer l’impression. », 7102 « Pilote défaillant » / « Réinstaller le pilote puis relancer l’impression. » ; question précédente portant sur un bourrage. Entrée : « Lequel des deux ? »
  Trace/effet même si le modèle comprend une suite : `ForThread` ne reprend pas le sujet ; les seuls termes sont `lequel/deux`, donc le raccourci `Count<2` échoue et aucun ticket ne partage un terme : `Evidence=Nearby=[]`. En mode citations ou preuve stricte, sans autre source, RelaisAnswer.cs:765-770 écarte les deux tickets et répond sans solution.
  Correctif minimal : reconnaître cette anaphore comparative, reprendre le critère du fil et borner le choix aux deux sources précédemment citées avant le filtre lexical.

Vérification : quatre reproductions C# et quatre témoins sur les méthodes d’origine ; accès au stockage simulé pour le classement lexical. Aucun code applicatif modifié.
