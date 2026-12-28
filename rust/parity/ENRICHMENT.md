# Lecture ciblée des tickets

Dans **Collecte**, établir d’abord l’inventaire par **Collecter les titres seuls**. Les commandes **Lecture ciblée** utilisent uniquement les numéros de cet inventaire et le site actif.

- **Préparer** accepte un libellé, une limite de 1 à 100 lectures et jusqu’à 1 000 numéros. Exemple • `Assistance;20;42,75,42`. Le doublon est écarté. La confirmation remplace la file de ce périmètre et ses résultats.
- **Voir** affiche la révision, le total, l’ordre et les dernières observations. La saisie indique le décalage facultatif.
- **Modifier** exige la révision affichée. Exemples • `1;priorité;75`, `2;limite;5`, `3;retirer;42`, `4;nom;Incidents VPN`, `5;réinitialiser`. La remise à zéro conserve les références.
- **Lire le prochain lot** demande la révision. Les identifiants des fiches, le profil, l’entité et la liste finale doivent toujours correspondre à la sélection. Les tickets déjà lus dans la file ou pendant la collecte en cours ne sont pas relus. Les lectures réalisées hors file n’apparaissent pas dans ses résultats.
- **Conserver un dossier** crée la référence dans les dossiers privés du même site. Une copie existante et son contenu restent intacts.

Le magasin est local au compte Windows et lié au site et au contexte de collecte. Les états et statuts sont chiffrés par DPAPI. Le client relit la révision avant remplacement et refuse un fichier illisible. Seule la fin vérifiée du lot actualise les résultats. En cas d’interruption le client conserve la dernière file validée. La référence historique peut enregistrer chaque lecture et continuer après une erreur individuelle. Cette différence reste à traiter, ainsi que l’import d’une liste extérieure de références et la consultation sans inventaire.

## Qualification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/EnrichmentReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/enrichment.json"
if ((Get-FileHash "$dir/enrichment.json").Hash -ne (Get-FileHash rust/parity/enrichment.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les six plans du cœur d’origine couvrent le dédoublonnage, deux priorités, le plafond et les limites refusées. La comparaison des résultats porte sur les trois lectures réussies, avec des statuts concordants, absents ou contradictoires. Les erreurs et l’annulation de la sonde sont conservées sans assimiler leur traitement au parcours de la fenêtre.

Le contrôle interactif sur données fictives crée et recharge la file, teste une révision périmée, modifie la limite et la priorité, refuse la conservation sans accord, lit le second ticket après une première sélection hors file puis refuse le rejeu sans effectuer de POST.
