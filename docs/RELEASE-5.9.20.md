# GLPI-Pilot 5.9.20 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 5.9.19, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.20/GLPI-Pilot_5.9.11-vers-5.9.20_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.20).

## Comprendre ce que l’Assistant a consulté

Le total GLPI compte les tickets visibles dans les entités autorisées, tous statuts confondus. Le tableau conserve la recherche affichée, qui peut être limitée aux tickets actifs. Dans **Accueil › Historique de l’Assistant**, les titres enregistrés, les fiches à jour et les passages indexés mesurent trois étapes distinctes. Si le nombre de fiches à jour est nul, la collecte des titres ne permet pas encore une recherche locale complète sur les suivis et les solutions.

Pendant une demande en direct, ouvrez le détail **GLPI** pour distinguer les correspondances d’un filtre des fiches effectivement relues. Plusieurs filtres peuvent retrouver le même ticket. La mention **Recherche partielle** indique que d’autres tickets peuvent correspondre.

## Demander une solution

Décrivez le symptôme. Pour une connexion impossible, la recherche privilégie les précédents décrivant un échec de connexion. Une coupure après connexion et une demande de création d’accès correspondent à d’autres situations.

Le modèle reçoit le texte des fiches générales retenues et les passages associés aux repères fournis. Lorsque les lectures ne permettent pas de choisir une procédure, il peut demander une précision sans citer de source. Une formule de politesse ou une courte phrase d’incertitude avant la question est admise. Une intervention attribuée à tort à l’assistant ou une référence absente des lectures peut donner lieu à une correction dans la même session OpenCode.

Si la rédaction reste invalide, les profils techniques peuvent ouvrir **Lire l’extrait** sur les pistes disponibles après vérification des droits. Ces extraits peuvent contenir des données personnelles. **Relancer la recherche et la rédaction** démarre une nouvelle recherche.

Les contrôles sur des tickets fictifs ne mesurent ni la couverture réelle de votre cache ni la durée d’une demande sur votre poste.
