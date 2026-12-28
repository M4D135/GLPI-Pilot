# Veille de Relais et interface d’origine

Le [client Windows](ORIGINAL.md) présente la page Assistant du projet. Dans son menu, la mise en veille arrête la préparation des fichiers et la génération, attend leur fin et invalide la réponse. Le moteur CPU du client est un processus de courte durée. Sa fin libère ses ressources. Les fiches locales restent consultables. La reprise explicite ou la prochaine question crée une nouvelle période. Une préparation à l’entrée sur la page ne réveille pas un moteur en veille.

La vérification lit les exécutables et les poids dans le cache du système sans inférence. Les contrôles d’intégrité sont rejoués sur les fichiers ouverts pour chaque génération. Le serveur résident, les vecteurs en arrière-plan, les index du poste, les services externes et la reprise OpenCode de la référence ne sont pas inclus. Pour les outils complémentaires, un traitement de fichiers, de guides ou de synchronisation en attente doit se terminer avant une mise en veille. La simulation refuse le déchargement.

## Comparaison des transitions

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/PowerReference/Probe.cs "$dir/tests/AssistantChecks/"
Copy-Item "$dir/src/GlpiPilot/Runtime/PilotApplication.RelaisSleep.cs" "$dir/tests/AssistantChecks/ExtractSleep.cs"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/power.json"
if ((Get-FileHash "$dir/power.json").Hash -ne (Get-FileHash rust/parity/power.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde compile le fichier de veille C# épinglé sans le modifier. Les dépendances du poste sont substituées dans la sonde, les services réels ne sont jamais lancés. Les 21 transitions couvrent l’état initial, les refus et les annulations, deux mises en veille, le verrouillage, le statut, la préparation, la reprise et les cinq demandes explicites recensées dans le client. Les deux commandes de veille et de reprise sont exécutées par leurs gestionnaires. Pour les autres commandes, seul le prédicat de réveil de la référence est évalué. Le comparatif porte sur le résultat, l’état de veille et les anciennes et nouvelles périodes, sans conclure que les moteurs résidents sont équivalents.
