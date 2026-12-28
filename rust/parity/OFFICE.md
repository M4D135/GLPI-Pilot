# Documents Word et classeurs Excel

Ce complément concerne les [copies de fichiers](FILES.md) et les [guides Relais](GUIDES.md). Le client natif ne lance ni Office ni un moteur de macros. Les composants ZIP sont lus en mémoire. La lecture XML refuse les déclarations de type de document et limite le nombre de nœuds et la profondeur. L’archive est limitée à 2 048 entrées et 128 Mio décompressés. Les chemins ambigus, les entrées chiffrées, les liens symboliques et les parties qui se chevauchent sont refusés.

## Utilisation

Le volet de copie accepte désormais un DOCX ou un XLSX sur le poste, avec la même durée de sélection et les mêmes contrôles de publication qu’un fichier texte. La limite d’entrée demeure à 16 Mio. Les formats de sortie comprennent désormais `xlsx` et `docx`. Le format proposé par défaut pour un tableau est XLSX. Les exemples `xlsx;1,3;oui` et `docx;2;oui` permettent de demander un masque et le nettoyage du texte. Il reste nécessaire de vérifier les informations qui subsistent dans la copie.

- **Excel** reprend la première feuille visible et les valeurs brutes. Les cellules masquées, les lignes invisibles, les formules et leurs valeurs en cache sont exclues. Les dates peuvent apparaître sous forme de nombres. Un classeur produit ici comporte une feuille de valeurs textuelles. Une chaîne qui commence par un signe égal demeure une chaîne. Les styles, liens et métadonnées du fichier d’entrée ne sont pas recopiés.
- **Word** reprend le texte des paragraphes, des tableaux, des en-têtes, des pieds de page et des notes. Le texte des suppressions suivies est écarté. Les paragraphes longs sont découpés comme les passages des guides. Une copie de tableau en DOCX présente les couples titre et valeur ligne par ligne. Le volet des guides peut aussi conserver un DOCX original protégé sur le poste, en afficher les passages et rechercher ces extraits sans disposer du fichier d’origine.

## Qualification ciblée

Les douze entrées déterministes de `office.json` proviennent de la version 6.3.1 épinglée. Les contrôles portent sur les avertissements, les valeurs, le nombre de lignes, les détections, les références de paragraphes, les coupures UTF-16 et quatre refus. Le profil de test Rust vérifie aussi la lecture après réouverture du fonds chiffré, les chaînes partagées, les feuilles invisibles, les entités interdites et les noms ambigus. La sonde de référence relit quatre fichiers réellement exportés par Rust, avec et sans masque pour chacun des deux formats. On compare les valeurs et passages extraits. Les octets des archives ZIP diffèrent.

Le test de relecture croisée demande un répertoire temporaire neuf et vide. Il utilise uniquement les exemples fictifs du dépôt.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/OfficeReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/office.json"
if ((Get-FileHash "$dir/office.json").Hash -ne (Get-FileHash rust/parity/office.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
$out=New-Item -ItemType Directory -Path "$dir/roundtrip"
$env:GLPI_OFFICE_ROUNDTRIP=$out.FullName
try {
    cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml office_ -- --include-ignored --nocapture
    if ($LASTEXITCODE -ne 0) { throw 'Échec des essais Rust' }
    dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/office.json" "$out"
    if ($LASTEXITCODE -ne 0) { throw 'Écart à la relecture' }
} finally {
    Remove-Item Env:\GLPI_OFFICE_ROUNDTRIP
}
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Seuls les composants XML UTF-8 sont acceptés par cette lecture. Les documents complexes peuvent dépasser les limites internes, notamment 32 Mio pour une partie Word, 64 Mio pour la feuille de calcul et 1 200 000 nœuds XML par partie. La pagination, les illustrations et le rendu Office ne sont pas reproduits. L’indexation de plusieurs feuilles Excel comme guides, la lecture textuelle et l’export PDF, la présentation d’origine, les supports amovibles et la validation dans les applications Office restent à qualifier. Les six lignes enrichies restent partielles.
