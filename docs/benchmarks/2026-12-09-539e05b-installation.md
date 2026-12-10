# GLPI Pilot 5.8.0 — remise des packs et installation manuelle

Les deux ZIP originaux de la tentative `48408502609/1` ont été téléchargés et vérifiés intégralement, avec leurs deux parcours natifs à **94/94** et un reçu final valide. Ils restent conservés dans un **brouillon de release non publié**, accessible avec les droits GitHub appropriés. Le workflow reste désactivé ; le dépôt temporaire est repassé en privé, avec confirmation par l’API GitHub le 10 décembre 2026 à **7 h 01 min 58 s à Paris (06:01:58 UTC)**.

## Choisir et vérifier le ZIP

**PROD** embarque WebView2. **PROD-LIGHT** utilise le moteur déjà installé sur le poste, ou le composant fixe déjà installé pour GLPI-AIPilot. Les poids des modèles de chat se téléchargent séparément.

| ZIP original | Octets | SHA-256 recalculé | Fichiers du manifeste vérifiés |
| --- | ---: | --- | ---: |
| [GLPI-Pilot_5.8.0_PROD_Windows-x64.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/GLPI-Pilot_5.8.0_PROD_Windows-x64.zip) | 2 006 548 651 | `36b88d40eea2689d5ebdfaa94b2192f86157a77755ca3580c01ed52d64f6e753` | 8207 |
| [GLPI-Pilot_5.8.0_PROD-LIGHT_Windows-x64.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/GLPI-Pilot_5.8.0_PROD-LIGHT_Windows-x64.zip) | 1 551 787 636 | `26f7e76efe4230a66cd4bcda36369f548dd55b6588b23120dbb2b200fb4ab7d7` | 7881 |

Vérifier le SHA-256 du fichier téléchargé avant extraction, par exemple dans PowerShell avec `Get-FileHash -Algorithm SHA256 -LiteralPath 'C:\chemin\GLPI-Pilot_5.8.0_PROD_Windows-x64.zip'`, puis comparer la valeur entière à la table. Le nom du fichier et le chemin doivent correspondre à l’édition réellement téléchargée.

Les archives `glpi-58-qualified-…` du brouillon contiennent des preuves et métadonnées ; utiliser les ZIP `GLPI-Pilot_5.8.0_…_Windows-x64.zip` pour l’installation. Le [rapport de qualification](2026-12-09-539e05b-qualification-status.md) détaille les résultats et les limites.

## Remplacer manuellement une installation 5.6.1 ou 5.7

Cette procédure s’applique au pack complet qualifié de la table ci-dessus, une fois téléchargé et vérifié. Les lecteurs de mise à jour 5.6.1 et 5.7 limitent le ZIP à 768 Mio et son contenu décompressé à 2 Gio ; ils ne peuvent pas recevoir le pack complet prévu. Le détail des limites et des tailles est dans [l’audit de distribution](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/RELEASE-5.8-PUBLICATION-AUDIT.md).

**Sous le même compte Windows, un nouveau dossier d’application réutilise le profil `%LOCALAPPDATA%\GLPI-Pilot`.** Son identité ne dépend pas du chemin de l’exécutable : ce déplacement ne crée donc pas un profil d’essai isolé. Les sessions GLPI restent séparées par navigateur et adresse d’installation ; leurs droits doivent toujours être valides.

1. **Fermer GLPI-AIPilot et ses fenêtres GLPI.** Conserver l’ancien dossier du programme intact. Avant tout lancement de la 5.8, faire une copie privée de tout `%LOCALAPPDATA%\GLPI-Pilot` et du dossier local de bibliothèque si vous l’avez placé ailleurs. La sauvegarde automatique de démarrage ne couvre que certaines préférences, pas toutes les bases, conversations et sessions.
2. **Vérifier le SHA-256 fourni, puis extraire entièrement le nouveau ZIP dans un dossier vide**, avec `GLPI-Pilot.exe` et son dossier `wad` côte à côte. Conserver ensemble les fichiers de ce nouveau pack. PROD fournit WebView2 ; PROD-LIGHT utilise le moteur déjà installé sur le poste, ou son composant fixe déjà installé pour GLPI-AIPilot.
3. **Conserver votre éventuelle configuration de déploiement personnalisée.** Copier uniquement votre ancien `wad\GLPI-Pilot.deployment.json` dans le nouveau `wad`. S’il est absent de l’ancien `wad` mais présent à côté de l’ancien EXE, copier cette version dans le nouveau `wad` : cet emplacement est prioritaire. Sans configuration personnalisée, garder celle du nouveau pack. Les réglages du profil existant sont conservés ; une configuration proposée peut être examinée avant son application.
4. **Lancer le nouvel EXE avec le même compte Windows.** Vérifier « Version installée : 5.8.0 », l’adresse GLPI, l’identité choisie, la bibliothèque et le modèle sélectionné. Corriger ensuite le raccourci pour viser ce nouvel EXE. Garder l’ancien dossier et la sauvegarde jusqu’à validation ; fermer une version avant d’ouvrir l’autre.

Voici les emplacements à conserver. Les chemins de la colonne de droite sont relatifs à `%LOCALAPPDATA%\GLPI-Pilot`, sauf indication contraire.

| Contenu | Emplacement |
| --- | --- |
| Réglages, identité et contextes des chats | `settings.json`, `operator-profile.json`, `assistant-chat-contexts.json` ; les autres préférences restent dans ce même profil. |
| Bibliothèque de tickets et index | Par défaut `Library\glpi-pilot-library.db` ; l’emplacement réellement choisi est enregistré dans `library.local.json`. Sauvegarder tout le dossier concerné, y compris les fichiers associés à la base. |
| Documents importés, passages et vecteurs | `Documents\documents.sqlite` et ses éventuels fichiers associés. |
| Souvenirs explicites ; conversations et apprentissage KBZA en 5.8 | `memoire.sqlite` ; dossier `kbza`. L’environnement d’exécution privé est préparé dans `kbza-runtime`. |
| Modèles téléchargés ou importés par l’Assistant | `Relais\models` ; choix actif dans `Relais\selected-model.txt`. |
| Sessions de navigation et interface | Dossiers `Browser` et `WebView2`. |

Les exports sont par défaut dans **Documents\GLPI-Pilot\Exports**, ou dans le dossier choisi dans les réglages. Conserver aussi les fichiers de travail situés hors du profil. Des poids présents seulement dans l’ancien **dossier du programme** `wad\relais\models` ne sont pas retrouvés dans le nouveau : réimporter leur ZIP de modèle d’origine avec **Importer le pack LLM…**, puis **Vérifier / réparer**. Les poids déjà dans `Relais\models` restent accessibles au même compte.

KBZA prépare son propre environnement depuis le composant livré. **Ne copier aucune mémoire, aucun journal ou dossier personnel KBZA provenant d’un autre outil ou d’un autre compte.** Les échanges anciens qui n’avaient pas été enregistrés ne peuvent pas être recréés par cette installation.

**Retour arrière :** fermer la 5.8, conserver à part une copie du profil devenu courant, puis restaurer la sauvegarde prise avant son premier lancement, ainsi que la bibliothèque locale externe si elle a changé. Relancer l’EXE de l’ancien dossier. Le seul retour à l’ancien EXE ne rétablit pas les données partagées modifiées entre-temps ; une restauration locale n’annule pas non plus une action déjà effectuée dans GLPI ou une base d’équipe.

Chemins vérifiés dans [AppPaths](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/src/GlpiPilot/Core/AppPaths.cs), [les emplacements des modèles](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/src/GlpiPilot/Core/RelaisModelInventory.cs), [le raccordement KBZA](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/src/GlpiPilot/Runtime/PilotApplication.RelaisKbza.cs) et [la configuration de déploiement](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/src/GlpiPilot/Core/DeploymentConfiguration.Initializer.cs).


Instructions de migration issues de [RELEASE-5.8.0 au candidat 539e05b](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/RELEASE-5.8.0.md). Les étapes de sauvegarde, de déploiement, de conservation des données et de retour arrière sont reprises sans changement ; seul le statut de disponibilité du pack et les liens ont été actualisés.
