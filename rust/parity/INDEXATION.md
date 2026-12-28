# Collecte ciblée, recherche et solutions sur Windows

Les essais emploient des tickets fictifs. L’interface de test n’accède à aucun serveur GLPI.

## Parcours du technicien

1. Dans la collecte, choisir **Collecter les titres seuls**. La seconde lecture doit confirmer la liste entière avant de choisir des tickets. Dans **Sélection**, consulter les valeurs des colonnes puis prévisualiser. Par exemple, `VPN;2025-01-01;2025-01-31` sélectionne les titres de janvier. La colonne de date par défaut est celle de création. Le cinquième champ accepte `updated`.
2. Consulter la liste des tickets ou les fiches restantes. Lancer la lecture des conversations de la sélection. Les conversations déjà présentes dans cette session sont conservées. La dernière vérification porte aussi sur les titres hors sélection. Un changement du contexte ou de la liste invalide le relevé. Le journal conserve les 200 derniers événements en mémoire. La reprise d’une sélection ne survit pas à la fermeture.
3. Dans **Bibliothèque**, commencer par recevoir les révisions d’une source autorisée. Le relevé du navigateur et la réplique locale sont distincts. Aucune proposition en attente n’est publiée par la recherche. L’inventaire affiche 50 lignes à partir du décalage demandé.
4. Sous **Index**, choisir **Construire ou remplacer** et confirmer. Par exemple, `closed;imprimante;2026-10-19;2026-10-19;materiel` porte sur le titre, le statut, la date d’ouverture et la catégorie. Un lot de 128 fiches au plus est enregistré avec son point de reprise dans une seule transaction redb, sous protection DPAPI. Pause puis reprise restent possibles sur la même révision et le même profil. Le délai optionnel entre lots locaux va de 1 000 à 60 000 ms.
5. Pour chercher, saisir par exemple `écran bleu;2026-10-20;2026-10-20`. Après présélection lexicale, le lecteur vérifie les mots et la date dans le même passage. Les résultats d’un index interrompu ne couvrent que ses lots validés. Un changement de révision exige une nouvelle construction. L’ouverture du ticket requiert une connexion au même site.
6. **Précédents résolus** accepte un numéro de référence et un symptôme facultatif. Le classement retient au plus huit résultats parmi cent candidats. Une fiche résolue ou close sans conflit doit avoir des détails confirmés. Un statut résolu ne prouve pas l’efficacité de la solution.
7. **Interroger une solution** attend un numéro suivi d’un point-virgule et d’une question. Seuls les profils techniques peuvent confirmer l’aperçu. Une fiche limitée, avec élément masqué ou sans solution publique unique de 500 caractères maximum est refusée. Le moteur local reçoit le titre, la question et cette solution par canal Windows en mémoire. L’écran affiche la source, la révision et la solution originale. Aucune commande ne peut être exécutée à partir de la réponse.

Les fonctions restent partielles. Les vecteurs sémantiques, le calendrier d’indexation automatique, les files multiples persistantes, la recherche IA sur plusieurs documents, le parcours complet OpenCode et la fidélité graphique à l’application originale restent à qualifier ou à porter.

## Reproduire sur des données fictives

Avec Git, .NET 10 et Rust sur Windows, extraire le code publié dans un dossier de test séparé. La sonde de test est le seul point d’entrée du projet AssistantChecks isolé.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/IndexReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/index.json"
if ((Get-FileHash "$dir/index.json").Hash -ne (Get-FileHash rust/parity/index.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le premier test `reference_631_index_filter_id_and_pacing` compare 12 filtres, 7 numéros et 5 délais. Le deuxième, `reference_631_collection_selection`, compare 10 sélections avec leurs refus. Le troisième, `reference_631_confirmed_precedents`, compare cinq classements calculés par la référence sur SQLite. Ces 39 cas concernent cinq opérations. Ils ne mesurent ni la pertinence générale du modèle ni l’équivalence de tout le protocole.

Pour la fenêtre, suivre la construction et le contrôle interactif décrits dans `rust/README.md`. Attendre les lignes `titles only preview targeted conversation full recheck no POST ok`, `library immediate warning before lookup and model ok` et le `PASS` final. Avec le pack complet et `-WithAssistant`, vérifier aussi `local solution generation revision and original no POST ok`. Cet essai injecte une source synthétique après le contrôle OCR. La sélection des pièces et les refus de droits sont testés séparément. La boîte d’accord humaine et le texte généré ne sont pas comparés à la fenêtre historique.
