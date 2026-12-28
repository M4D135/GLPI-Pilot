# Réglages du poste et configuration d’équipe

Dans **Sources GLPI**, deux formats répondent à deux usages différents.

- **Consulter le poste** remplit la saisie avec les sources et la planification locales. Conserver la révision, modifier les champs, puis choisir **Préparer une modification**. Le formulaire contient des réglages privés. Il reste sur le poste.
- **Exporter les sources** crée un nouveau JSON lisible par GLPI Pilot 6.3.1. Le format est un correctif de sources du schéma `glpi-pilot.configuration` version 1. Le champ `AppVersion` indique le format cible 6.3.1. Les noms, adresses, identifiants, choix de campagne et limites sont en clair. Les horaires, la source active, les dossiers, les tickets et la session sont exclus.
- **Comparer et fusionner** conserve en priorité les identifiants locaux puis ajoute les nouvelles sources. Les conflits sont listés avec les deux adresses. **Comparer et remplacer** reprend la liste complète du fichier, y compris les choix de campagne. Dans les deux cas, la planification privée reste inchangée et la source active est désélectionnée.
- **Versions précédentes** affiche les trente dernières révisions disponibles, de la plus récente à la plus ancienne. Chaque version locale contient les sources et les horaires chiffrés par DPAPI. Un emplacement supplémentaire permet de préparer une sauvegarde sans écraser une des trente versions encore visibles si l’enregistrement échoue. Pour revenir en arrière, saisir une révision, puis **Préparer une restauration**.

Pour appliquer une modification, se déconnecter avant de préparer l’aperçu. Vérifier la liste proposée et la planification, choisir **Appliquer l’aperçu**, puis confirmer. L’aperçu est utilisable une fois pendant cinq minutes. Le client refuse un changement du fichier, du catalogue, du profil ou du contenu affiché. La restauration crée une nouvelle révision. Aucun partage ni lancement de collecte n’est automatique.

## Qualification

Le programme de référence compile les sources C# épinglées avec la version d’assemblage 6.3.1 pour reproduire son contrôle de compatibilité. Il charge un correctif synthétique de deux sources, compare la fusion et le remplacement en présence d’un doublon, puis mesure la rétention après 34 écritures. Rust compare les identifiants, noms, adresses, plafonds, sélections et l’intervalle local. La seconde invocation C# relit le fichier réellement produit par Rust et vérifie les valeurs après application. Les contrôles de la fenêtre utilisent un catalogue fictif séparé. Ils changent le contenu du fichier après l’aperçu, rejouent un aperçu consommé et restaurent une version précédente.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/TransferReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:Version=6.3.1 -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/transfer.json"
if ((Get-FileHash "$dir/transfer.json").Hash -ne (Get-FileHash rust/parity/transfer.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
$env:GLPI_TRANSFER_TEST_OUT = "$dir/native-configuration.json"
try {
    cargo test --locked --manifest-path rust/portal/Cargo.toml transfer_ -- --include-ignored --nocapture
    if ($LASTEXITCODE) { throw 'Échec du test natif' }
    dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/transfer.json" "$dir/native-configuration.json"
    if ($LASTEXITCODE) { throw 'Échec de la relecture' }
} finally {
    Remove-Item Env:GLPI_TRANSFER_TEST_OUT
}
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Seul le sous-ensemble décrit ici est pris en charge. Un export complet comportant d’autres rubriques est refusé pour éviter toute perte silencieuse. Les navigateurs autres que `msedge`, les modes autres que `pagination`, les URL de recherche, les sélecteurs, les versions hors 6.3.1, les clés en double et les champs inconnus sont refusés. La limite locale est de 4 Mio, 100 sources, 10 000 pages et 100 000 tickets par source. Les sauvegardes historiques C# ne sont jamais ouvertes ni remplacées. Les réglages de thème, d’interprétation et de tableaux de bord n’entrent pas dans ce transfert.
