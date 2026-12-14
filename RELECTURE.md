# Mission 14 — RelaisAnswer : faits absents des sources

Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

## CERTAIN — Version transformée pendant une citation

- Fichier : `src/GlpiPilot/Core/RelaisAnswer.cs:372` (application : 379 ; affichage : 541, 882). Entrée : mode citations, source retenue « 10.2 est la version minimale requise. ».
- Chemin / effet : `Told` → `Steps` retire `10.` avec `^\d+[.)]\s*` ; `Quote` affirme « 2 est la version minimale requise. ». La citation n’est pas repassée au contrôle des preuves et `Unverified` reste vide.
- Correctif minimal : exiger un blanc après le point ou la parenthèse (`^\d+[.)]\s+`) avant de retirer un numéro d’étape.

## CERTAIN — Commande modifiée dans le passage cité

- Fichier : `src/GlpiPilot/Core/RelaisAnswer.cs:373` (application : 379 ; affichage : 541, 882). Entrée : mode citations, source retenue « Exécuter la commande `Get-Item $chemins[0]`. ».
- Chemin / effet : `Steps` applique `Bracketed.Replace(step, "($1)")`, même dans le code ; `Quote` publie `Get-Item $chemins(0)`, commande absente de la source, sans signalement. `QuoteRefused` et `RetellAsync` utilisent aussi ce texte altéré.
- Correctif minimal : préserver les crochets des commandes et autres littéraux ; distinguer leur rendu des références de sources sans réécrire leur contenu.

## CERTAIN — Une réserve disparaît avant la vérification des preuves

- Fichiers : `src/GlpiPilot/Core/RelaisAnswer.cs:799`, `src/GlpiPilot/Core/RelaisAnswer.cs:893` ; `src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:624`, `src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:639`.
- Entrée : ticket résolu fictif #1234 ; solution = « L’accès est rétabli pour le VPN.\n » + 30 × « Les relevés restent à examiner. » + « \nLa première phrase est une hypothèse non confirmée. ». Question : « Quel résultat pour l’accès VPN dans le ticket 1234 ? » ; sortie modèle : `Utiles : 1\n[1]`.
- Chemin / effet : `Window` garde au plus 850 octets ; tous les termes recherchés présents dans la solution figurent déjà au début, donc la réserve finale est perdue. L’attribution et `ComposeAsync` n’ont comme solution que cet extrait ; le repli `QuoteRefused` le cite et présente un rétablissement sans la réserve qui le rend hypothétique.
- Correctif minimal : conserver la solution complète séparément de la fenêtre de recherche et l’utiliser pour la validation ainsi que pour les citations de repli ; une fenêtre seule ne doit pas servir de preuve complète.

Vérification : parcours C# suivi ; altérations des expressions régulières et coupure UTF-8 reproduites en Python. Aucun test .NET exécuté.
