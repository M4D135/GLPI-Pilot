# Essais Relais sur le poste

## Journal privé

Le profil technicien ou administrateur peut ouvrir un essai manuel dans le panneau de l’assistant. Le journal reste distinct des conversations et du vocabulaire. Il conserve uniquement les textes saisis pour l’essai. Aucun apprentissage ni enregistrement automatique de réponse. Utiliser des exemples fictifs, sans données personnelles ou secrets.

- Afficher l’état du journal du site et noter sa révision. Pour démarrer au premier usage, saisir `0;Essai fictif`. La révision change à chaque modification.
- Ajouter une question avec `1;Mon clavier est en QWERTY`. Pour reprendre cette question, saisir l’identifiant affiché puis `;1`. Le texte peut être relu avant de choisir une commande locale. Aucun lancement automatique.
- Pour évaluer ou corriger, saisir par exemple `2;1;incomplete;42;Vérifier la solution`. Le dernier avis l’emporte. Le numéro du ticket est facultatif. Le journal manuel ne vérifie pas sa présence dans la bibliothèque.
- Pour arrêter, saisir la révision courante. Une fois l’essai terminé, son identifiant suffit pour lire le bilan privé. Le retrait exige la révision, l’identifiant complet et une confirmation. Les exports restent indépendants.

Les essais sont isolés par site et compte Windows sous DPAPI. Un seul peut être ouvert dans le même journal. Au-delà de 12 heures, plus aucune question ni évaluation n’est acceptée. L’opérateur peut encore clore l’essai. La 300e question clôt le journal. Le registre comporte au plus 50 essais et 4 Mio de données. Le rapport partageable est limité à des compteurs et à des codes d’avis. Le fichier privé pour rejouer les questions comporte en clair les 200 premières questions et les tickets attendus. Les deux exports demandent un chemin local libre et une confirmation.

## Banc hors ligne

Charger les quinze questions de démarrage ou un fichier JSON du banc, puis démarrer sur le jeu entier ou sur le rang d’une question autonome. Avancer manuellement. Les suites réutilisent l’assistant isolé de la question précédente. Une question exigeant une lecture directe de GLPI est signalée comme ignorée. Terminer le passage pour pouvoir exporter les états de traitement. Le bilan de ces deux modes ne mesure pas la justesse des réponses. Le [banc sur tickets résolus](PAPER.md) propose des modes distincts avec notation.

Le jeu chargé, les réponses et le bilan restent en mémoire jusqu’au remplacement, à la déconnexion ou à la fermeture de l’application. Le banc exerce ici la recherche sur fiches locales. Les interrogations GLPI en direct, les archives ZIP, la calibration, le chronométrage détaillé par composant, la notation des attentes arbitraires du JSON ne sont pas couverts. Le lecteur de JSON strict ne reprend pas les extensions avec commentaires et virgules finales.

## Référence et reproduction

La sonde `TrialReference` utilise le lecteur C# du journal de la 6.3.1 avec quatre questions fictives. Trois états comparent les cinq compteurs, les indicateurs de clôture et de confidentialité et le JSON de reprise. Le test Rust relit aussi ce JSON avec le lecteur du banc. La sonde `BankReference` compare l’empreinte des octets du modèle Windows et dix-neuf cas d’acceptation ou de rejet. Les quinze questions intégrées proviennent de la constante `RelaisBench.StarterQuestions` du dépôt de référence. Le fichier source `portal/src/starter.json` est enregistré avec fins de ligne LF. L’export restitue CRLF après la dernière ligne pour reproduire exactement la sortie de référence sur le HP.

Lancer depuis la racine du dépôt puis refaire le contrôle dans un répertoire temporaire distinct en remplaçant `TrialReference` par `BankReference` et `trial.json` par `bank.json`.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/TrialReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/trial.json"
if ((Get-FileHash "$dir/trial.json").Hash -ne (Get-FileHash rust/parity/trial.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
