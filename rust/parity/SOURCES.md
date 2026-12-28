# Sources du client Windows

Dans **Sources GLPI**, consulter la révision du catalogue avant d’agir. Ce panneau est disponible au technicien et à l’administrateur. Son fichier est privé au compte Windows et protégé par DPAPI. Il ne contient pas la session WebView2. Seuls les répertoires d’installation HTTPS sont acceptés. Une recherche, un fragment, un formulaire, des paramètres ou un identifiant dans l’autorité sont refusés.

- Pour une nouvelle entrée, choisir **Enregistrer** puis saisir par exemple `0;;Support;https://exemple.invalid/glpi/;200;100000`. Les deux derniers champs sont les plafonds de pages et de tickets. Ajouter un total prévu en dernier champ si nécessaire. Pour modifier, indiquer l’identifiant entre les deux premiers points-virgules. Le plafond de cent sources s’applique aux créations.
- **Capturer** part du site courant et reprend les limites de la source sélectionnée sur ce site ou les valeurs par défaut. Saisir par exemple `1;;Support`. Pour recapturer, mettre l’identifiant existant après la révision. Cette action sélectionne le profil capturé.
- **Sélectionner** reprend la ligne `révision;identifiant` de la liste quand la fenêtre est déconnectée. Le bouton Connexion reste nécessaire. La sélection ne change pas l’adresse d’une session existante. Modifier l’adresse d’une entrée active la désélectionne.
- **Retirer** supprime le raccourci et retire sa sélection s’il était actif. L’adresse actuellement affichée, les copies, les tickets et la configuration de l’installation sont conservés.
- **Régler la collecte** accepte par exemple `2;identifiant;5;500;219`. Les deux bornes sont obligatoires. L’absence de total désactive ce contrôle supplémentaire. La prochaine collecte de ce répertoire doit respecter les valeurs présentées au départ. Chaque parcours de l’index repart à la première page, y compris la relecture. Le programme interrompt le relevé si le nombre annoncé ou observé, ou une pagination encore ouverte à la limite, le rend incompatible avec les réglages.

La [sélection pour la campagne](NAVIGATION.md) est enregistrée séparément de la source active.

## Cas de référence

La sonde 6.3.1 normalise cinq profils fictifs et applique leurs réglages. Le test Rust compare les noms et adresses, puis l’identifiant et les limites appliquées pour quatre entrées admissibles. Le cinquième nom vide est refusé pour enregistrement. Les tests natifs vérifient le plafond, les révisions, la sélection, la désélection, le refus après changement de rôle et la relecture du fichier privé. La fenêtre de simulation contrôle l’interdiction du catalogue réel.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/SourcesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/sources.json"
if ((Get-FileHash "$dir/sources.json").Hash -ne (Get-FileHash rust/parity/sources.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Le client conserve son navigateur Windows et sa lecture paginée. Les URL de recherches enregistrées, la configuration par sélecteurs, les requêtes de l’espace, l’exécution des campagnes, les exports automatiques et la récupération des profils du logiciel historique restent à traiter. Les sources créées ici sont locales. Le plafond général de 100 000 tickets et de 64 Mio du lecteur natif reste en vigueur. Aucune connexion externe n’est nécessaire aux essais.
