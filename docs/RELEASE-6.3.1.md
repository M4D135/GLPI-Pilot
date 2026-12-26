# GLPI-Pilot 6.3.1 pour Windows x64

Cette version corrige un défaut de la 6.3.0. Tout le reste est décrit dans les [notes de la 6.3.0](RELEASE-6.3.0.md).

## Mettre à jour

**Vous avez la 6.1.0, la 6.2.0 ou la 6.3.0.** L’application installe elle-même la 6.3.1. Téléchargez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v6.3.1/GLPI-Pilot_5.9.11-vers-6.3.1_Windows-x64.zip) sans l’extraire. Avec le profil Technicien ou Administrateur, ouvrez **Réglages › Mises à jour et journal › Mettre à jour**. Choisissez ce ZIP, collez son empreinte SHA-256, qui se trouve dans le fichier `SHA256SUMS.txt` de la même publication, puis lisez le bilan et confirmez. Prévoyez 9 Gio libres. L’application se ferme pendant quelques minutes, puis la nouvelle version s’ouvre toute seule. [Tout le détail](RELEASE-6.1.0.md#installer-les-prochaines-versions-depuis-lapplication).

**Vous avez une version 5.9.11 à 6.0.0.** Fermez GLPI-Pilot et copiez son dossier. Extrayez le même correctif dans cette copie, à côté de GLPI-Pilot.exe, acceptez le remplacement des fichiers, puis lancez GLPI-Pilot.exe depuis la copie. Les modèles déjà installés, les réglages et l’historique restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v6.3.1).

## Corrigé : une alerte de sécurité pouvait manquer après une première installation

L’Assistant compare votre message à 213 fiches d’aide. Jusqu’ici, chaque ordinateur devait d’abord lire ces fiches lui-même : deux à trois minutes sur une machine d’essai, sans question en cours. Pendant ce temps, un danger raconté avec des mots inhabituels pouvait passer pour un problème ordinaire. « J’ai envoyé les identifiants du serveur de fichiers à la personne qui se présentait comme l’hébergeur », posé comme première question, ne donnait aucune alerte.

Les fiches arrivent maintenant déjà lues avec l’application :

- l’alerte vient dès la première question ;
- l’Assistant retrouve aussi une fiche d’après le sens de votre message dès la première question, et plus seulement d’après ses mots ;
- après l’installation, l’ordinateur prépare tout de suite vos tickets résolus.

Si l’Assistant sert déjà depuis un moment sur votre ordinateur, ses fiches y sont lues : cette mise à jour n’est pas urgente.

## Ce qui est essayé, et ce qui ne l’est pas

- Essayé avec les vrais modèles, sur une installation neuve. À la première question, le message cité plus haut ne donne aucune alerte avec la 6.3.0, et il la donne avec cette version. Les autres messages de cet essai, dangereux ou ordinaires, donnent le même résultat qu’avec des fiches lues sur l’ordinateur.
- Deux machines ont lu les fiches séparément et ont produit exactement le même fichier.
- Beaucoup de dangers racontés à demi-mot échappent encore à l’Assistant : l’absence d’alerte ne prouve pas qu’il n’y a rien.
- Rien de cette version n’a encore tourné sur un poste de travail, ni sur votre GLPI. Les limites données dans les [notes de la 6.0.0](RELEASE-6.0.0.md) restent valables.
