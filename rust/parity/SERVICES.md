# Itinéraires et météo sur la carte locale

Dans **Carte et tournées**, lire les réglages pour afficher les trois champs JSON. Indiquer une racine compatible OSRM, le profil routier et une adresse de prévisions quotidiennes compatible Open-Meteo. Chaque adresse vide désactive le service associé. Utiliser uniquement des adresses approuvées, sans secret. La lecture et l’enregistrement ne contactent aucun fournisseur. Le compte Windows protège les réglages de chaque installation GLPI. Le profil utilisateur ne peut ni charger ni remplacer ces valeurs.

Préparer une tournée locale ordonnée. Le calcul routier prend le premier lieu pour départ et cumule les distances et les durées. Pour la météo, indiquer un jour au format AAAA-MM-JJ. Une confirmation indique le fournisseur et les données envoyées pour cette seule demande. Préférer HTTPS. Une adresse HTTP déclenche un avertissement explicite. Le transport WinHTTP refuse les redirections, les cookies, l’authentification, les formats autres que JSON et les réponses dépassant 2 Mio. Il ne passe ni par la session GLPI ni par le modèle. Le bouton d’arrêt interrompt les lots entre deux requêtes. Le résultat ne modifie pas les tournées enregistrées.

## Origine des données de tournée en 6.4

Le [service C# de référence](../../src/GlpiPilot/Core/TourExternalServices.cs) initialise les deux adresses à vide. Le profil de routage par défaut est `driving`. La requête routière utilise le protocole OSRM v5 par journée et technicien. Les prévisions quotidiennes suivent le format Open-Meteo. Deux visites au même point le même jour réutilisent la même réponse météo.

Le [gestionnaire de la fenêtre](../../src/GlpiPilot/Runtime/PilotApplication.TerrainTours.cs) exige dans `TerrainProviderAsync` l’accord pour cette demande et la même adresse que celle présentée. Le [gestionnaire Rust](../portal/src/ui/original/records_cache/terrain_book/tours/requests.rs) vérifie aussi que le contexte est toujours valable au retour. Le [test des fournisseurs](../portal/src/ui/original/records_cache/terrain_book/tours/providers/tests.rs) reprend le [contexte de la tournée](tourproviders-session.json) et compare en mémoire les requêtes, résultats et refus de [huit cas de référence](tourresponses-session.json). Ce test laisse ouverts le fournisseur effectivement déployé, les essais réseau et la parité du planning complet.

## Contrôle hors réseau

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ServicesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/services.json"
if ((Get-FileHash "$dir/services.json").Hash -ne (Get-FileHash rust/parity/services.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les services C# d’origine utilisent un gestionnaire HTTP en mémoire. Les tests Rust comparent les adresses exactes, la conversion des unités, les champs facultatifs et les échecs. Le refus de redirection est simulé au niveau du transport, avec un message générique en Rust. Un autre test contrôle 201 étapes et les limites entre lots. La simulation Windows vérifie le stockage chiffré et s’arrête avant tout envoi.

La lecture des anciens fichiers de déploiement, les trajets par technicien et par jour avec départ et arrivée distincts, l’enregistrement des segments dans le planning et les échanges réels avec des fournisseurs restent à qualifier. Les essais n’ouvrent aucun port et ne sollicitent aucun service distant.
