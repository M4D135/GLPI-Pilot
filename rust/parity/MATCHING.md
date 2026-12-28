# Titres proches et récurrences

Dans **Collecte et conversations**, terminer une lecture contrôlée puis saisir le numéro de ticket dans l’une des deux commandes de rapprochement. Les numéros proviennent de la liste de cette installation. La session, le profil technique, l’entité et la révision doivent encore correspondre. Les résultats restent dans la fenêtre. Aucune nouvelle lecture de fiche ni modification GLPI.

## Titres et solutions

Le moteur normalise les accents, la casse et les séparateurs, conserve les chiffres du titre et ignore les termes génériques. Un titre sans terme distinctif est refusé. Deux titres différents doivent avoir au moins deux termes en commun et couvrir au moins la moitié des termes distincts des deux titres réunis.

Un titre identique apporte 55 points. Sinon, le score de rapprochement lexical est la proportion commune multipliée par 45 et arrondie à l’entier le plus proche, avec arrondi au pair en cas d’égalité. Une concordance de catégorie ajoute 20 points et une concordance de ville 20 autres. Les champs absents, vides ou ambigus n’ajoutent aucun point. L’ordre de départage est le score, puis la présence d’une solution et enfin la ligne d’origine.

Le volet affiche au plus 50 tickets et indique le total. La solution doit provenir d’une chronologie effectivement lue, pour un ticket résolu ou clos, sans ligne masquée, sans lecture limitée et avec un seul texte de solution de 500 unités UTF-16 au plus. Une lecture des seuls titres ne fournit pas de solution. Un rapprochement reste à vérifier par un opérateur.

## Observations répétées

Archiver le relevé courant avant de choisir **Tickets • récurrences sur les relevés archivés**. Les archives de cette session conservent aussi la catégorie et le nom de l’équipement en mémoire. La colonne doit être non ambiguë et avoir le même contenu aux deux passages. La conversation n’entre pas dans l’historique.

Pour chaque identifiant distinct, le calcul conserve les dernières valeurs observées, les premier et dernier relevés ainsi que le nombre d’observations. Une même identité observée trois fois représente un dossier et deux observations répétées. Le ticket cible est inclus. Les autres doivent avoir le même équipement explicite ou un titre normalisé identique de plus de trois caractères. Deux catégories renseignées et contradictoires éliminent le rapprochement. La fenêtre inclut au plus 20 relevés récents et 500 000 lignes. Les totaux sont calculés avant la limitation aux 200 premiers résultats. Un historique d’un autre contexte ou dont le dernier relevé n’est plus le relevé courant est refusé.

## Qualification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/MatchingReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/matching.json"
if ((Get-FileHash "$dir/matching.json").Hash -ne (Get-FileHash rust/parity/matching.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La référence exécute TicketIntelligenceService et TicketRecurrenceService avec dix cibles dont une absente, neuf lignes initiales et quatre observations ultérieures. Les tests comparent la disponibilité, les scores, les types de relation, les indices et l’ordre des résultats, puis les valeurs retenues et les nombres de dossiers et d’observations. Les tests Rust ajoutent les changements de ville, de catégorie et d’équipement, le refus d’un périmètre périmé, 21 relevés de 230 dossiers, les limites d’affichage et les totaux. La fenêtre est exercée avec un ticket connu, un absent, un identifiant invalide et deux relevés archivés.

Les deux opérations sont partielles. Les colonnes de solutions, les solutions multiples datées, les surcharges de correspondances, les équipements choisis par réglage, les archives persistantes et le décompte des créations dans la période restent à intégrer. La comparaison ne couvre pas les textes explicatifs ni le rendu du client d’origine.
