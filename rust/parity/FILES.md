# Relais • copies de fichiers sur le poste

Les copies acceptent désormais aussi Word et Excel. Voir le [complément Office](OFFICE.md).

Ouvrir **Relais • copies de fichiers** dans le client Windows avec un profil Technicien ou Administrateur et le site voulu. La démonstration interdit les opérations réelles. La préparation est locale et indépendante du partage de tickets et de la bibliothèque de guides.

1. Choisir un CSV, TSV, TXT, LOG, Markdown, DOCX ou XLSX sur un disque fixe local, ou coller du texte dans le champ et le charger. La sélection conserve un instantané en mémoire pendant vingt minutes. Les chemins réseau, les points de réanalyse, les attributs hors ligne, les noms réservés et les flux alternatifs sont refusés. Les limites sont de 16 Mio par fichier, 16 777 216 unités UTF-16 pour le texte collé, 100 000 lignes de données, 256 colonnes, un million de cellules et 32 767 unités par cellule.
2. Relire les en-têtes et les avertissements. Le choix « Conseiller les masquages » transmet uniquement au modèle local la consigne et un aperçu de structure limité aux titres des premières colonnes et au nombre de lignes. La première ligne sert d’en-tête dans un tableau. Elle peut donc contenir des données personnelles. Le modèle peut ajouter des colonnes à vider. Aucun résultat du modèle ne peut retirer un masque détecté, fixer un chemin ou déclencher une écriture. Si sa proposition manque ou échoue à la validation, la détection locale reste disponible. L’autre parcours de rédaction ne reçoit que la consigne.
3. Vérifier les options proposées. Par exemple, `csv;1,3;oui` vide les colonnes 1 et 3, renomme leurs en-têtes et active le nettoyage des autres valeurs. `txt;;non` conserve le texte sans nettoyage. **La détection reste indicative.** Les suggestions examinent les titres et jusqu’à cent lignes de données. Le nettoyage demandé s’applique à toutes les lignes. Seules cinq lignes et vingt colonnes sont affichées, limitées à deux cents caractères par cellule. Vérifier la copie entière avant tout usage externe.
4. Préparer l’aperçu puis choisir « Enregistrer l’aperçu ». Le client exige la confirmation explicite, un nom inédit et la bonne extension. La copie a une limite de 64 Mio. Les formats tabulaires CSV et TSV neutralisent les formules et préservent les accents avec un indicateur UTF-8. Le déplacement final refuse le remplacement, y compris si un autre programme a créé le fichier pendant la préparation. Après succès, seul le dossier reste disponible pour ouverture pendant vingt minutes.
5. Le bouton Effacer oublie la sélection et invalide l’aperçu. Le verrouillage, la sortie du volet, un changement de site ou de rôle rendent également la sélection inutilisable. Le chargement et la génération se font hors de la fenêtre. Un résultat tardif après abandon est ignoré. Une lecture déjà en cours peut se terminer en arrière-plan.

## Vérification 6.3.1

`tests/FilesReference/Probe.cs` produit 23 entrées fictives dont 7 refus. Les 16 lectures réussies sont testées sous quatre plans, puis dans les quatre formats TXT, CSV, TSV et Markdown. Comparer les en-têtes, les avertissements, les suggestions, les 64 aperçus et les 256 fichiers octet pour octet. Cas couverts notamment par les entrées UTF-8, UTF-16 et Windows-1252, les cellules multiligne, les guillemets, les colonnes manquantes, les formules de tableur, les adresses de documentation et la limite de la centième ligne.

Les tests Rust sous Windows simulent le changement de profil pendant l’écriture, la création concurrente de la destination, le refus de noms réservés et de flux alternatifs, l’expiration, le remplacement de la source, une suggestion hors plage et la tentative de modifier le masque conseillé. La fenêtre en simulation vérifie la barrière sur les commandes et un aperçu fixe en mémoire. Le parcours avec modèle vérifie que la première colonne reste masquée même après une proposition invalide. Sa trace distingue le plan accepté du repli.

Les résultats portent sur ces entrées. Restent notamment les documents PDF et les formats Office complexes, les fichiers directement déposés dans le presse-papiers, les supports amovibles, le classement des en-têtes et le parcours OpenCode avec mémoire optionnelle. L’analyse lexicale Rust peut masquer davantage de texte sur certaines suites longues. L’ouverture réelle d’Explorer et les dialogues de choix ne sont pas automatisés. Les parcours web sont séparés. Aucune parité visuelle certifiée.

## Reproduire sur des données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/FilesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/files.json"
if ((Get-FileHash "$dir/files.json").Hash -ne (Get-FileHash rust/parity/files.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
