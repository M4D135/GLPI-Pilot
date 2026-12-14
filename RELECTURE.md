# Mission 02 — RelaisIncidentIntent.Query

Base : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Sans contexte préalable, ces entrées renvoient `null` et manquent le routage direct vers `FindAsync` (`src/GlpiPilot/Core/TicketLibraryRelaisAssistant.cs:314-319`).

1. CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:27` — Inversions courantes absentes.
Entrées : « Avons-nous déjà un ticket sur la panne de messagerie ? » ; « A-t-on déjà un ticket sur la panne de messagerie ? ».
Trace/effet : gardes l.86 fausses ; `Narrated` et `Listing` échouent ; ni `Exists`, ni `Opened`, ni `Reported` ne reconnaît ces débuts ; retour `null` l.97.
Correctif minimal : ajouter `avons[- ]nous` et `a[- ]t[- ]on` aux alternatives de `Exists`.

2. CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:29` — Inversion plurielle mal formée.
Entrée : « Des tickets ont-ils été ouverts pour les coupures réseau ? ».
Trace/effet : gardes fausses, `Narrated`/`Listing` échouent ; `Opened` consomme « des tickets ont » puis exige un espace ou `-t-ils`, pas `-ils` ; `Asked` échoue, retour `null` l.97.
Correctif minimal : distinguer `a-t-il/elle` de `ont-ils/elles` dans `Opened` et dans le même suffixe de `Reported` l.30.

3. CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:93-97,120` — Courtoisie nettoyée puis ignorée.
Entrées : « Rebonjour, y a-t-il un ticket sur l’imprimante qui bourre ? » ; « On a un ticket sur l’imprimante qui bourre ? Merci. ».
Trace/effet : `Read.Query` retire la courtoisie, mais seul `Listing` l’utilise ; `Asked(whole)` échoue sur « rebonjour » ; dans le second cas il réussit, puis `Asks` refuse `Statement=true` et la fin « Merci. » ; retour `null` l.97.
Correctif minimal : utiliser la requête nettoyée pour `Narrated`, `Asked` et `Asks`, en conservant `question` pour `Build`.

4. CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:36` — Description courte exclue.
Entrée : « VPN HS : y a-t-il un ticket ? ». Trace/effet : `Narrated` exige au moins 8 caractères avant la ponctuation, contre 7 avec l’espace ; `Listing`/`Asked` échouent sur « vpn hs » ; retour `null` l.97.
Correctif minimal : autoriser les descriptions courtes contenant un terme de sujet reconnu (ici `vpn`), au lieu de les rejeter par longueur.

5. CERTAIN — `src/GlpiPilot/Core/RelaisIncidentIntent.cs:43,120` — Message d’erreur cité pris pour une demande de procédure.
Entrée : « Y a-t-il un ticket pour le message « Impossible de réparer le disque » ? ». Trace/effet : `Asked` réussit, mais `Procedure` trouve « reparer » dans la citation et `Asks` échoue ; retour `null` l.97. Correctif minimal : masquer le message d’erreur cité pour le seul contrôle `Procedure`, garder ce contrôle hors citation et conserver le sujet original pour la recherche.
