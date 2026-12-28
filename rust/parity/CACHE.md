# Listes importées hors connexion

Le volet **Listes locales et simulations** permet de conserver une liste importée et de la rouvrir sans le fichier d’origine. La copie est volontaire. Un profil technicien et un administrateur ont chacun un cache séparé sous le compte Windows. Un demandeur et une simulation ne peuvent pas y accéder.

1. Après l’ouverture d’une liste locale, choisir **Hors connexion • conserver la liste**. L’avertissement précise le nombre total de lignes. La copie inclut les valeurs de toute la liste, même celles hors du filtre, les en-têtes et les correspondances appliquées. Le panier, les filtres et le chemin complet sont exclus. Les données ne sont pas anonymisées. Ne pas conserver de secrets.
2. **État** vérifie le contenu et affiche le nom du fichier, les dimensions, l’heure d’enregistrement en UTC et le recours éventuel à la génération précédente.
3. **Restaurer** demande confirmation avant de remplacer la vue. La liste s’ouvre sur toutes ses lignes sans panier. Le fichier et le navigateur ne sont pas sollicités. Les lignes importées restent distinctes des données GLPI vérifiées.
4. **Effacer les copies** demande confirmation, retire les deux générations et l’index dans une transaction. La liste en mémoire, la bibliothèque, le fichier original et les autres profils restent intacts. Pour retirer également la vue, choisir **Fermer la liste**.

Le magasin local redb est chiffré par valeur avec DPAPI. Le compte Windows doit rester le même. Les contrôles d’accès de l’application s’ajoutent à cette isolation. L’écriture revalide le profil et l’action avant la validation de la transaction. La suppression est logique et ne garantit pas un effacement physique des anciennes pages chiffrées sur disque.

La copie protégée est limitée à 16 Mio par génération. Une génération de secours est conservée seulement si le nom du fichier, les en-têtes, les correspondances et la séquence des identifiants sont identiques, avec des numéros uniques et positifs. Une réduction du périmètre ne permet jamais de rétablir les lignes de l’ancien fichier par le mécanisme de secours. Le double échec de lecture est signalé sans réouvrir la liste. Il reste possible d’effacer les générations si le magasin et la table sont accessibles.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/CacheReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/cache.json"
if ((Get-FileHash "$dir/cache.json").Hash -ne (Get-FileHash rust/parity/cache.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde utilise le véritable LastSourceCacheStore de la 6.3.1 dans un dossier temporaire. Elle compare dix états avec des données fictives, dont une simulation refusée, une interruption, la corruption successive des deux charges, la récupération d’une génération vérifiée, une nouvelle écriture après effacement et deux effacements successifs. Les valeurs des lignes, dimensions, nom, type de fichier, disponibilité et indicateur de secours sont comparés après réouverture. Les dates, empreintes et identifiants aléatoires ne sont pas comparés.

Les tests Rust contrôlent aussi les droits, la concurrence entre fenêtres, le changement de périmètre, la conservation de la correspondance, l’absence de panier et le refus des données mal formées. Le parcours de bureau utilise exclusivement le répertoire de test. Il couvre un relevé filtré, une simulation superposée, le retour au fichier initial, une restauration et l’effacement des copies avec maintien de la vue.

La couverture concerne les listes CSV, TXT, TSV et XLSX ouvertes localement. La reprise au démarrage, les métadonnées géographiques et de population, le stockage automatique des collectes du navigateur et la migration du format d’origine restent à traiter.
