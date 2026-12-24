# GLPI-Pilot 6.1.0 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 6.0.0, préversion comprise, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v6.1.0/GLPI-Pilot_5.9.11-vers-6.1.0_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés, les réglages et l’historique restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste. Une ancienne note `wad/docs/RELEASE-*.md` peut rester dans la copie ; c’est normal, le correctif ne supprime pas les fichiers.

C’est la dernière mise à jour à faire à la main : ensuite, l’application installe elle-même le correctif que vous lui donnez.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v6.1.0).

Vous venez d’une version 5.9 ? L’Assistant et le moteur de mémoire ont changé depuis : lisez aussi [les notes de la 6.0.0](RELEASE-6.0.0.md).

## Installer les prochaines versions depuis l’application

1. Téléchargez le correctif de la nouvelle version, nommé `GLPI-Pilot_5.9.11-vers-<version>_Windows-x64.zip`. Relevez son empreinte SHA-256 dans le fichier `SHA256SUMS.txt` de la même publication.
2. Avec le profil Technicien ou Administrateur, ouvrez **Réglages › Mises à jour et journal › Mettre à jour**. Choisissez ce ZIP, collez l’empreinte et lancez la vérification. Le profil Utilisateur n’a pas cette page.
3. Lisez le bilan, puis confirmez. L’application se ferme quelques minutes, sans fenêtre à l’écran, puis la nouvelle version s’ouvre toute seule. Ne la relancez pas entre-temps.

Prévoyez 9 Gio libres ; le bilan donne la place exacte. L’ancien programme est sauvegardé avant le remplacement. Il revient si la nouvelle version n’ouvre pas sa fenêtre. Si Windows bloque aussi ce retour, la sauvegarde reste dans `%LOCALAPPDATA%\GLPI-Pilot\Updates`. Le dossier `models`, les réglages et l’historique ne sont pas touchés. Un fichier que vous avez ajouté dans `wad` n’est pas repris, sauf `GLPI-Pilot.deployment.json` : copiez-le ailleurs s’il vous sert.

Le correctif est refusé, sans rien changer, si un fichier qu’il doit reprendre du programme installé a été modifié ou supprimé, ou si le dossier installé n’est pas le pack public complet. Le message donne la raison et dit quoi faire.

Un dossier réseau partagé peut aussi distribuer le correctif à plusieurs postes. L’application ne contacte aucun site de publication : c’est vous qui téléchargez le fichier.

## Une seule sauvegarde gardée

Après une mise à jour réussie depuis l’application, seule la dernière sauvegarde reste sur le poste. Les plus anciennes, de 3,4 à 4,7 Gio chacune, sont effacées. Le retour arrière ne remonte donc que d’une version, et il remet le programme, pas les données. La sauvegarde d’une mise à jour interrompue, elle, est toujours gardée. Ce ménage commence à la mise à jour qui suivra la 6.1.

## L’Assistant

- Vous écrivez qu’un geste n’a rien donné : l’Assistant ne vous le repropose plus en citant un ticket qui n’en parle pas. Si la même phrase contient un autre geste, prouvé par le ticket, celui-là reste.
- Un cas résolu qui correspond nettement à la panne passe avant la fiche générale sur le sujet.

## Ce qui est essayé, et ce qui ne l’est pas

La mise à jour depuis l’application est essayée sur des machines Windows de GitHub, avec un vrai pack public. Elle ne l’est pas encore sur un poste de travail. Les packs d’entreprise ne sont essayés qu’avec des archives fictives.

Les limites données dans les [notes de la 6.0.0](RELEASE-6.0.0.md) restent valables : la vitesse et la qualité de l’Assistant sur un portable réel, une carte NVIDIA et votre propre GLPI ne sont pas encore mesurées.
