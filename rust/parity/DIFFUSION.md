# Dossier de diffusion et correctifs de sites

Le panneau Administration du client Windows propose sept opérations de diffusion. Les dossiers de test sont fictifs, les noms de paquets désignent des fichiers de données inertes. Aucun exécutable de mise à jour n’est lancé.

## Parcours administrateur

1. Choisir un manifeste existant nommé `SHA256SUMS.txt` ou `GLPI-Pilot-Sites.sha256`. Le sélecteur propose le chemin du dossier. L’enregistrement est distinct, après confirmation. Le chemin peut aussi être saisi directement. Laisser le champ vide pour détacher la source. Le réglage local est chiffré par utilisateur Windows et limité au site.
2. Pour la recherche de version, demander explicitement `PROD`, `PROD-LIGHT` ou `correctif`. La comparaison des versions est numérique. Elle refuse les noms dangereux, doublons, ambiguïtés en tête de liste, fichiers absents et tailles hors limites. L’empreinte affichée est celle du manifeste. La commande ne télécharge et n’exécute aucun paquet.
3. Pour préparer un correctif des sites, enregistrer ou abandonner d’abord le brouillon. Choisir un dossier sur disque fixe local. Le client prépare un sous-dossier distinct où il écrit et relit les deux fichiers. Le CSV contient aussi les contacts. La diffusion reste une opération manuelle en dehors de ce parcours.
4. Pour recevoir un correctif, comparer les données du dossier enregistré. Le manifeste doit annoncer uniquement `GLPI-Pilot-Sites-v1.csv`. Le contenu est limité à 8 Mio. Le client contrôle l’empreinte SHA-256, les 21 colonnes, les listes encodées et les identifiants. Il présente les changements par pages de vingt avec les valeurs avant et après. Le code expire au bout de 30 minutes.
5. Pour appliquer, saisir le code de l’aperçu et confirmer. Le client contrôle de nouveau le rôle, la révision, le dossier, le manifeste et les octets. L’écriture locale réutilise la sauvegarde chiffrée du référentiel. Un correctif identique ne réécrit pas la carte. Le code est invalidé après application. La restauration reste accessible dans Administration.

## Preuves et limites

Le programme de référence épinglé génère neuf scénarios de versions et une commune, un site et un bâtiment avec listes, caractères protégés et longitude négative. Les tests comparent les colonnes logiques et les résultats des recherches. La vérification inverse fait relire le CSV Rust par le code C# et compare les données exportées des trois lignes. Les tests Rust couvrent aussi le profil, l’annulation, l’expiration, le remplacement du fichier à taille égale, le remplacement du manifeste, le non-rejeu et la réouverture après sauvegarde. Ces contrôles ne prouvent ni le rendu des écrans d’origine ni les permissions de tous les profils C#.

Le portage reste partiel. Le choix de l’édition est explicite et le sélecteur utilise un fichier existant. La signature de l’éditeur, la préparation du paquet logiciel, le retour arrière, l’installation et la détection automatique de l’édition restent à traiter. Un manifeste lu sur le même partage que son CSV assure la cohérence des fichiers. L’identité de leur auteur doit être établie séparément. Les listes contenant un élément avec séparateur interne sont refusées pour éviter de modifier leurs limites. Les restrictions du [référentiel local](TERRAIN.md) s’appliquent aux règles et aux formats. La relecture de la page reste manuelle. L’empreinte du dernier correctif est restituée à l’application sans historique persistant.

## Reproduire sur Windows avec des données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/PatchReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/patch.json"
if ((Get-FileHash "$dir/patch.json").Hash -ne (Get-FileHash rust/parity/patch.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
$env:GLPI_PATCH_FIXTURE_OUT = Join-Path $dir 'patch-generated.csv'
try {
    cargo test --locked --manifest-path rust/portal/Cargo.toml patch_read_write_reference_631
    if ($LASTEXITCODE -ne 0) { throw 'Échec de l’export Rust' }
    dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/checked.json" $env:GLPI_PATCH_FIXTURE_OUT
    if ($LASTEXITCODE -ne 0) { throw 'Échec de la relecture 6.3.1' }
    if ((Get-FileHash "$dir/checked.json").Hash -ne (Get-FileHash rust/parity/patch.json).Hash) { throw 'Référence différente' }
} finally {
    Remove-Item Env:GLPI_PATCH_FIXTURE_OUT -ErrorAction SilentlyContinue
}
```
