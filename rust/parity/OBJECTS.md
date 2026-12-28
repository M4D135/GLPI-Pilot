# Archives des objets GLPI

Dans **Collecte**, choisir **Objets • modules disponibles**. La détection ne suit aucun lien. Le navigateur actif peut ensuite ouvrir un module reconnu, par exemple `computer`, ou une fiche telle que `computer;42`. La liste fermée de 54 modules correspond à la 6.3.1. Les extensions et identifiants ambigus restent exclus.

## Archiver et retrouver une page

1. Ouvrir la liste dans le portail. Pour chaque page visible dans l’ordre, sélectionner **Objets • archiver la page affichée**, saisir le module et confirmer. La liste est relue avant l’enregistrement.
2. **État des archives** affiche le module, le nombre de lignes, le total attendu, le statut et l’heure du dernier enregistrement. Pour repartir de la première page, saisir par exemple `computer;recommencer`. Un échec conserve la version précédente.
3. **Rechercher** accepte par exemple `computer;Paris;0`. La page contient 50 résultats au maximum et indique le décalage suivant. Le filtre vide couvre tous les modules du périmètre actif.
4. **Exporter en JSONL** attend un module suivi d’un point-virgule et du chemin absolu d’un nouveau fichier local. L’export en clair demande confirmation.

Le client vérifie le profil Windows, la session, l’installation, le profil GLPI et l’entité avant de lire l’archive protégée par DPAPI. Un verrou protège les écritures concurrentes. Une rupture d’ordre, un changement de recherche, une identité ambiguë ou dupliquée interrompt l’enregistrement. Le lecteur DOM dérive de la 6.3.1. Les colonnes de secrets reconnues sont exclues avant transfert et les titres doivent provenir d’une colonne retenue.

## Comparaison

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ObjectsReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/objects.json"
if ((Get-FileHash "$dir/objects.json").Hash -ne (Get-FileHash rust/parity/objects.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La référence utilise le magasin SQLite d’origine dans un répertoire temporaire supprimé par la sonde. Les tests comparent les adresses de liste, les totaux intermédiaires et finaux, le rejet d’un doublon sans écriture partielle, neuf requêtes avec limites, ordre numérique et accents, puis les 57 lignes de l’export JSONL, hors dates variables. Le parcours de bureau utilise exclusivement des pages fictives interceptées. Il couvre le menu, la navigation, la lecture de la page, la réouverture de l’archive, les colonnes exclues et l’annulation de l’export.

La découverte dépend du menu et du profil visibles. Le navigateur utilise la fenêtre existante. Les pages sont archivées manuellement, sans fiches supplémentaires ni téléchargement groupé de documents. Le profil actif doit être vérifiable, même pour rechercher une archive. La taille du fichier chiffré est limitée à 16 Mio et la lecture DOM à 2 Mio. Aucun rendu identique au pixel près ni essai sur un GLPI réel n’est revendiqué.
