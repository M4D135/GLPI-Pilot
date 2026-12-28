# Sauvegarde et reprise locales de contributions

Les cinq commandes de sauvegarde sont réservées au profil administrateur dans Administration, hors simulation. L’archive chiffrée sous DPAPI appartient au site, au registre et au compte Windows du poste. Elle contient les notes, commentaires, affectations et connaissances compatibles non supprimés, avec la proposition locale lorsqu’elle existe. Elle comprend aussi la configuration des deux profils de chat et le contexte commun. Aucune copie de ticket, règle de sécurité, connexion ou donnée d’identification n’est ajoutée. Aucune suppression automatique des anciennes copies. Le format local est limité à 16 Mio par fichier.

- **Lister** affiche les noms, dates et tailles. La liste signale les fichiers illisibles et les autres registres.
- **Créer** demande confirmation, écrit un nouveau fichier et le relit avant d’afficher le résultat.
- **Comparer** attend le nom exact. La première ligne fournit le nom et le code de reprise séparés par un point-virgule. Les contributions manquantes, retirées et modifiées sont dénombrées séparément. L’aperçu indique les cinquante premiers titres par catégorie. Les types non pris en charge, les conflits et les propositions déjà en attente restent protégés.
- **Reprendre les contributions** attend la première ligne de comparaison. Seuls les manquants sont proposés par défaut. Pour reprendre d’autres catégories, ajouter par exemple `;retirés,modifiés`. Une nouvelle confirmation puis un contrôle du contenu, de la révision, du rôle et des réglages précèdent l’opération. Une copie de sécurité est créée. Seule la file locale des changements est complétée avec les révisions de base courantes. Ni restauration de l’ancien curseur ni envoi automatique.
- **Rétablir les profils de chat** attend la même première ligne de comparaison. Les deux profils proposés sont présentés avant confirmation et reçoivent une nouvelle révision après sauvegarde. Aucun retour arrière des droits ni des règles de mise à jour.

## Reproduire sur des données fictives

La sonde de la 6.3.1 construit une base SQLite isolée. Cinq entrées de sauvegarde donnent une manquante, une retirée, deux modifiées et une inchangée. Après reprise, les cinq correspondent à la sauvegarde et l’entrée supplémentaire reste présente. La version Rust compare le même plan, la file chiffrée après réouverture et le résultat projeté. Les autres cas portent sur l’annulation avant remplacement, les conflits, l’archive altérée, le mauvais registre, les droits et le retour aux profils antérieurs sans retour du compteur de version.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/BackupReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/backup.json"
if ((Get-FileHash "$dir/backup.json").Hash -ne (Get-FileHash rust/parity/backup.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Le test de bureau contrôle le refus d’accès hors administration autorisée. Les tests de stockage exercent la reprise réelle uniquement sur les fichiers fictifs. La publication sur un registre, les sauvegardes de démarrage historiques, leurs ZIP et leur rétention, les autres familles de contributions, les réglages globaux et la migration automatique ne sont pas qualifiés. Une reprise conserve les versions reçues du registre jusqu’au prochain échange explicite. La copie de sécurité ne constitue pas un historique de suppressions et ne permet pas à elle seule d’annuler une publication.
