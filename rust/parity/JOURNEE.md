# Journée, passations et modèles

## Parcours Windows

Dans **Techniciens • répartition**, afficher le périmètre et choisir son identité locale à l’aide du numéro de révision. La journée joint les identifiants du relevé vérifié à la file, aux épingles et aux rappels du même site. Les notes et le texte des copies ne participent pas à la jointure. Exemple de recherche avec pagination, `jour;réseau;1`. La relève filtre les tickets actifs du technicien ou suivis localement et présente les échéances connues jusqu’à 72 heures.

La détection de pannes possibles exige un service et une date d’ouverture explicites. Elle rapproche trois tickets distincts ou plus sur un même service et lieu. La borne d’une heure est incluse. Les dates sans heure constituent un groupe séparé pour le jour du relevé. Chaque ticket contribue une seule fois à chaque symptôme, même si sa description le répète. Les résultats restent des hypothèses. Les descriptions proviennent de la colonne de liste et restent en mémoire.

Dans **Dossiers locaux**, conserver la fiche puis saisir son numéro en haut de la fenêtre.

- Pour créer un modèle, saisir son nom puis une tâche par ligne. Le même nom remplace le modèle. Les noms distinguent les majuscules. Le retrait d’un modèle préserve les tâches déjà appliquées.
- Pour appliquer un modèle, saisir son nom. Pour cocher ou retirer une tâche, saisir son rang à partir de 1. La passation de la copie locale inclut les notes et les tâches privées. Le brouillon et le contenu brut de la copie sont exclus.
- Pour effacer un brouillon, confirmer son remplacement par une saisie vide. Le texte comporte au plus 20 000 unités UTF-16 avant nettoyage. La copie du brouillon exige une seconde lecture du dossier après confirmation. Dans le volet de lecture, **Ctrl+Maj+C** propose de copier tout le texte affiché. La copie utilise les options Windows qui désactivent l’historique et l’itinérance pour ce contenu.

## Qualification isolée

Les références sont générées avec le code C# à la révision indiquée ci-dessous. Refaire le contrôle dans un répertoire temporaire distinct pour `ChecklistReference` et `checklist.json` en remplaçant les deux noms correspondants. Les tests comparent les trois textes de passation hors ligne, les dix cas de validation du brouillon et les valeurs initiales et états après quarante opérations de modèles. Le scénario de bureau Windows utilise des dossiers fictifs, simule la confirmation pour les modifications isolées et annule toujours la publication vers le presse-papiers du poste.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/HandoverReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/handover.json"
if ((Get-FileHash "$dir/handover.json").Hash -ne (Get-FileHash rust/parity/handover.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Périmètre

Les modèles sont stockés sous chiffrement Windows par site. Les dossiers existants sans tâches restent lisibles. Cette fonctionnalité locale ne migre aucun fichier personnel C#. La passation d’une copie et la synthèse d’une fiche ouverte sont deux parcours distincts. Restent notamment les reports, les corrections du responsable de l’attente, les profils métiers complets, la pagination des sections historiques et la comparaison visuelle des écrans d’origine. Les heures locales ambiguës sont exclues des échéances. La recherche d’incidents ne confirme aucune panne et les égalités de fréquence peuvent être ordonnées différemment. La copie effective vers le presse-papiers de l’utilisateur n’est pas exercée pendant les essais automatisés.
