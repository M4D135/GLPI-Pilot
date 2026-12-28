# Navigateur et sélection de campagne

Dans le volet de collecte, **masquer** ou **afficher** agit sur le contrôleur WebView2 courant. La session privée reste ouverte. Le client relit la visibilité effective. Le volet cartographique masque toujours le navigateur.

1. Lire une liste de tickets, puis consulter la page active. Cette commande montre le type, la racine du site et la révision. Elle oublie toute sélection précédente. Les paramètres de recherche privés restent absents du résumé.
2. Inspecter le dernier tableau lu. Le lecteur accepte une seule table avec une colonne d’identifiants reconnue. Recopier la paire `révision;1` affichée dans la sélection.
3. Sélectionner le tableau inspecté puis demander sa relecture en indiquant la même paire. Le lecteur refuse de reprendre une sélection après un changement de page, une nouvelle lecture ou une actualisation de la page active. Une relecture ne soumet aucun formulaire.

Le volet **Sources GLPI** propose aussi d’enregistrer les profils retenus pour une campagne. Saisir `révision;id1,id2` ou `révision;` pour tout désélectionner puis vérifier la liste avant de confirmer. L’ordre est celui du catalogue. Les profils antérieurs sans ce champ sont inclus par défaut. La sélection seule n’ouvre aucune connexion.

## Vérification

Sous Windows, le parcours de simulation masque et affiche la fenêtre, vérifie le refus avant inspection et après invalidation, puis relit la liste de deux tickets et contrôle l’absence de POST. Le test Rust compare quatre ensembles de profils fictifs à la copie normalisée du logiciel 6.3.1 et à l’ordre des sources dans ses alertes. Il couvre aussi les doublons, les identifiants absents, la resélection et les révisions périmées. La sonde de référence utilise les classes de réglages et de suivi de collecte. Elle n’exécute pas la fenêtre Playwright ni le gestionnaire complet.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/NavigationReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/navigation.json"
if ((Get-FileHash "$dir/navigation.json").Hash -ne (Get-FileHash rust/parity/navigation.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

La liste des pages couvre le seul navigateur intégré. Le choix reste temporaire. Les onglets multiples, la sélection visuelle parmi plusieurs tableaux, la mémorisation des sélecteurs, la préparation et la restauration des colonnes, l’enrichissement géographique et l’archivage du relevé manuel restent à porter. Le relevé paginé séparé conserve ses propres limites. L’exécution des campagnes est distincte de la sélection de leurs sources.
