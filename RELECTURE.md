# Mission 25 — SQL des fichiers Relais
Commit relu : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

Précondition des deux défauts : deux sessions Windows simultanées du même compte partagent `memoire.sqlite`. Le mutex est limité à la session (`src/GlpiPilot/Core/SingleInstanceCoordinator.cs:25`), tandis que les données sont communes au compte (`src/GlpiPilot/Core/AppPaths.cs:29`). Un double lancement dans une seule session est bloqué.

## 1. CERTAIN — l’aperçu peut autoriser un effacement plus large que celui montré
Fichier : `src/GlpiPilot/Core/RelaisMemoryStore.cs:134-135`.
Entrée : la session A demande « Tout effacer » ; B enregistre S2 entre la lecture de S1 par `Open(c)` et la lecture de révision par `Stamp(c,null)`.
Trace : sans transaction de lecture, l’aperçu contient S1 seul mais porte la révision incluant S2 ; la comparaison de `ForgetAsync` ligne 157 réussit, puis le DELETE global ligne 162 efface S1 et S2.
Effet : un souvenir absent de l’aperçu est supprimé après confirmation de cet aperçu.
Correctif minimal : lire les souvenirs et leur révision dans une même transaction différée, avec `Open(c,tx)` et `Stamp(c,tx)` ; appliquer aussi ce principe aux lectures de `ForgetPreviewAsync` lignes 113-124.

## 2. CERTAIN — la suppression du fichier peut détruire une écriture validée après la purge
Fichier : `src/GlpiPilot/Core/RelaisMemoryStore.cs:189-190`, suppression effective lignes 481-484.
Entrée : A confirme « Tout effacer » ; B termine l’enregistrement de S2 après la fermeture du `Run` de purge et avant l’appel final à `EraseAsync`.
Trace : le DELETE et le VACUUM sont terminés, la connexion est fermée et le verrou d’instance libéré ; B insère et valide S2, puis ferme sa connexion ; A appelle `EraseAsync(ct)` sans condition `still` et écrase/supprime le fichier.
Effet : S2 disparaît malgré le succès de son enregistrement ; `FileShare.None` ne protège pas les écritures déjà terminées.
Correctif minimal : conserver la base déjà purgée en retirant cet `EraseAsync` final ; si sa suppression physique est impérative, tenir un verrou commun à toutes les instances sur toutes les opérations de mémoire jusqu’à la fin de l’effacement.

Vérification : requêtes extraites du code exécutées sur SQLite temporaire ; cas 1, 1 souvenir montré et 2 supprimés ; cas 2, 1 nouveau souvenir validé puis fichier supprimé. La transaction de lecture proposée fait rejeter l’ancien aperçu après une nouvelle écriture. Application .NET non exécutée.
