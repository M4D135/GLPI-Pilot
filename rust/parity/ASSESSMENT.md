# Épreuve locale de l’assistant

Le volet **Assistant** distingue le journal manuel, le banc de questions et les commandes **Épreuve**. Elles sont réservées au technicien ou à l’administrateur. Le site choisi détermine la bibliothèque et l’espace privé. Il est possible de travailler hors ligne.

- **Démarrer** accepte `courte` ou `complete`. Le tirage mélange jusqu’à 8 ou 30 exercices sur des tickets résolus, 3 ou 10 problèmes inventés et 7 scénarios. Sans solution publique exploitable, seuls les deux derniers groupes sont joués. Les demandes et leurs réponses restent locales.
- Le lecteur écarte le ticket de départ, ses copies et les tickets plus récents avant la recherche de précédents. Les scénarios et les problèmes fictifs passent par le moteur de fiches. Le second tour demandeur change de profil dans un assistant éphémère. Le diagnostic reste privé.
- **Suspendre** conserve les réponses déjà enregistrées. Changer de volet interrompt aussi la progression. **Reprendre** vérifie la version du moteur, le site, la bibliothèque et les questions avant de passer à la première réponse manquante. **Terminer** clôt même une série incomplète.
- **Question et réponse** prend un identifiant comme `S01`. Pour **Corriger**, saisir par exemple `5;S01;partiel`. Les valeurs sont `reussi`, `partiel` ou `echec`. Un dernier champ vide restaure le calcul. Une correction ne déclenche aucun apprentissage.
- **Rapport** affiche un JSON local à vocabulaire fermé. Il exclut les noms, textes, adresses et numéros de tickets. **Copier** et **Enregistrer** relisent la révision du rapport déjà affiché avant confirmation. Toute correction exige un nouvel affichage. Un export sur disque local demande un nouveau nom de fichier JSON.
- **Effacer** demande la révision et une confirmation. Seules les séries du site sont concernées. Le journal d’essais manuel et les exports déjà enregistrés sont conservés. Le stockage privé DPAPI conserve jusqu’à deux séries par site.

## Comparaisons

La sonde 6.3.1 reproduit les deux tirages sur une bibliothèque vide, 40 jeux de réponses fictives, 160 combinaisons de correction et les totaux de deux groupes du rapport historique. Les tests Windows ajoutent les contrôles d’accès, les changements de révision, le stockage protégé et le tirage sur des tickets fictifs. Lors du premier essai, le site de la bibliothèque ne correspondait pas au site des données d’essai. La protection a refusé la lecture. Le test utilise désormais leur installation commune.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/AssessmentReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/assessment.json"
if ((Get-FileHash "$dir/assessment.json").Hash -ne (Get-FileHash rust/parity/assessment.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Le rapport `glpi-epreuve-locale/1` est une projection, sans les mesures de la machine, le détail des temps, les pannes de composants ni la comparaison complète par question. Les contrôles de bureau n’écrivent ni dans le presse-papiers ni dans le dossier d’export. La mesure porte sur les fiches et les précédents locaux. Elle n’évalue pas encore la génération par modèle, la recherche vectorielle, le reclassement, la continuité complète des dialogues ni la consultation GLPI en ligne. L’exécution avance entre les commandes de la fenêtre. Une recherche de précédent déjà engagée termine la question avant la suspension.
