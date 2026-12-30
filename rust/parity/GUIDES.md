# Guides Relais du poste

Les guides acceptent désormais aussi les DOCX. Voir le [complément Office](OFFICE.md).

Depuis le volet **Relais • guides du poste**, un technicien ou un administrateur gère des sources explicitement choisies. Le profil demandeur, le verrouillage de Windows et la démonstration bloquent l’accès aux guides personnels. Les guides sont isolés par site et compte Windows. Le stockage redb garde un catalogue et des blocs protégés par DPAPI. Aucun chemin source, historique de questions, contenu de guide ni index documentaire ne rejoint le registre d’équipe.

## Parcours local

1. Choisir un TXT, un Markdown ou un DOCX, ou saisir un chemin absolu par ligne. Demander la comparaison. L’aperçu indique les refus et les lots de quarante. La sélection est valable cinq minutes. Recopier son code et confirmer. Une modification de contenu, de profil ou de révision invalide la transaction complète. Les quotas sont de 400 documents, 1 Gio et 32 768 passages par fonds. Le texte est limité à quatre millions d’unités UTF-16 et dix mille passages par document.
2. Lire par identifiant de guide, identifiant de passage ou décalage. Les extraits sont reliés aux lignes originales. La recherche rend au plus trois résultats, avec au plus deux extraits par guide actif. La réponse du moteur local requiert une confirmation distincte. L’extrait et la question sont transmis en mémoire. Le résultat est affiché avec sa source après contrôle de la révision.
3. Décrire le guide puis comparer deux éditions. La comparaison compte les empreintes de texte ajoutées ou retirées et montre les trois premiers passages nouveaux. Le code confirmé désactive l’ancienne édition et active sa remplaçante dans la même transaction. Une réactivation manuelle enlève le lien de remplacement. Une édition inactive reste consultable par identifiant. Le retrait enlève les données logiques et l’index du fonds et conserve le fichier source sur disque.
4. Préparer l’index lexical d’un guide actif ou de tous. La mise en priorité s’applique à la file de préparation. Elle n’augmente pas la pertinence d’un résultat. L’arrêt entre deux guides conserve le travail déjà validé. La lecture directe est disponible avant préparation.
5. Pour l’OCR, choisir un PDF sur disque fixe et une page scannée. Corriger le résultat avant import. L’option par défaut masque les nombres. Le second choix exige de confirmer leur vérification manuelle. Le client relit l’empreinte du PDF, contrôle la révision et limite la sélection à vingt minutes. Les images intermédiaires restent en mémoire.

## File dans la fenêtre d’origine

Le sélecteur Windows accepte plusieurs guides dans un même dossier. L’aperçu indique les noms, octets et passages par lot de quarante, les refus et les limites restantes. Les chemins complets restent dans le client natif. Après validation, le traitement démarre sur les seuls nouveaux guides. Le travail de création des index lexicaux utilise un fil séparé. La page reçoit l’état, le nombre traité, le guide actif, les guides en attente, la priorité et les problèmes rencontrés.

Trois commandes sont portées sur ce périmètre.

- **Préparer en priorité** choisit le prochain guide. Un deuxième choix remplace le premier avant le départ. Une fiche absente ou déjà en cours est refusée.
- **Arrêter** attend la fin de la transaction active. Les lots déjà validés restent disponibles. Un nouvel arrêt est sans effet. Une sélection d’import en attente et un aperçu OCR sont indépendants de la file.
- **Retirer** attend l’arrêt de la file puis supprime les blocs du guide et son index dans la base du site. Un deuxième retrait du même identifiant valide renvoie `removed=false`. Les fichiers d’origine sont conservés.

Le [banc de référence](../../tests/LiveRecoveryReference/Check.ps1) vérifie l’empreinte de `PilotApplication.RelaisDocuments.cs` de la version `06d3832`. Il reprend les gestionnaires C# de démarrage, priorité et annulation avec un catalogue fictif et un travail contrôlé en mémoire. Les [résultats de référence](guides-queue.json) couvrent les refus, la taille initiale, les choix successifs et les deux arrêts. Le retrait utilise les cinq états de la base de référence 6.3.1. Ces comparaisons sont partielles.

```powershell
$ref = Join-Path $env:TEMP ("guides-" + [guid]::NewGuid().ToString('N') + ".json")
./tests/LiveRecoveryReference/Check.ps1 -Guides -OutFile $ref
cargo test --manifest-path rust/Cargo.toml --locked --offline -p pilot-portal -- guides::tests guide_selection concurrent_guide_job
```

## Lire une citation dans la fenêtre d’origine

La carte de recherche donne le nom du document, le texte du passage, son emplacement et son origine. La référence comporte le numéro du passage sur cinq chiffres, comme dans la version 6.4. Les anciennes références courtes du client Rust restent lisibles. Un clic sur **Lire le passage** ouvre uniquement ce passage. Une ouverture sans citation renvoie quarante passages à la fois. Après le dernier, la page est vide. Une position négative ou supérieure à 10 000 est refusée, même pour une citation.

Le même banc C# reprend la commande de lecture de la version 6.4 et son contrôle des champs texte. Il utilise un catalogue en mémoire de 43 passages. Les douze cas de `reads` dans [guides-queue.json](guides-queue.json) comparent contenu, coordonnées, identifiants, position, total, suite et refus. La fiche de document de référence est réduite à son identifiant. Une position de type chaîne déclenche une exception du moteur .NET. Le test vérifie que Rust la refuse en français. Le contrôle distinct de recherche ferme puis rouvre le fonds natif, suit la citation, refuse un autre profil puis rejoue la demande après retrait du guide.

Lorsque la variable GLPI_TEST_CHROMIUM désigne le navigateur, [le test du lecteur](../portal/src/guides/tests/viewer.rs) lance les modules de la fenêtre d’origine dans un profil temporaire sans serveur. Le pont de test sert les réponses du lecteur Rust. Il vérifie l’affichage de 40 passages, le clic donnant les trois suivants, la citation isolée du numéro 42 et le rendu des balises comme texte. Le contrôle GitHub utilise Edge.

La lecture est portée sur les guides natifs. Le résumé reste vide en l’absence d’analyse. Aucune base SQLite historique n’est importée ou convertie. La recherche neuronale et l’historique des consultations restent partiels.

## Ce qui a été vérifié

La référence C# 6.3.1 produit dix entrées de texte et cinq états successifs d’une véritable base SQLite fictive. Les tests comparent les passages et leur emplacement, le décodage, les refus, le doublon, l’origine, les empreintes, les liens entre versions, les noms retrouvés par quatre recherches et le comportement après retrait. Le test de seconde suppression compare l’absence d’élément supprimé. Les codes et textes d’erreur ne sont pas déclarés identiques.

Les tests Windows Rust exercent séparément les chemins et verrous exclusifs, le changement de fichier après sélection, la révocation de droits en cours d’écriture, le redémarrage, la priorité et l’abandon d’une file. Un PDF généré dans un dossier de test est rendu et lu par les API Windows. Le test vérifie la reconnaissance, les nombres masqués, un refus avant lecture, un retour périmé et le changement du PDF. Les essais de bureau contrôlent le blocage en démonstration. Avec le modèle présent, le client utilise un guide fictif isolé pour vérifier la génération avec source sans écriture GLPI.

## Limites

L’extraction directe des textes de PDF et des XLSX, la détection des pages dépourvues de texte natif, l’affichage de la page image, l’analyse complète, l’index vectoriel BGE et le classement historique restent à qualifier ou à porter. Le moteur lexical réutilise les mots significatifs de Relais. Le classement peut différer de SQLite FTS5. Les tests de droits portent sur les profils Windows et le site sélectionné. Les commandes de modification sont exercées en tests Rust sur des dossiers fictifs. Le banc de bureau ne clique pas sur le sélecteur de fichiers de l’opérateur. La migration d’un ancien fonds SQLite reste hors de la preuve. L’aperçu et les recherches volumineuses peuvent encore occuper la fenêtre. La file n’incrémente pas le compteur BGE. Le bouton de préparation manuelle du GUI reste désactivé sans moteur neuronal disponible. Un OCR Windows déjà lancé peut terminer en arrière-plan après annulation, sans publication de son résultat.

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
