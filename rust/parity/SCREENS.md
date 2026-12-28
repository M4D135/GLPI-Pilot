# Déplacer la fenêtre et protéger la saisie

Dans le menu système de GLPI-Pilot, accessible par **Alt + Espace**, choisir **Déplacer vers un écran…**. Le menu temporaire indique le nom de chaque écran, la taille utile et le moniteur principal. L’écran courant est coché. Un choix restaure la fenêtre en mode normal puis ajuste sa position. En cas de changement de moniteur, de résolution ou de zone utile entre les deux lectures, rouvrir le menu.

Seule la fenêtre de GLPI-Pilot peut être déplacée. Aucun accès au bureau d’une autre application. À la fermeture normale, le client enregistre sous DPAPI son moniteur, son rectangle normal et son état agrandi. À la réouverture, une intersection valide prime sur le moniteur enregistré. À défaut le client essaie le moniteur enregistré, le principal puis le premier disponible. Un réglage illisible ne bloque pas le démarrage.

La lecture programmée est différée tant que le curseur reste dans un champ de saisie natif ou que la zone de travail est modifiée. Une fermeture demandée pendant une sauvegarde de guide, une tâche de fichier, un téléchargement ou une synchronisation est différée. Sinon le client demande confirmation avant d’abandonner une saisie modifiée, une session de travail locale ou une collecte en cours. Un refus laisse la fenêtre ouverte. Le client ne sauvegarde pas automatiquement le texte libre dans le fichier de placement.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
& .\tests\ScreensReference\Prepare.ps1 -Reference $dir
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/screens.json"
if ((Get-FileHash "$dir/screens.json").Hash -ne (Get-FileHash rust/parity/screens.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le script contrôle l’empreinte de MainForm.cs dans l’archive temporaire et incorpore sa méthode Fit sans réécriture au banc de comparaison. Les 72 vecteurs combinent six zones de travail et douze rectangles de fenêtre. La comparaison porte sur les quatre coordonnées de chaque résultat. Les tests Rust couvrent aussi les moniteurs débranchés, une configuration déplacée et une liste vide.

Le contrôle interactif sur le HP énumère les moniteurs du bureau, rejette un écran devenu indisponible, replace uniquement la fenêtre de test sur son propre écran puis relit son fichier de placement chiffré isolé. Le nombre d’écrans est consigné dans portal-check.txt. Le scénario d’horaires force une modification d’éditeur, vérifie le report de la lecture et les deux réponses possibles à la fermeture avant d’autoriser la répétition.

Les contrôles ne reproduisent pas un branchement physique à chaud, un déplacement entre deux écrans de DPI différents ni les interactions réelles avec le menu et la boîte de confirmation. Les dimensions minimales du client natif restent pilotées par Windows et le DPI. La protection de fermeture est synchrone. La négociation asynchrone de la version Web, ses enregistrements automatiques et ses services d’arrière-plan restent à qualifier.
