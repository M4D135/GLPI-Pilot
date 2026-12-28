# Banc sur les solutions de la bibliothèque

Dans Assistant, le technicien choisit « Banc • historique des solutions » ou « Banc • examen sur les tickets résolus ». Il démarre le passage, avance question par question et le termine pour lire la synthèse. Le site et le rôle délimitent le jeu. Une modification de la bibliothèque pendant le passage interdit de poursuivre sur cet instantané. Le lecteur de la bibliothèque traite uniquement les révisions reçues, complètes, résolues ou closes, confirmées, sans conflit ni proposition en attente. Il exige une seule solution publique de 500 caractères UTF-16 au plus et refuse les fiches avec des passages masqués.

- L’historique répartit une sélection de 200 questions au plus entre les catégories et les dates de dernière modification. Le titre est débarrassé des références usuelles. La citation du ticket attendu est vérifiée. Le ticket d’origine peut être retrouvé dans ce mode.
- L’examen accepte un nombre de questions et un numéro de jeu, par exemple `20;1`. Une question part de la description et, si elle est trop courte, du titre. Le corrigé contient les mots distinctifs de la solution. La recherche écarte les numéros égaux ou supérieurs au numéro de la question ainsi que les copies détectées dans les 30 numéros précédents, avant de charger leurs fiches. Le moteur classe les fiches admissibles avec les termes de la question dans le titre et la description. Il cite une solution publique ou s’abstient. Le corrigé et les précédents attendus servent uniquement au tirage et à la notation.
- Le texte des questions, les solutions et les numéros de tickets restent privés. Le bilan JSON du banc contient les étapes et évaluations, les nombres de sources ou de précédents, les verdicts et les rangs. Une fuite détectée annule la question. Un bilan partiel porte sur les questions déjà traitées.

## Comparaisons

La sonde utilise le code C# épinglé, onze entrées historiques, six quotas, huit textes, sept tickets pour cinq tirages et douze traces de notation, dont quatre annulées. Les tests comparent les identifiants, textes, copies, précédents, scores, causes, verdicts et totaux. Une première version de la sonde omettait les indicateurs internes de refus, échec et délai. Leur projection explicite évite de les remplacer par des valeurs par défaut. La base redb de test contient uniquement des exemples fictifs. La fenêtre vérifie les refus sur bibliothèque vide, un compte invalide et le retour au jeu de démarrage.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/PaperReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/paper.json"
if ((Get-FileHash "$dir/paper.json").Hash -ne (Get-FileHash rust/parity/paper.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Il s’agit de la recherche lexicale locale Rust. Les règles de mots et de clôtures apprises, la qualification des questions, les sources multiples, les citations libres du modèle et la recherche en ligne ne sont pas toutes reproduites. La mesure ne qualifie ni le modèle génératif ni OpenCode. La sélection est limitée à 25 000 fiches admissibles et 16 Mio de contenu utile avant refus. Les passages avancent manuellement. Les attentes libres des JSON importés et le format complet d’échange du rapport historique restent à qualifier. Les essais du client avec modèle local valident aussi ses autres parcours. Ils n’impliquent aucune génération sur les tickets de production.
