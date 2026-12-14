# Mission 21 — RelaisCudaRuntime

Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

## CERTAIN — Reprise refusée malgré un espace disque suffisant

- Fichier : `src/GlpiPilot/Core/RelaisCudaRuntime.cs:138-140`.
- Entrée : annulation après réception des deux archives ; les `.partial` complets restent (661 607 361 octets), le répertoire provisoire est supprimé ; il reste 1 Gio libre.
- Trajet / effet : `InstallAsync` recompte les archives déjà présentes et exige 1 492 552 750 octets libres ; il refuse avant `DownloadComponentAsync`, alors que l’extraction seule demande 830 945 389 octets et pourrait aboutir.
- Correctif minimal : calculer le besoin supplémentaire en déduisant les octets déjà présents dans les `.partial` admissibles, avec contrôle du chemin et de la taille, puis ajouter l’espace d’extraction.

## CERTAIN — Une réponse HTTP invalide détruit la reprise

- Fichier : `src/GlpiPilot/Core/RelaisModelCatalog.cs:381-384`, appelé par `RelaisCudaRuntime.cs:149` via `DownloadComponentAsync`.
- Entrée : reprise CUDA avec 100 Mio valides dans le `.partial` ; la réponse est `200 OK` avec `Content-Length: 2048`, au lieu de l’archive attendue.
- Trajet / effet : après l’envoi de `Range`, la branche `200 OK` exécute `SetLength(0)` avant de contrôler la taille annoncée ; `InvalidDataException` est ensuite levée, mais les 100 Mio sont perdus et la prochaine tentative repart de zéro.
- Correctif minimal : pour `200 OK`, valider la taille annoncée contre `model.Bytes` avant toute troncature du `.partial`.

Vérification : suivi statique des chemins ; tailles et SHA-256 des deux archives comparés aux métadonnées officielles b13077. Aucun test Windows/CUDA exécuté.
