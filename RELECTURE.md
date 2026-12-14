# Relecture u-01 — mission 01

Révision relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`, branche `agent/codex-59-cadrage-qwen4`. Analyse statique ; aucune exécution .NET.
Contexte commun : fil non ouvert, question précédente « Le dossier 4512 sur le clavier a-t-il été traité ? ».
`C` = `RelaisReading.ContinuedTicket` (`src/GlpiPilot/Core/RelaisAnswer.cs:95–96`) : 4512 impose ensuite le dossier via le préfixe explicite (:755, :765) ; null perd cet ancrage.

1. `src/GlpiPilot/Core/RelaisAttribution.cs:137` — « Et l’imprimante du hall, c’est réglé ? » : `foreign={imprimer,hall}`, `StaysOn=false` (imprimante après « l »), mais `Following` reconnaît « et », `Elsewhere=false`, donc `FollowsOn=true` ; le OU de l’appelant donne `C=4512` pour ce nouvel appareil.
   Correctif minimal : rendre obligatoire le contrôle du changement de sujet de `StaysOn`, sans court-circuit par `FollowsOn`.
2. `src/GlpiPilot/Core/RelaisAttribution.cs:91,103–104` — « Le Wi-Fi est-il rétabli ? » : `est-il` est retiré, `retabl∈Settling`, `foreign={wi-fi}` ; `Tokens` produit « wi », « fi », sans correspondance ; `BringsIn=false`, `StaysOn=true`, `FollowsOn=false` ⇒ `C=4512` pour le Wi-Fi.
   Correctif minimal : partager la tokenisation des mots composés entre `RelaisQueryTerms` et `BringsIn`.
3. `src/GlpiPilot/Core/RelaisAttribution.cs:103–105` — « La nouvelle imprimante est-elle installée ? » : « nouvelle » est un stop word, `est-elle` est retiré, `install∈Settling` ; `foreign={imprimer}`. Dans `BringsIn`, imprimante suit « nouvelle », absent d’`Introduces` ; `BringsIn=false`, `StaysOn=true`, `FollowsOn=false` ⇒ `C=4512`.
   Correctif minimal : conserver l’introduction du nom à travers les adjectifs filtrés, notamment « nouvelle ».
4. `src/GlpiPilot/Core/RelaisAttribution.cs:90,97,103–104` — « Peut-on configurer Outlook ? » : `Peut-on` est retiré par `Inverted`, `foreign={configur,outlook}` ; `Asking=false`. « configurer » suit « on », « Outlook » suit « configurer » : aucun introducteur ; `BringsIn=false`, `StaysOn=true`, `FollowsOn=false` ⇒ `C=4512` pour une procédure étrangère.
   Correctif minimal : reconnaître les amorces modales de procédure (« peut-on », « peux-tu ») lorsqu’elles portent sur un objet nouveau.
5. `src/GlpiPilot/Core/RelaisAttribution.cs:119–124,103–104` — « Est-ce qu’il est clos ? » : `est-ce` est retiré ; restent `qu,clos`, puis `foreign={qu}`. `Tokens` donne « est / ce / qu » ; « qu » suit `ce∈Introduces`, donc `BringsIn=true`, `StaysOn=false`, `FollowsOn=false` ⇒ `C=null` pour la clôture du dossier.
   Correctif minimal : filtrer l’élision grammaticale « qu » des termes étrangers, tout en conservant son rôle d’introducteur d’un véritable objet.
6. `src/GlpiPilot/Core/RelaisAttribution.cs:120` — « La personne concernée a-t-elle bien confirmé que tout est revenu à la normale depuis hier matin ? » : après filtrage, `personn,concern,bien,confirm,tout,revenu,normal,hier,matin` sont neuf termes, tous dans `Settling` ; le plafond renvoie `false` avant leur classement. `FollowsOn=false` ⇒ `C=null`, sans sujet nouveau.
   Correctif minimal : accepter `foreign.Count==0` avant d’appliquer le plafond de huit termes.
7. `src/GlpiPilot/Core/RelaisAttribution.cs:97` — « Pourquoi a-t-il été refusé ? » : `pourquoi` et `a-t-il` sont filtrés, restent `ete,refus` ; `ete` est partagé, donc `foreign={refus}`. `Asking` reconnaît « pourquoi » et impose `BringsIn=true` sans examiner l’objet ; `StaysOn=false`, `FollowsOn=false` ⇒ `C=null` pour le motif du refus.
   Correctif minimal : laisser les interrogatives rétrospectives sur « il/elle » passer par l’examen des tokens, au lieu du veto automatique `Asking`.
8. `src/GlpiPilot/Core/RelaisAttribution.cs:72,115,137` — « Et pour la personne concernée, c’est réglé ? » : `Elsewhere` reconnaît immédiatement « et pour » ; les termes ne sont pas examinés, bien que `personn,concern,regl` appartiennent à `Settling`. `StaysOn=false`, `FollowsOn=false` ⇒ `C=null` pour le bénéficiaire du dossier.
   Correctif minimal : subordonner ce veto de préfixe à un sujet réellement étranger ; conserver les veto d’échec et d’autre dossier.
