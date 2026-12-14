# Mission 24 — expressions régulières Relais — commit 8404b4e (relecture statique)

1. **PROBABLE** — `src/GlpiPilot/Core/RelaisAttribution.cs:40` : coût combinatoire. Entrée : solution du ticket 123 = `"Installation de " + new string('x', 500)` ; question « Quelle opération a été réalisée dans le ticket 123 ? ».
   `Choose:303-311` → `RecordedOperation:173-189` → `DoneAfter` : `(?:[\p{L}\p{N}-]+\s*){1,5}` répartit le même mot entre plusieurs groupes avant d’échouer ; risque de calcul très long, même sous 850 caractères, sans contrôle d’annulation pendant la regex. Coût non mesuré sous .NET.
   Correctif minimal : ajouter `RegexOptions.NonBacktracking` à `DoneAfter`, ou imposer des séparateurs entre les mots.

2. **PROBABLE** — `src/GlpiPilot/Core/RelaisDocumentTextReader.cs:484` : format XLSX coûteux. Entrée : cellule numérique `1`, style personnalisé `numFmtId=164`, `formatCode` contenant 100 000 `[` et aucun `]`.
   `Styles:475-478` conserve l’attribut ; `Xlsx:413` appelle `Number` : `\[[^\]]*\]` peut reparcourir chaque suffixe, puis recommencer pour chaque cellule. Les plafonds ZIP/XML acceptent l’entrée ; les limites de cellule sont postérieures. Import potentiellement bloqué malgré l’annulation ; coût non mesuré sous .NET.
   Correctif minimal : utiliser `RegexOptions.NonBacktracking` pour ce `Regex.Replace` ; borner également la longueur du format si nécessaire.

3. **CERTAIN** — `src/GlpiPilot/Core/RelaisAttribution.cs:40` : opération ignorée avec apostrophe. Entrée : « Installation de l’application terminée. » (même défaut avec `'`) ; question « Quelle opération a été réalisée dans le ticket 123 ? ».
   La normalisation conserve l’apostrophe ; `Action` trouve `installation`, mais le groupe objet de `DoneAfter` ne franchit pas `l’application` et `DoneBefore` est faux. `Choose:303-311` refuse le passage ; « Installation du logiciel terminée. » est accepté.
   Correctif minimal : autoriser `['’]` à l’intérieur des mots de l’objet, avec la correction de coût du point 1.

4. **CERTAIN** — `src/GlpiPilot/Core/RelaisAdministrativeClosure.cs:10,62-63` : clôture administrative mal classée. Entrée : ticket titré « Imprimante bloquée », solution « Le ticket est clos aujourd’hui. » (droite `'` idem), question « Comment corriger l’imprimante ? », base sans clôture apprise.
   `Closed=true`, mais `Token` produit `aujourd` et `hui` alors que le lexique ne contient que `aujourdhui` : `Only=false`. `Evidence:41` et `TicketLibraryRelaisAssistant:401-403` laissent donc cette pure clôture éligible comme preuve de procédure.
   Correctif minimal : canonicaliser `aujourd['’]hui` en `aujourdhui` avant la tokenisation.

5. **CERTAIN** — `src/GlpiPilot/Core/RelaisMessage.cs:114` (idem `TicketLibraryResolutionService.cs:207,236`) : accents décomposés coupés. Entrée : `ge\u0301nial` (« génial », U+0301 séparé), sans modèle ni historique.
   `\p{L}/\p{N}` exclut la marque avant normalisation : tokens `ge`, `nial` ; `Cover` manque `genial`, puis `Read:239` classe `Search`. La forme précomposée produit `Social/thanks` : une politesse déclenche ainsi une recherche.
   Correctif minimal : accepter `\p{M}` dans la continuation des mots des trois tokeniseurs, puis normaliser les captures, en préservant leurs indices.

6. **CERTAIN** — `src/GlpiPilot/Core/RelaisAttribution.cs:93,117-124` : perte du rattachement avec accents décomposés. Après « Quel est le résultat du ticket 123 ? », entrée : `De votre co\u0302te\u0301, c’est réglé ?`.
   `OwnSide` ne retire plus « de votre côté » ; les termes étrangers `votr/co/te` font réussir `BringsIn`, donc `StaysOn=false`. `FollowsOn=false` aussi : `RelaisAnswer:95-96` renvoie `ContinuedTicket=null`, contre `123` pour la même phrase précomposée.
   Correctif minimal : normaliser en NFC avant `OwnSide` et la tokenisation de `StaysOn`, en conservant les accents nécessaires à la distinction `à/a`.
