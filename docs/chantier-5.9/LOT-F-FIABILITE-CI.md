# GLPI-AIPilot 5.9 — lot F : fiabilité de la CI

Cahier pour l'agent qui écrit le code (ChatGPT, depuis GitHub), rédigé le 11 décembre 2026 par Claude Code.
Les règles du dépôt sont celles du lot A (`LOT-A-CATALOGUE.md`, « Règles du dépôt ») : tu ne peux pas compiler ; Claude lance la CI et te rapporte les erreurs.

## Où travailler

- Base : branche `ci/59-fiabilite`. Tes commits : branche `agent/chatgpt-59-fiabilite-ci`, créée depuis elle.
- Livraison : une PR **brouillon** vers `ci/59-fiabilite`. Ne pousse ni sur `main`, ni sur `integration/5.9.0`, ni sur `ci/59-fiabilite`. Ne fusionne rien.

## Le problème

La qualification complète (`windows.yml`) échoue par intermittence sur des runners lents, toujours dans des contrôles qui attendent un délai. Le 10 décembre 2026, une même qualification a demandé trois tentatives sans que le code change. Chaque échec ci-dessous a passé à la tentative suivante.

| Contrôle | Fichier | Ce qui s'est passé | Où le lire |
| --- | --- | --- | --- |
| « Cancelling after the last real ticket read commits a durable report without confirming its bodies » | `tests/RuntimeSessionChecks/CaptureChecks.cs`, `CancelFinal` | `Capture did not reach the exact ticket 41 within 15 seconds. Index requests: 1; detail IDs: .` La première fiche n'a pas été demandée dans les 15 s qui suivent l'index. | run 48640172163, tentative 2, job 149511719603 |
| « Real final GLPI index failure leaves received bodies unconfirmed until a successful explicit retry » | même fichier, `FailedFinal`, ligne 101 | `Library runtime capture assertion failed.` Une assertion d'état, pas un délai dépassé. | run 48640172163, tentative 1, job 149487361967 |
| « A standard installation never receives a removed Admin launcher during update or rollback » | contrôles de mise à jour | `TaskCanceledException` dans `UpdateService.CheckSignatureAsync` (`UpdateService.Signature.cs:56`), pendant l'attente du processus de vérification de signature. | run 48640172163, tentative 1, job 149487361854 |
| Transition avec enregistrement en attente, ouverture de la démonstration | `tests/WebViewChecks/Program.LocalFileTest.cs:608` | `app.demo` réglé en 45 392 ms au lieu d'environ 1 100 ms ; l'étape « Fiches fictives enregistrées » a pris 18,9 s au lieu de 0,7 s. | run 48535192750, tentative 2 |

Déjà fait le 10 décembre (`5c005ae`) : le délai global de `CancelFinal` couvre la somme de ses cinq attentes. L'échec restant vient d'une attente à 15 s.

Les deux premiers contrôles tournent à la fin du job « Windows x64 · interfaces WebView complètes », après toutes les suites WebView, dans la même machine.

## À faire

1. Pour chacun des quatre contrôles, trouver pourquoi il dépend de la vitesse de la machine : lire le contrôle, son montage (`TicketLibraryCaptureBrowserFixture`, `ConfigureFixturePacing`, les délais de 5 s des réglages) et le code qu'il exerce. Dire dans la PR, pour chacun, si la cause est dans le contrôle ou dans l'application.
2. Corriger en attendant l'effet réel plutôt qu'un délai fixe, la règle du dépôt : un contrôle attend l'événement qu'il vérifie, avec une borne large qui ne sert qu'à détecter un vrai blocage.
3. Si une cause est dans l'application (une attente trop courte, une course entre deux opérations), la corriger là et l'expliquer : cela peut aussi arriver sur un vrai poste lent.
4. Chaque délai dépassé doit dire ce qui était attendu, ce qui a été observé et combien de temps chaque étape a pris, pour que le prochain échec se lise sans relancer.

## Ce qu'il ne faut pas faire

- Affaiblir ou retirer une assertion, ou marquer un contrôle comme ignoré.
- Allonger un délai sans dire ce qu'il borne.
- Ajouter des relances automatiques d'un contrôle.
- Toucher aux workflows, à `build.ps1`, à `build-tools/`, au moteur, à KBZA ou au reclasseur.

## Ce que la PR doit dire

- La cause trouvée pour chaque contrôle, avec fichier et ligne, et ce qui reste une hypothèse.
- Les fichiers modifiés et pourquoi.
- Ce qui n'est pas vérifié : tu ne peux ni compiler ni reproduire un runner lent.
