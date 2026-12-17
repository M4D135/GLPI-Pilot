# GLPI-Pilot 5.9.11 pour Windows x64

## Mettre à jour la 5.9.10

1. Fermez GLPI-Pilot et conservez une copie de votre dossier 5.9.10.
2. Extrayez le [correctif 5.9.10 vers 5.9.11](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.11/GLPI-Pilot_5.9.10-vers-5.9.11_Windows-x64.zip) à la racine de la copie, à côté de `GLPI-Pilot.exe`. Acceptez le remplacement de l’exécutable et des fichiers de `wad`. Gardez le reste de `wad` et le dossier `models`.
3. Ouvrez l’exécutable de la copie. Pour revenir à la version précédente, fermez la copie puis ouvrez le dossier d’origine.

Pour une première installation ou une version plus ancienne, prenez [le pack complet en trois parties](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.11) et `Assembler.cmd`. Mettez ces quatre fichiers ensemble et lancez le script. Il vérifie l’empreinte du ZIP assemblé. Extrayez ensuite ce ZIP dans un dossier neuf.

## Suivre une réponse sur un portable

Dans le chat technique, ouvrez ou repliez **OpenCode en direct** pendant la demande. Le résumé reste visible. Le volet indique les étapes annoncées, les appels d’outils, le nombre de caractères reçus et le temps processeur du moteur de génération lorsque la mesure est disponible. Plusieurs cœurs peuvent consommer ensemble plusieurs secondes CPU en une seconde réelle. Ce compteur ne prédit pas la durée restante.

La réflexion du modèle local apparaît séparément si le modèle et OpenCode transmettent un flux de réflexion. Elle est provisoire. Le volet ne l’envoie ni à KBZA ni au journal d’essai. La réponse finale et les sources sont affichées séparément.

La durée du calcul local pendant une question ne déclenche plus à elle seule une interruption du rappel KBZA, de la vectorisation BGE, du reclassement ou de la rédaction OpenCode. Cela inclut le chargement à froid. **Arrêter** reste disponible. La fermeture d’un moteur, un changement de droits, une connexion réseau perdue ou des sorties invalides peuvent toujours interrompre une opération. Les limites de contexte et les protections contre les boucles restent actives.

Si la rédaction échoue, les solutions GLPI documentées peuvent encore être consultées après vérification des droits. Vérifiez leur applicabilité avant toute intervention.

## Consulter l’historique

Sur **Accueil**, ouvrez **Total GLPI** puis **Compter dans GLPI** avec une session ouverte. Le compteur concerne les tickets visibles dans les entités autorisées, tous statuts hors corbeille. Le relevé du tableau, les titres indexés, les fiches relues et les solutions ont chacun leur propre périmètre.

Pour une panne, la recherche en direct peut compléter une page tronquée par des recherches ciblées dans les résolus et clos et les actifs. Elle respecte les filtres demandés. Un ticket actif reste une piste. Les nombres de résultats de recherches qui se recoupent ne s’additionnent pas. **Index des titres** et **Préparer les fiches** permettent d’aller plus loin. Une question seule ne télécharge pas l’intégralité du portail.

## Gérer les modèles

Dans **Réglages › Assistant**, si les deux fichiers Qwen4 GSQ-RCO sont dans le même dossier de modèles reconnu, choisissez **Vérifier et utiliser les deux fichiers**. Les deux empreintes SHA-256 sont contrôlées avant le renommage. Depuis un autre dossier, cliquez sur **Importer les deux GGUF…** et sélectionnez ensemble les poids et la table n-gram avec Ctrl. Conservez les fichiers d’origine jusqu’à validation de l’import.

**Tout décharger** interrompt les traitements et libère les moteurs locaux. Les modèles restent sur disque. **Réactiver l’IA** ou une nouvelle demande réveille les traitements. Fermer l’application déclenche aussi l’arrêt.

Le pack complet inclut Qwen3.8-4B distillé, OpenCode, KBZA, BGE et le reclasseur. Pour copier les modèles choisis sur un autre poste, utilisez **Réglages › Assistant › Créer un MasterPack**. Les données de travail et les sessions personnelles restent sur le poste.

Version d’évaluation. La qualification fonctionnelle sous Windows reste à effectuer manuellement.
