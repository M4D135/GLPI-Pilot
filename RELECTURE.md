# Mission 27 — Confusions de numéros

Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Relecture statique et sondes regex/FTS5 locales ; aucune exécution .NET.
Scénarios fictifs en profil technicien ; tickets complets et confirmés.

- **CERTAIN — Code d’erreur pris pour un ticket** — `src/GlpiPilot/Core/RelaisMessage.cs:255` ; `src/GlpiPilot/Core/RelaisAttribution.cs:16`.
  Entrée : « Y a-t-il un ticket sur l’erreur #404 ? », modèle actif, ticket résolu décrivant cette erreur mais aucun ticket d’ID 404.
  Effet : NamesTicket écarte Query ; ReferencedIds=[404] rend Choose exclusif et impose « Je ne dispose pas de passage vérifié pour le dossier indiqué. » malgré le vrai résultat. Correctif minimal : exclure les #n qualifiés de code/erreur des références, dans les deux détecteurs.

- **CERTAIN — IP, date ou téléphone absorbé par une liste de tickets** — `src/GlpiPilot/Core/RelaisAttribution.cs:16`.
  Entrée : « Dans le ticket 8811, 192.0.2.1 ne répond plus : quelle issue est consignée ? » ; solutions des tickets résolus : 8811 = « Le câble réseau a été remplacé. », 192 = « L’accès a été rétabli. ».
  Effet : ReferencedIds=[8811,192] ; Choose (:302-311) retient l’issue du mauvais ticket 192 et le mode citations l’affiche. Même capture du préfixe pour 14/12/2026 → 14 et 01 00 00 00 00 → 1. Correctif minimal : exclure les plages IP/date/téléphone complètes avant d’étendre une liste d’IDs.

- **CERTAIN — Code 2002 interprété comme année** — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:15,100`.
  Entrée : « Y a-t-il un ticket sur l’erreur 2002 ? », sans modèle, avec pour seul résultat un ticket ouvert sur cette erreur.
  Effet : Period reconnaît 2002, Query=null ; AskAsync bascule sur FindAsync, dont les candidats sont limités aux statuts 5/6 (`TicketLibraryRelaisAssistant.cs:129,330`) : le ticket ouvert disparaît. Correctif minimal : exiger un contexte temporel pour interpréter 20xx comme période.

- **CERTAIN — Octets d’IP perdus dans la recherche d’incidents** — `src/GlpiPilot/Core/TicketLibraryResolutionService.cs:207-210,236-239`.
  Entrée : « Y a-t-il un ticket sur l’adresse IP 10.1.2.3 ? », sans modèle ni reclasseur ; seule fiche : titre et description « Adresse IP 10.9.8.7 ».
  Effet : mots et positions suppriment les octets d’un chiffre ; les deux IP donnent les mêmes clés {adress,ip,10}. MatchWordsAsync retient la mauvaise fiche et FindAsync annonce un résultat. Correctif minimal : conserver l’IP entière et imposer son égalité ; garder seulement les octets ne préserverait pas leur ordre.

- **CERTAIN — Préfixe numérique promu en correspondance précise** — `src/GlpiPilot/Core/RelaisSearch.cs:57-59,78-81`.
  Entrée : « Comment dépanner l’adresse IP 10.1.2.3 ? », mode citations ; seul ticket résolu : « Adresse IP 10.1.2.30 », solution « Réinitialisez le réseau. ».
  Effet : la requête FTS `"10 1 2 3"*` accepte 10.1.2.30 ; Precise protège ce ticket, Beside le rend certain et Quote cite sa solution. Correctif minimal : rechercher les valeurs numériques complètes sans préfixe et vérifier leur égalité avant de les marquer Precise.
