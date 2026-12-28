# Lecture détaillée de la fiche ouverte

Dans Dossiers locaux, les commandes Lecture utilisent la dernière fiche relue dans cette fenêtre. Il faut un profil technique, une installation identique et un ticket toujours ouvert. Le lecteur ne soumet aucun formulaire. Les coordonnées commencent à 1. Les commandes de consultation ne créent aucune copie de ticket.

1. Choisir **Rubriques et code** puis reprendre le code de douze caractères indiqué avec le numéro de la rubrique. Pour les exemples suivants, remplacer `CODE` par ce code.
2. **Filtrer une rubrique** accepte `CODE;1;1;50;réseau;Suivi;Élodie;2026-12-01;2026-12-31;4`. La dernière valeur cible la ligne d’origine 4 après filtrage. Les paramètres après la rubrique sont facultatifs. Les filtres de type, d’auteur et de période concernent la chronologie. Les dates non reconnues sont comptées lorsqu’une période est demandée.
3. **Cellule complète** accepte par exemple `CODE;1;4;3`. La rubrique, la ligne et la colonne doivent exister dans cette lecture. L’aperçu limite chaque cellule à 12 000 caractères UTF-16 sans couper une paire de substituts. La cellule complète affiche son texte d’origine.
4. **Rechercher dans la fiche** accepte le texte seul. Le moteur interroge le nom des rubriques et chaque cellule et rend les coordonnées d’origine, dans la limite de 2 000 lignes. L’aperçu de chaque résultat est limité à 6 000 caractères UTF-16. Un affichage global supérieur à 2 Mio demande de réduire le filtre.
5. **Documents ou relations** accepte `CODE;document;1;50` ou `CODE;relation;1;50`. La liste reprend les cent premières références autorisées dans la fiche. Les liens non validés ne sont pas affichés. L’ouverture et le téléchargement restent des commandes distinctes.
6. **Échéances et attentes** affiche les éléments explicitement observés. Une échéance affichée illisible n’est pas remplacée par une fin planifiée. Les comparaisons utilisent l’heure locale Windows de lecture. Les états inconnus sont signalés.
7. **Mémoriser ma position** accepte le même formulaire que la rubrique. La confirmation enregistre la page et les filtres privés sous DPAPI par site, compte Windows et ticket. **Reprendre ma position** relit la page si le contenu des rubriques correspond. La reprise n’exige pas l’ancien code, qui reste obligatoire pour consulter une cellule, une page ou une liste de liens.

## Vérification

Sur données fictives, la sonde 6.3.1 compare douze recherches, douze combinaisons de filtres et dates, sept décisions de tâche, six validations et six liens. Les tests natifs vérifient également une cellule longue, une paire de substituts, la position, les versions périmées, les refus de droits et les changements de site. Le contrôle de bureau utilise les boutons de la fiche fictive et annule l’écriture de position.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ReadingReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/reading.json"
if ((Get-FileHash "$dir/reading.json").Hash -ne (Get-FileHash rust/parity/reading.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Le travail porte sur les rubriques visibles de la fiche active. Les onglets absents, la surbrillance des différences, le dernier échange par rôle, l’ensemble des observations de tableaux, les positions de défilement et la migration des dossiers historiques ne sont pas couverts. La page enregistrée est limitée aux vingt et une premières pages conformément aux bornes de la référence. L’état de lecture est séparé du dossier privé. La comparaison croisée ne certifie pas les contrôles de la fenêtre C# ni son rendu.
