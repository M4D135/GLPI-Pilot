# Analyses et relevés du client Windows

Dans **Collecte et conversations**, terminer une collecte avec une entité et un profil confirmés. Les commandes d’analyse utilisent les lignes relues. Un filtre appliqué à la recherche des conversations ne modifie pas cette population.

- Dans **Effectifs**, relever les identifiants des sites. Les périodes incluent les deux bornes. Un lieu qui correspond exactement à un seul site contribue au calcul pour 100 personnes ou postes. Un dénominateur périmé reste indisponible. Un site valide sans ticket contribue au dénominateur du relevé entier, mais sort du calcul d’une cohorte filtrée sans ticket sur ce site.
- Dans **Requêtes**, enregistrer par exemple `Écrans;active;percent;écran`. Les pourcentages utilisent comme base la cohorte avant filtrage. Les paramètres, les expressions et les regroupements non gérés bloquent l’import. Les packs de requêtes et les effectifs utilisent les propriétés JSON de la référence. Les identifiants de contexte restent propres au client Rust.
- Dans **Tableaux**, activer un tableau et ajouter des indicateurs de cohorte ou de requête. Le journal conserve au plus 20 modifications. Les dispositions natives prennent en charge les indicateurs et les compositions de diapositives. Le rendu graphique complet et les modèles métier C# restent à porter.
- Dans **Historique**, conserver un relevé avant de relancer une collecte comparable. Les 120 relevés au maximum, limités ensemble à 64 Mio, restent en mémoire de session. L’épinglage les protège de l’éviction automatique. Effacer ou quitter la session supprime cet historique. Le CSV contient quatre colonnes. Les transferts exploitent les colonnes d’affectation disponibles. Un ticket absent du relevé suivant garde un statut inconnu hors du relevé.

Les réglages personnels sont protégés par DPAPI et liés à l’installation, au rôle et au contexte vérifié. Chaque import est préparé en mémoire. Après confirmation, un changement du contexte, de la carte ou du document précédent invalide l’opération. Les exports en clair demandent un nouveau nom.

## Reproduire les comparaisons

La sonde utilise le code C# inchangé de la version 6.3.1. Depuis la racine du dépôt, sur un poste de test Windows avec Git, .NET 10 et Rust, utiliser un répertoire temporaire vide. Le projet de test isolé ne contient que la sonde comme point d’entrée. Ne pas copier le programme principal des tests AssistantChecks.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/AnalyticsReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/analytics.json"
if ((Get-FileHash "$dir/analytics.json").Hash -ne (Get-FileHash rust/parity/analytics.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les cinq tests Rust `reference_631_*` comparent les bornes, les ratios, les collisions, les diapositives, les mouvements, les transferts et les octets CSV. Les contrôles Windows supplémentaires couvrent les refus de droits, l’écriture concurrente, la relecture des colonnes et la fenêtre native avec données fictives. Ils ne valident pas une installation réelle.
