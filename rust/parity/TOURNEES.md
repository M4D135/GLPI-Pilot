# Tournées et planning dans le client Windows

## Préparer une intervention

1. Dans **Carte et tournées**, vérifier les noms des lieux disponibles. Dans **Collecte et conversations**, terminer une collecte sur un site contrôlé avec une colonne Lieu. Les identifiants doivent être uniques. Un lieu vide ou ambigu empêche la création d’une tournée. La projection signale combien de tickets ne peuvent pas être regroupés.
2. Ouvrir **Tournées • planning** avec un profil technique. Ajouter les numéros dans le panier ou créer une tournée directement par recherche. Par exemple, `Secteur nord;2026-10-26;Alice;Paris` regroupe les lignes contenant Paris. Les tickets d’un même repère partagent une étape. La projection permet de conserver un ordre de lieux distinct de celui du brouillon.
3. Vérifier la journée et les fenêtres de visite. Pour modifier une étape, saisir par exemple `1;Alice;2026-10-26;30;15;09:40;11:00;non`. Cette étape dure 30 minutes après un trajet de 15 minutes. Un retard peut consommer l’attente avant le début de la visite. La limite de fin s’applique à la fin de l’intervention. La simulation laisse le brouillon intact.
4. La répartition équilibre les durées des déplacements et interventions. Le mode sur plusieurs jours cherche une place dans la plage déclarée sans découper les visites. Une étape verrouillée conserve sa date, son technicien et sa position. Vérifier les jours non travaillés et les indisponibilités. Ce calcul ne réserve aucun créneau et ne consulte ni fournisseur routier, ni météo, ni agenda externe.
5. Contrôler les changements du relevé. Un ticket manquant ne prouve pas sa suppression. Une modification du titre, du lieu, de l’affectation ou du statut exige une revue. Une tournée prête peut être déclarée effectuée quand toutes les dates sont passées ou courantes. Les modifications ramènent la tournée au brouillon.
6. **Enregistrer** conserve le scénario local. La liste et le planning du jour lisent les versions enregistrées. Les brouillons et paniers restent en mémoire. Les vues des tournées utilisent les droits du client, le site et le contexte vérifié du relevé. La copie persistante utilise DPAPI et un contrôle de révision. Elle comprend des numéros, identifiants de lieux, noms, horaires, empreintes et motifs de transition, sans corps de ticket.

## Fichiers et limites

L’export demande une confirmation et un nom de fichier neuf sur disque fixe. Les documents exportés sont en clair. Le format ICS exige un fuseau explicite, par exemple `C:\Exports\visites.ics;Europe/Paris`. Les horaires ambigus ou inexistants sont refusés. Les événements sont provisoires. L’export du briefing HTML conserve un repère de comparaison pendant la session. Le CSV neutralise les valeurs interprétables comme formules. Le calendrier du poste et GLPI restent inchangés.

Le moteur traite les lieux présents dans la colonne du relevé. Il reste à comparer les lieux déduits des titres, la disponibilité déclarée, les compétences, les ouvertures de site, les indicateurs d’échéance et les formats complets du client historique. Les parcours restent partiels.

## Reproduire sur Windows

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/TourReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/tours.json"
if ((Get-FileHash "$dir/tours.json").Hash -ne (Get-FileHash rust/parity/tours.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde du projet C# épinglé utilise quatre tickets fictifs sur trois lieux. Les tests `reference_631_schedule_delay_and_load`, `reference_631_moves_state_dates_copy_and_distribution` et `reference_631_calendar_and_inert_briefing` comparent les valeurs documentées dans la matrice. La variante sur plusieurs jours, les verrous de fichier, les champs HTML, les versions concurrentes et l’isolation des profils ont des tests Rust distincts. Dans le contrôle de fenêtre, rechercher `tours selection preview delay unchanged cancelled save and clear no POST ok` puis le résultat final. Ce parcours vérifie l’annulation de la sauvegarde. La persistance réelle est testée séparément sur un dossier jetable.
