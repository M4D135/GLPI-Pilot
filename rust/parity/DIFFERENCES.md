# Diagnostic privé des écarts

Dans **Listes locales et simulations**, ouvrir un fichier dans la liste privée et choisir **Écarts • comparer la liste entière à un CSV**. La comparaison exige deux ensembles identiques de numéros uniques. Elle tient compte des lignes et colonnes déplacées et examine toutes les lignes sur les champs de même nom, même si une recherche réduit l’affichage. Les identifiants sont exclus des champs comparés.

Le bilan comporte les numéros et les champs. Pour consulter les valeurs, indiquer le numéro de l’écart dans **Écarts • voir le bilan ou une cellule**. Le rapport reste en mémoire. Tout changement de liste ou de sélection invalide ce rapport. L’export en clair requiert une confirmation et un nouveau fichier local. Aucune valeur n’est jointe aux journaux, à l’assistant ou à une synchronisation.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/DifferencesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/differences.json"
if ((Get-FileHash "$dir/differences.json").Hash -ne (Get-FileHash rust/parity/differences.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La référence enregistre et relit six écarts, dont des caractères non BMP, un préfixe de 4 095 unités avant une paire de substituts, des contrôles C1 et une cellule absente. La comparaison Rust vérifie le document complet, y compris les codes et les fenêtres, en normalisant uniquement l’instant UTC. La référence vérifie aussi le rejet de quatre fichiers altérés. Le client Rust ne recharge pas les rapports JSON externes. Le plafond de 80 entrées détaillées conserve le nombre total de 83 écarts. La fenêtre vérifie l’annulation de l’écriture sans créer de fichier.

La détection automatique est limitée aux comparaisons exactes des listes locales. Les équivalences sémantiques de dates et de rendu, la collecte navigateur avant et après acquisition et la consultation des rapports archivés par collecte restent à raccorder.
