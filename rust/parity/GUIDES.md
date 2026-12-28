# Guides Relais du poste

Les guides acceptent désormais aussi les DOCX. Voir le [complément Office](OFFICE.md).

Depuis le volet **Relais • guides du poste**, un technicien ou un administrateur gère des sources explicitement choisies. Le profil demandeur, le verrouillage de Windows et la démonstration bloquent l’accès aux guides personnels. Les guides sont isolés par site et compte Windows. Le stockage redb garde un catalogue et des blocs protégés par DPAPI. Aucun chemin source, historique de questions, contenu de guide ni index documentaire ne rejoint le registre d’équipe.

## Parcours local

1. Choisir un TXT, un Markdown ou un DOCX, ou saisir un chemin absolu par ligne. Demander la comparaison. L’aperçu indique les refus et les lots de quarante. La sélection est valable cinq minutes. Recopier son code et confirmer. Une modification de contenu, de profil ou de révision invalide la transaction complète. Les quotas sont de 400 documents, 1 Gio et 32 768 passages par fonds. Le texte est limité à quatre millions d’unités UTF-16 et dix mille passages par document.
2. Lire par identifiant de guide, identifiant de passage ou décalage. Les extraits sont reliés aux lignes originales. La recherche rend au plus trois résultats, avec au plus deux extraits par guide actif. La réponse du moteur local requiert une confirmation distincte. L’extrait et la question sont transmis en mémoire. Le résultat est affiché avec sa source après contrôle de la révision.
3. Décrire le guide puis comparer deux éditions. La comparaison compte les empreintes de texte ajoutées ou retirées et montre les trois premiers passages nouveaux. Le code confirmé désactive l’ancienne édition et active sa remplaçante dans la même transaction. Une réactivation manuelle enlève le lien de remplacement. Une édition inactive reste consultable par identifiant. Le retrait enlève les données logiques et l’index du fonds et conserve le fichier source sur disque.
4. Préparer l’index lexical d’un guide actif ou de tous. La mise en priorité s’applique à la file de préparation. Elle n’augmente pas la pertinence d’un résultat. L’arrêt entre deux guides conserve le travail déjà validé. La lecture directe est disponible avant préparation.
5. Pour l’OCR, choisir un PDF sur disque fixe et une page scannée. Corriger le résultat avant import. L’option par défaut masque les nombres. Le second choix exige de confirmer leur vérification manuelle. Le client relit l’empreinte du PDF, contrôle la révision et limite la sélection à vingt minutes. Les images intermédiaires restent en mémoire.

## Ce qui a été vérifié

La référence C# 6.3.1 produit dix entrées de texte et cinq états successifs d’une véritable base SQLite fictive. Les tests comparent les passages et leur emplacement, le décodage, les refus, le doublon, l’origine, les empreintes, les liens entre versions, les noms retrouvés par quatre recherches et le comportement après retrait. Le test de seconde suppression compare l’absence d’élément supprimé. Les codes et textes d’erreur ne sont pas déclarés identiques.

Les tests Windows Rust exercent séparément les chemins et verrous exclusifs, le changement de fichier après sélection, la révocation de droits en cours d’écriture, le redémarrage, la priorité et l’abandon d’une file. Un PDF généré dans un dossier de test est rendu et lu par les API Windows. Le test vérifie la reconnaissance, les nombres masqués, un refus avant lecture, un retour périmé et le changement du PDF. Les essais de bureau contrôlent le blocage en démonstration. Avec le modèle présent, le client utilise un guide fictif isolé pour vérifier la génération avec source sans écriture GLPI.

## Limites

L’extraction directe des textes de PDF et des XLSX, la détection des pages dépourvues de texte natif, l’affichage de la page image, l’analyse complète, l’index vectoriel BGE et le classement historique restent à qualifier ou à porter. Le moteur lexical réutilise les mots significatifs de Relais. Le classement peut différer de SQLite FTS5. Les tests de droits portent sur les profils Windows et le site sélectionné. Les commandes de modification sont exercées en tests Rust sur des dossiers fictifs. L’interface d’origine et la migration d’un ancien fonds SQLite restent hors de la preuve. Les écritures et les recherches volumineuses peuvent occuper la fenêtre pendant le traitement d’un guide. Un OCR Windows déjà lancé peut terminer en arrière-plan après annulation, sans publication de son résultat.

## Reproduire sur Windows avec des données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/GuidesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/guides.json"
if ((Get-FileHash "$dir/guides.json").Hash -ne (Get-FileHash rust/parity/guides.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
