# Synthèses locales et brouillons de requêtes

## Sur une liste importée

Ouvrir une liste de tickets dans **Listes locales et simulations** avec un profil technique. Vérifier les correspondances de colonnes, puis choisir les lignes par recherche ou par panier. La synthèse reste désactivée tant qu’une simulation est ouverte.

- **Synthèse • réglages** affiche le profil du compte Windows. Le moteur local est sélectionné initialement avec une limite de 50 tickets et un délai de 90 secondes. Pour enregistrer une modification, garder le numéro de révision dans le champ proposé. La limite va de 1 à 200 tickets et le délai de 10 à 180 secondes. Le profil est chiffré par DPAPI et exclu du partage. Une destination compatible peut être enregistrée sans clé. Seul le calcul local est disponible. La sélection du fournisseur compatible bloque le calcul et ne déclenche aucun envoi.
- Dans **Synthèse • préparer sur la sélection**, saisir par exemple `synthèse par catégorie`, `résumé par statut` ou `synthèse par priorité;41,42` pour limiter les numéros. Le champ ID et le rôle demandé doivent être identifiés. Le rapprochement des identifiants porte sur le fichier entier. Un doublon hors sélection suffit à rendre la ligne ambiguë. La sélection n’est jamais étendue automatiquement aux identifiants absents.
- Vérifier les données préparées et les exclusions. Chaque ticket contient son numéro normalisé, le numéro de ligne interne à partir de zéro, et les valeurs brutes de l’identifiant et du champ retenu. Les valeurs sont limitées à 1 000 unités UTF-16 sans couper de paire de substitution. Une préparation dépassant 256 Kio est refusée.
- **Calculer avec citations** consomme la préparation. La demande doit être identique et avoir moins de cinq minutes. Un changement de liste, de filtre, de panier ou de correspondances invalide la préparation. Les 30 premiers groupes par effectif puis par valeur ordinale sont accompagnés des citations exactes, avec le numéro de chaque ticket. Le délai configuré est contrôlé à la restitution du calcul local. Le bouton d’annulation retire la préparation.
- Les limites de la sélection sont indiquées avec la synthèse. Aucune valeur n’est extrapolée au reste de GLPI.

## Sur la page de tickets ouverte

Dans **Assistant • analyse**, préparer par exemple `tickets en attente par statut`. Le brouillon affiche la base, le calcul, les conditions combinées par ET et les regroupements. La demande est consommée par **Calculer**. Le contrôle porte sur le texte saisi, la génération de la page et l’empreinte des colonnes et des cellules en mémoire. Aucun script généré ne s’exécute et aucune requête n’est enregistrée dans le catalogue.

## Comparaisons avec la 6.3.1

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/SynthesisReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/synthesis.json"
if ((Get-FileHash "$dir/synthesis.json").Hash -ne (Get-FileHash rust/parity/synthesis.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde compare quinze décisions de configuration et les réglages relus après chaque tentative. Les douze demandes locales couvrent sept résultats et cinq refus, dont les identifiants absents, invalides, répétés et limités au périmètre, le statut, le titre, la priorité et la catégorie. Les tests comparent chaque champ préparé, le texte des constats, les limites et les citations. Les contrôles Rust ajoutent la péremption, la modification de profil, l’accès insuffisant et la limite de trente groupes.

Sur onze brouillons, dix concordent sur le fond ou le refus. Pour `nombre distinct de « Titre » des tickets`, la référence cherche les espaces autour du nom de colonne et refuse la demande. Le client Rust accepte aussi ce libellé, comme dans les exemples d’aide existants, et distingue les espaces d’une valeur littérale. La demande sans espaces `nombre distinct de «Titre» des tickets` concorde. Les libellés de présentation et les explications ne sont pas comparés pixel par pixel.

Le parcours Windows couvre l’aperçu d’un seul ticket, le contrôle d’une citation, les refus après changement de demande ou de sélection, l’annulation et la présentation du brouillon avant le calcul sur la page. L’intégration des sources en ligne à cette synthèse, la grammaire complète des requêtes, les fournisseurs distants, la gestion de leurs clés et la transformation du brouillon en requête enregistrée restent à qualifier.
