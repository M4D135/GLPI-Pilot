# Lire et contrôler les colonnes d’une liste

Dans **Listes locales et simulations**, ouvrir un fichier privé. **Lire une cellule** indique le champ, la valeur d’origine et son interprétation. La commande **Qualité des colonnes** examine la sélection en cours, signale les valeurs non interprétables, les numéros répétés, les dates futures et les incohérences de chronologie. Entrer le numéro de page pour lire la suite des anomalies. Le bilan conserve le total au-delà des 10 000 premiers détails. Le décompte des valeurs distinctes est borné à 5 000 par colonne.

Dans **Colonnes**, lire la présentation puis modifier les propriétés JSON. Les indices du JSON commencent à zéro. Les numéros de l’affichage commencent à un et restent ceux de la table d’origine, même après réorganisation. Le compte Windows protège jusqu’à 24 présentations identifiées par l’empreinte des en-têtes. Une présentation périmée est refusée. Le réglage ne modifie ni les données ni l’export intégral. Une simulation ne peut pas modifier la présentation privée.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/QualityReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/quality.json"
if ((Get-FileHash "$dir/quality.json").Hash -ne (Get-FileHash rust/parity/quality.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les contrôles comparent dix champs, dix anomalies dans l’ordre de la référence, sept interprétations et trois dispositions de colonnes. Ils vérifient également la limite des détails et la protection contre un autre profil ou une modification concurrente.

Le rendu texte adapte la largeur à un nombre de caractères. Les valeurs et en-têtes longs sont abrégés à l’écran. Sans métadonnées d’acquisition, la qualité d’une liste locale utilise l’heure du contrôle en UTC. Les dictionnaires personnalisés, la culture et le fuseau de chaque source, les contrôles de réception en ligne, la grille graphique et la reprise de l’ancien fichier de préférences restent à qualifier.
