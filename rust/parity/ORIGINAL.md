# Retrouver GLPI-AIPilot dans le client Rust

Ouvrir `pilot-portal.exe`. Le rendu extrait exclusivement les ressources compilées à partir de `web/`, à l’adresse interne `https://glpi-pilot.local/index.html`. Cette adresse ne demande ni serveur ni modification DNS. Le navigateur qui ouvre GLPI s’exécute dans un autre contrôleur privé, sans canal de messages. Les contenus locaux et distants ne partagent pas de profil.

Les 188 ressources comprennent le HTML de démarrage, les styles, les images de marque, la navigation et les pages. Par rapport à la référence 6.3.1, le dépôt de travail avait déjà sept modules JavaScript modifiés dans l’application, les tickets et l’assistant. Ce lot conserve ces évolutions. Aucun fichier de `web/` ou de `src/GlpiPilot/` ne change. Les contrôles de ressources embarquées et de bureau ne constituent pas une comparaison intégrale des pixels avec la 6.3.1.

## Utilisation

Le démarrage utilise le rôle autorisé par le poste et une session locale sans relevé. La présentation de l’accueil, le choix du thème et le zoom passent par les commandes web d’origine. Les préférences sont protégées par le compte Windows. Le client relit le fichier avant de remplacer la version vérifiée. Le profil demandeur n’obtient ni les paramètres techniques ni le catalogue de sources au démarrage.

L’assistant traite les alertes prioritaires avant de lancer une génération. Une question ordinaire consulte les fiches ou le modèle inclus dans le dossier Relais. Le bouton de nouvelle conversation et le changement de public délimitent le contexte. Un conseil destiné au demandeur tient en une instruction. La limite du moteur local reste de 600 caractères. Le formulaire de demande est un brouillon. Aucune soumission automatique.

La fenêtre accepte la fermeture après l’accusé de réception de la page. Un ralentissement de la sauvegarde ne vaut jamais autorisation de quitter. Une page distante, un cadre ou un hôte ressemblant au domaine local ne peuvent pas émettre de commande métier.

Le menu système de la fenêtre, accessible avec **Alt + Espace**, propose **Outils Rust complémentaires** pour les parcours encore accessibles par les commandes natives. L’argument `--outils` conserve cet accès. Le client refuse les opérations qui n’ont pas encore de gestionnaire dans cette fenêtre. Les panneaux en ligne, les collectes, l’état de déploiement, les historiques et l’ensemble des réglages n’ont pas encore tous été raccordés. Le client embarque toujours les modules JavaScript de l’application.

Dans **Réglages**, ouvrir la [démonstration des tickets et du planning](OVERVIEW.md) pour essayer la liste, la fiche et le journal avec les données fictives. Le menu des outils complémentaires est désactivé pendant cet exercice.

## Reproduire sur Windows x64

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/OriginalReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/original.json"
if ((Get-FileHash "$dir/original.json").Hash -ne (Get-FileHash rust/parity/original.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le programme C# lit les réglages par défaut sans ouvrir un profil. Il vide le chemin d’export et attribue des identifiants stables aux widgets. Le test de préparation Rust utilise ces valeurs initiales et compare douze normalisations du zoom. Cette comparaison ne couvre ni l’enregistrement des paramètres par l’ancien client ni l’intégralité de son démarrage.

```powershell
$client = Join-Path $dir 'Client'
& rust/portal/Package.ps1 -Destination $client
& rust/portal/Check.ps1 -Client "$client/pilot-portal.exe" -Reports "$dir/Fenetre" -Original -InteractiveDesktop
```

Le contrôle crée un dossier neuf, active les commandes de test réservées au paquet isolé et prend des captures du seul rendu WebView2. Avec un pack Relais déjà vérifié dans ce client de test, ajouter `-WithAssistant` et choisir un nouveau dossier de rapports. Les tests sans `-Original` restent consacrés aux outils natifs. Aucune session réelle, installation ou donnée de production n’est nécessaire.

## Réglages et composants

Le panneau d’apparence conserve les réglages de la barre d’outils, le menu et le déplacement vers l’écran choisi. Le diagnostic examine uniquement les fichiers du paquet Windows courant. Le client Rust n’a besoin ni du pilote Playwright ni de Firefox pour ces parcours. Il ne présente donc pas le pilote absent comme une installation requise. L’état d’un marqueur de fichier ne prouve ni son intégrité ni son exécution. Le chemin de configuration du dossier wad est prioritaire. L’empreinte est calculée sur le fichier de ce dossier. La présence d’un document n’autorise pas son installation. Un format reconnu reste en attente. Aucun choix de déploiement n’est enregistré.

Pour comparer les inventaires, utiliser la procédure ci-dessus dans un autre dossier temporaire en remplaçant `OriginalReference` par `PackReference` et `original.json` par `packing.json`. Le profil C# est isolé dans un sous-dossier temporaire. Les tests comparent sept états fictifs, les noms, la disponibilité des trois composants, le chemin du fichier prioritaire, le statut du profil sans déploiement et l’empreinte d’un fichier invalide. Les marqueurs sont inertes. Aucun exécutable de composant n’est lancé.
