# Mission 05 — MatchWordsAsync

Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Cas indépendants : bibliothèque technique avec le seul ticket indiqué, complet et confirmé, sans historique, reclasseur ni vecteurs.
Vérification : chemin suivi statiquement et opérations ciblées reproduites en Python/SQLite ; programme C# non exécuté.

- **CERTAIN — Une formule de politesse élimine le bon ticket.** `src/GlpiPilot/Core/RelaisIncidentIntent.cs:222`.
  Entrée : « Y a-t-il un ticket, s’il vous plaît, sur le VPN ? » ; ticket « VPN » / « Le VPN ne répond plus. ».
  Trace : Terms=[plait,vpn], comptes=[0,1], Head=Unknown=plait ; observed={vpn}, Names=false, Admits=false, InPassage=1<4 : aucun résultat, « plait » annoncé absent. Correctif minimal : retirer la formule de politesse avant l’extraction des termes.

- **CERTAIN — Les familles FTS omettent des pluriels que la comparaison reconnaît.** `src/GlpiPilot/Core/TicketLibraryResolutionService.cs:171`.
  Entrée : « Y a-t-il un ticket sur le scanner ? » ; ticket « Périphérique indisponible » / « Les scanners sont bloqués. ».
  Trace : scanner et scanners ont la clé scanner, mais le motif exact scanner/scanneur/numériser/numérisation et la recherche littérale ne trouvent aucun candidat ; scanner est annoncé absent. Correctif minimal : ajouter les pluriels manquants aux familles utilisées par le FTS.

- **CERTAIN — Le pluriel court « clés » ne rejoint pas « clé ».** `src/GlpiPilot/Core/TicketLibraryResolutionService.cs:121`.
  Entrée : « Y a-t-il un ticket sur les clés USB ? » ; ticket « Clé USB défectueuse » / « La clé USB est illisible. ».
  Trace : le retrait de s exige une longueur >4 ; clés→cles, clé→cle ; Head=Unknown=cles, candidat par USB mais observed={usb}, Admits=false et InPassage=1<4 : zéro résultat. Correctif minimal : ajouter une famille fermée clé/clés commune à la canonisation et au FTS.

- **CERTAIN — Un accent combinant détruit le mot dans le passage.** `src/GlpiPilot/Core/TicketLibraryResolutionService.cs:207`.
  Entrée : « Y a-t-il un ticket sur l’écran noir ? » ; ticket « Défaut vidéo » / `L’e\u0301cran est noir.` (\u0301 désigne ici le caractère U+0301 réel).
  Trace : FTS trouve écran, mais Positions découpe e + cran avant Normalize ; observed={noir}, subjects={écran}, named=0 : rejet dans MatchWordsAsync:329. Correctif minimal : inclure les marques Unicode dans les tokens de Positions et Words avant normalisation, en conservant les indices du texte original.

- **CERTAIN — Le sigle pointé disparaît avant toute recherche.** `src/GlpiPilot/Core/TicketLibraryResolutionService.cs:239`.
  Entrée : « Y a-t-il un ticket sur le V.P.N. ? » ; ticket « VPN » / « Le VPN ne répond plus. ».
  Trace : v.p.n devient trois tokens d’une lettre, tous supprimés ; Terms vide, MatchWordsAsync:302 retourne null et FindAsync demande une précision. Même avec vecteurs/reclasseur, MatchAsync:252 sort avant leur appel. Correctif minimal : compacter les sigles pointés avant l’extraction des termes.
