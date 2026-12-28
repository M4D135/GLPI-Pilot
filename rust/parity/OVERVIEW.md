# Du tableau de bord au planning

Dans la fenêtre principale du client Windows, ouvrir **Réglages** puis **Démonstration** et confirmer. Le client reconstruit 60 tickets fictifs en mémoire. Aucun accès à une instance GLPI, import de profil ou envoi au modèle n’est nécessaire.

- L’accueil présente les compteurs, les motifs des douze premières priorités et les interventions des sept prochains jours. Un compteur ouvre les lignes qui ont servi à son calcul. Un changement de sélection ou de révision invalide la précédente.
- **Voir les tickets** ouvre les 60 lignes. La recherche `indisponible` en conserve dix. Afficher la description brute puis le ticket n° 4, sa solution, les deux suivis, la tâche et l’intervention liée. Enregistrer une note sans rappel et rouvrir le ticket. Le retour à la liste garde la recherche.
- Le planning ouvre la semaine et l’intervention depuis l’agenda. Le client relie les six premiers tickets à leurs passages et distingue les quatre occurrences du n° 6. Une recherche de tickets laisse les absences visibles. Les filtres par équipe non gérés sont refusés.
- Quitter la démonstration restitue la session initiale. Les clés des fiches, le panier et les notes de l’exercice ne sont pas réutilisés à l’ouverture suivante. Les outils complémentaires redeviennent disponibles à la sortie.

## Rejouer les comparaisons sous Windows

Utiliser une archive neuve et le SDK .NET 10. Les seuls fichiers C# préparés résident dans cette archive. Les ressources et la référence restent épinglées à la version 6.3.1. La compilation complète évite la réutilisation d’une ancienne sonde de test.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
& .\tests\OverviewReference\Prepare.ps1 -Reference $dir
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Compilation de la référence' }
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" rust/parity/demo.json "$dir/overview.json" "$dir/exercise.json" "$dir/diary.json" "$dir/personal.json"
if ($LASTEXITCODE) { throw 'Génération de la référence' }
foreach ($name in 'overview','exercise','diary','personal') {
    if ((Get-FileHash "$dir/$name.json").Hash -ne (Get-FileHash "rust/parity/$name.json").Hash) { throw "Écart $name" }
}
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --manifest-path rust/portal/Cargo.toml original -- --include-ignored --nocapture
```

La sonde utilise le 1er mars 2024 et les données de [démonstration](DEMO.md). Elle isole les méthodes métier de la persistance et des communications. Le contrôle des références des fiches accepte uniquement le domaine fictif. Le catalogue de planning est réduit aux identifiants fictifs et à leurs lieux.

| Fichier | Comparaison |
| --- | --- |
| `overview.json` | Quatre instants, sept ensembles de lignes, ordre et motifs des priorités, refus en cas de changement de révision ou de sélection. |
| `exercise.json` | Huit titres et nombres de champs, deux onglets préchargés, refus de l’onglet absent, en-têtes et contenu complet des journaux. |
| `diary.json` | Neuf indicateurs et occurrences de quatre périodes. La borne finale du fichier est incluse. Le test ajoute un jour avant d’appeler le contrat du planning à fin exclusive. Les vues par ticket sont comparées à la projection des événements de référence. |
| `personal.json` | Onze modifications de dossier et sept positions de lecture, dont des refus. Pour chaque changement, comparaison du message et de l’état conservé. |

La sonde reprend le code de modification du dossier avant la validation par `WorkplaceStore`. Elle reproduit l’envoi de dates vides par l’interface et compare la présence de l’accusé du rappel sans figer son horodatage. Le test des onglets réutilise les seize ouvertures de [dossiers.json](DOSSIERS.md) et compare l’ordre des identifiants, indépendamment des clés privées de chaque exercice. L’enregistrement sur disque et les copies hors connexion ne font pas partie de cette expérience en mémoire.

Les [actions assistées](FORMS.md) s’essaient à partir de la fiche sans envoi à GLPI.

## Périmètre vérifié

Suivre la [procédure de contrôle de la fenêtre](ORIGINAL.md) sans puis avec le pack Relais. Le contrôle parcourt les écrans dans la WebView2 du client Windows et conserve les captures. Il ne compare pas automatiquement tous les pixels à une exécution parallèle du client C#.

Ces lectures s’appliquent aux données fictives. Les onglets distants à charger, les équipes personnalisées, les tournées, les conflits de synchronisation et l’écriture dans le planning partagé restent à raccorder. L’[éditeur de la démonstration](BOOK.md) accepte les réservations simples et permet d’annuler une modification. L’autre écran de planning des outils complémentaires reste distinct.
