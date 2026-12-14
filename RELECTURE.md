# Mission 16 — réponses vides ou interrompues

Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Cas ci-dessous en profil technique, avec `StrictEvidence=true`.

## 1. CERTAIN — une génération vide fait disparaître une fiche trouvée

Localisation : `src/GlpiPilot/Core/RelaisAnswer.cs:520–526`, `:806–809`, `:862–866`.
Entrée : aucun ticket ; fiche « Faire une capture d’écran » = « Appuyez sur Windows + Maj + S. » ; question « Comment faire une capture d’écran ? » ; lecture initiale correcte, puis sortie du rédacteur `""` ou `"Utiles :"`.
Parcours : la fiche est certaine et montrée par `ShowEarly` ; `ComposeAsync` renvoie texte vide et aucune citation ; le repli de 806 exige des tickets, et `QuoteRefused` exige une citation.
Effet : la fiche disparaît de la réponse finale, remplacée par « Je n’ai trouvé ni ticket résolu ni fiche sur ce sujet… », sans nouvelle tentative.
Correctif minimal : distinguer sortie absente/en-tête inachevé de `Utiles : aucun` et lever `InvalidDataException` ; le repli existant de `TicketLibraryRelaisAssistant.cs:321–330` restitue la fiche via `:385–388`.

## 2. CERTAIN — une réponse coupée perd silencieusement la deuxième source

Localisation : `src/GlpiPilot/Core/RelaisAnswer.cs:511–523` ; `src/GlpiPilot/Core/RelaisLocalModel.cs:387–394` ; `src/GlpiPilot/Core/RelaisLlamaNative.cs:288`, `:539–555`.
Entrée : « Compare les solutions des tickets #7101 et #7102 » ; originaux « Le câble a été remplacé. » et « Le port a été réactivé. » ; sortie interrompue au quota/contexte : `Utiles : 1, 2\nLe câble a été remplacé. [1]\nLe port a été`.
Parcours : le moteur renvoie `ok` malgré l’arrêt ; le writer ne transmet que le texte ; `Cite` trouve seulement [1], puis `MatchingReferences` ne garde que ce premier passage complet ; `QuoteRefused` recite uniquement celui-ci.
Effet : la deuxième source, explicitement sélectionnée et commencée, disparaît du texte et des cartes ; aucune indication ne signale la coupure. Si l’arrêt survient juste après [1], le premier passage est même accepté directement comme réponse terminée.
Correctif minimal : transmettre le motif d’arrêt tokens/contexte au rédacteur ; sur coupure, reprendre la génération ou citer les originaux des sources explicitement sélectionnées et vérifiées, en signalant une éventuelle réponse incomplète.

Vérification : 7 scénarios C# exécutés sur les méthodes extraites à l’identique, avec sorties du modèle simulées et cas témoins complets ; parcours final de `AskAsync` et arrêt natif vérifiés par lecture, sans exécuter de modèle réel.
