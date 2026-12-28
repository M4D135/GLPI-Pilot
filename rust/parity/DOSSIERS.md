# Espace personnel de la fenêtre Windows

**Dossiers locaux** propose une vue des onglets ouverts, du dossier actif, des épingles, des rappels et de la file. Les onglets sont des références locales. L’ouverture et la fermeture ne provoquent aucune requête GLPI. Le plus ancien des douze onglets quitte la vue à l’ouverture du treizième. Les notes et les brouillons restent conservés. Une fermeture du dossier actif sélectionne le dernier onglet restant.

La file accepte jusqu’à 500 numéros distincts ou répétés de la collecte contrôlée, séparés par des virgules. Un numéro absent fait refuser le lot entier. Les déplacements vers le haut et vers le bas utilisent la clé du ticket pour départager les ex æquo avant de remettre les positions dans l’ordre.

**Relire les préférences** charge les neuf réglages dans la saisie. Modifier les valeurs puis choisir **Enregistrer les préférences**. Le stockage est propre au site et protégé par le compte Windows. Le client refuse un changement de site, une version dépassée ou des longueurs de texte excessives. La recherche personnelle filtre les dossiers de la vue. La rubrique préférée et les favoris y sont affichés. L’application complète de ces choix à la chronologie, aux autres écrans et aux notifications système reste à faire.

## Qualification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/DossiersReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/dossiers.json"
if ((Get-FileHash "$dir/dossiers.json").Hash -ne (Get-FileHash rust/parity/dossiers.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde utilise les méthodes de gestion des dossiers de la 6.3.1. Les tests comparent les identités, les titres et l’ordre de 16 activations, sept déplacements avec égalités, les valeurs par défaut et la normalisation des préférences. Des tests Rust supplémentaires vérifient le maintien des notes, l’absence d’écriture partielle, la limitation des favoris et la longueur en UTF-16. La fermeture est vérifiée dans la fenêtre native et par test Rust. Elle ne bénéficie pas d’une comparaison C# indépendante.

Le parcours interactif sur données fictives ajoute et réordonne des tickets, ouvre et ferme un dossier, relit la note initiale, enregistre les préférences, refuse une version ancienne et recharge la version enregistrée. Le retrait réel de données personnelles n’est pas exercé sur la machine. La conservation des fichiers du client historique, les onglets distants du portail et la parité visuelle demandent une qualification séparée.
