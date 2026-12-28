# Savoir du service

Le volet **Relais • savoir du service** travaille sur la bibliothèque locale de l’installation indiquée. Il faut un profil technique actif. Toutes les commandes sont refusées au demandeur et en démonstration. Aucune connexion au modèle, au web ou à GLPI. Les propositions ne sont jamais validées automatiquement.

## Étudier des tickets

1. Réceptionner les tickets du site dans la bibliothèque. Dans **Étudier un sujet**, indiquer les mots du problème (120 caractères au plus). Le moteur cherche tous les termes significatifs dans le titre et la description.
2. **Suspendre** arrête le travail entre deux lots de huit tickets. **Reprendre** relit la progression enregistrée avec les notes dans la bibliothèque redb, sous DPAPI. En cas de changement de version de cette bibliothèque, abandonner le sujet en attente puis le relancer. Quitter le volet conserve la progression.
3. Sur choix explicite, **Autoriser la reprise au repos** permet au volet de reprendre une étude en attente sur secteur après trois minutes sans saisie. Après réouverture, afficher les fiches pour réarmer cette reprise. L’absence de renseignement sur la batterie ou la saisie empêche la reprise. La désactivation conserve la lecture demandée manuellement.
4. Le moteur retient les solutions uniques, publiques et confirmées de tickets résolus ou clos, complets, sans conflit ni proposition locale. Deux tickets différents avec une intervention exploitable sont requis. Une étude de plus de 250 solutions utilisables s’arrête sans publier de résultat incomplet. Les répétitions identiques sont comptées une fois par ticket. Les phrases les plus citées sont prioritaires, puis les plus récentes. Limites de 200 fiches et 16 Mio pour le registre chiffré. Aucun effacement automatique des décisions.

## Valider une réponse

- Dans **Fiches et état de l’étude**, relever le numéro de fiche. **Relire une fiche** affiche les gestes, signes, causes et contrôles accompagnés des numéros des tickets sources. Le technicien reste responsable de vérifier les noms et éléments sensibles. Le filtre de confidentialité est indicatif.
- Choisir une décision juste après la relecture. **Corriger et valider** préremplit la fiche. Conserver la première ligne et le libellé de chaque ligne. Les corrections gardent la trace de leur origine lorsqu’il y a un recoupement lexical suffisant. Huit lignes maximum par rubrique, 500 unités UTF-16 par ligne et au moins un geste. Un refus du sujet interdit une nouvelle proposition. Un changement de version ou de droits empêche une décision sur un état périmé.
- **Réponse sur fiches validées** interroge le sujet et les signes, et fournit jusqu’à trois extraits avec leur référence. Un ticket modifié, rouvert ou en conflit retire sa fiche des réponses.
- **Signaler un échec** prend le numéro de fiche et l’identifiant de conversation séparés par un point-virgule. Un doublon ne compte pas. Deux conversations différentes provoquent le retrait. Pour revenir sur un échec, ajouter son reçu comme troisième champ dans **Annuler un échec**. Un reçu déjà utilisé, associé à une autre conversation, antérieur à une nouvelle décision ou portant sur une source périmée est refusé. Seules les empreintes des identifiants de conversation et des reçus sont conservées.

## Contrôles sur données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/StudyReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/study.json"
if ((Get-FileHash "$dir/study.json").Hash -ne (Get-FileHash rust/parity/study.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La référence 6.3.1 produit les 384 combinaisons de disponibilité, deux notes synthétiques, une fiche assemblée, une correction, cinq cas de longueur et de saisie, puis 19 étapes avec réouverture du magasin SQLite. La comparaison porte sur les statuts, motifs, décisions acceptées ou refusées, autorisation au repos, refus du sujet et texte des réponses. Les identifiants aléatoires et les dates exactes sont exclus.

L’annulation par reçu appartient à la branche de travail après 6.3.1. Le premier essai de la sonde a confirmé son absence dans la référence épinglée. Les contrôles Rust séparés vérifient les reçus, les révocations et la concurrence. La comparaison a aussi montré que 6.3.1 conserve le motif de retrait après deux échecs même lors d’un remplacement. Rust préserve ce motif et invalide les reçus pour éviter une réactivation.

Les essais Rust sur la bibliothèque utilisent onze tickets avec suspension, réouverture, contrôle du profil et de la version, puis réouverture d’un ticket résolu. Le parcours de bureau vérifie le refus des quinze commandes en démonstration. Sous profil demandeur, le premier essai attendait un message du volet. Le garde commun coupe la connexion avant même que le volet puisse afficher ce message. Le contrôle vérifie désormais le retour à Lecture, la fermeture du navigateur, les champs vides, le statut de refus et le rejet direct de chaque commande. La saisie interactive d’une relecture avec des droits réels et une transition physique sur batterie restent à vérifier.

## Périmètre restant

Les six opérations restent partielles. Le choix automatique de nouveaux sujets, les questions sans réponse, l’extraction par modèle, le rapprochement linguistique étendu, les mesures d’examen par sujet, la recherche intégrée au dialogue général et l’import de l’ancien registre restent à traiter. Les sources reposent sur la solution unique et la description disponibles, sans synthèse des suivis et tâches. La minuterie dépend du volet ouvert. Aucune tâche système ne tourne hors de la fenêtre.
