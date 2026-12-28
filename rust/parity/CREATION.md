# Créer une demande depuis la fenêtre Windows

Dans **Actions GLPI**, choisir **Créer un ticket**, puis **Ouvrir le formulaire**. Une session technique active est nécessaire. Le titre occupe la première ligne et le reste contient la description. Le refus dans l’aperçu laisse la saisie en place. Vérifier ses demandes avant de confirmer.

Le code Rust vérifie le contexte Windows, le site, la révision, le profil GLPI, l’entité, les valeurs par défaut et la limite de deux minutes. Le journal par installation prend un verrou et inscrit l’intention avant l’envoi. Une proposition est consommée par valeur. Une autre proposition de même révision ne peut plus servir. En cas de doute, contrôler le résultat sur le portail puis utiliser **Journal** depuis le formulaire. L’application ne relance jamais une écriture.

L’adaptateur DOM de WebView2 garde le contrôle CSRF dans le navigateur et n’accepte que la destination exacte du site ouvert. Il ne suit pas les redirections de POST. Un nouvel avis unique et la relecture de la fiche doivent confirmer numéro, titre, description, entité et profil. À défaut le résultat reste incertain, même après un code HTTP favorable.

## Périmètre réellement vérifié

La sonde compile avec le cœur publié 6.3.1 sans charger Playwright. Elle exerce les méthodes originales de validation et de reconnaissance du reçu et le message de résultat incertain. Les 16 entrées de texte couvrent les limites UTF-16, les caractères de contrôle et les retours à la ligne. Les 12 URL incluent des paramètres ajoutés, un chemin différent, des chiffres non ASCII et les limites de longueur.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/CreationReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/creation.json"
if ((Get-FileHash "$dir/creation.json").Hash -ne (Get-FileHash rust/parity/creation.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le contrôle Windows `rust/portal/Check.ps1` avec `-InteractiveDesktop` intercepte toutes les requêtes vers glpi.invalid. Il vérifie annulation, changement de profil, d’entité, de demandeur, de titre et d’urgence, intention concurrente, reçu 201 confirmé, contenu discordant et refus HTTP. Les trois POST de création sont simulés. Les tests de fenêtre sont propres au client Rust.

Le parcours technique reste partiel. Les modèles préremplis, champs inconnus, éditeur riche, textes trop longs pour la boîte de confirmation et mode demandeur restent exclus. La détection des demandes similaires, l’ouverture d’un incident existant, le contrôle d’identité de la conversation et les reçus par redirection ou script restent à intégrer. Aucune parité visuelle ni utilisation en production n’est déduite de ces tests.
