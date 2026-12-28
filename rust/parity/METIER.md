# Vue métier, sélection et seuils

La fenêtre Windows propose onze commandes Métier dans le volet de collecte. Elles s’appuient sur un relevé terminé dont le total, l’entité et le profil technique sont vérifiés. La vue locale est associée à ce périmètre et au site. Les paramètres restent dans le fichier analytique protégé par DPAPI. Ils ne contiennent aucune ligne de résultat. Les textes de filtres saisis sont conservés lors de la mémorisation.

## Exemple sur des tickets fictifs

1. Consulter **Bilan et météo** pour lire la révision des réglages. Essayer **Tester une sélection** avec `écran;Paris;Alice;Support;2026-03-01;2026-03-31`. Chaque champ est facultatif. La recherche de titre ignore la casse et les accents. Les autres chaînes portent sur la cellule entière. Les dates d’ouverture sont inclusives. Une date manquante dans une ligne candidate bloque le calcul daté.
2. **Mémoriser la sélection** utilise les mêmes champs précédés de la révision et d’un point-virgule. La révision seule rétablit le périmètre complet. Pour modifier la disposition locale, saisir par exemple `1;Assistance;total,active,new,pending,resolved,closed` dans **Choisir les indicateurs**. Remplacer le premier nombre par la révision affichée avant chaque modification.
3. **Régler les seuils** accepte par exemple `2;active;selection-total;25;50;haut`. La comparaison est stricte. À 25 % l’état reste maîtrisé. À 50 % il reste à surveiller. Le sens `bas` inverse la comparaison et demande un seuil critique inférieur ou égal au premier. Le mode `count` conserve le nombre de tickets. Les bases `selection-total`, `selection-active`, `source-total` et `source-active` calculent la part parmi tous les tickets ou les seuls actifs, dans la sélection ou dans le relevé. La base doit contenir tous les numéros du numérateur. Une population vide ne reçoit aucun pourcentage.
4. Les règles suivent les critères exacts. Retirer une règle utilise la révision et la clé de l’indicateur. Copier vers les tableaux personnels reprend les indicateurs avec de nouveaux identifiants. Le tableau personnel lit tout le relevé. Les seuils et les filtres de la vue métier restent séparés. Réinitialiser la vue efface ses règles locales après confirmation.
5. Pour copier les numéros d’un indicateur, indiquer par exemple `active`. Le contrôle interactif vérifie le refus en simulation. La création de la chaîne avec séparateurs est testée en Rust. La copie réelle dans le presse-papiers de l’utilisateur n’est pas effectuée pendant les essais.

## Contrôle reproductible sur Windows

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/WeatherReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/weather.json"
if ((Get-FileHash "$dir/weather.json").Hash -ne (Get-FileHash rust/parity/weather.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde exécute la fonction de référence `DashboardWidgetSettings.EvaluateVolumeWeather` sur 26 cas. Elle compare les états et les libellés, y compris les égalités, seuils inversés, valeurs absentes et résultat incomplet. Les calculs de périmètre et de pourcentage, la persistance compatible avec une version antérieure, les contrôles de révision et les annulations sont testés séparément côté Rust. Dans le rapport de fenêtre, rechercher `business preview selection and clipboard cancelled, scope unchanged ok` et le verdict final.

La vue ne reproduit pas encore tous les tableaux, widgets, profils Excel, paramètres d’organisation ou écrans de la référence. Les commandes de profil de classeur restent non portées. Les opérations couvertes ici sont partielles.
