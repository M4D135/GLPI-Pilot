# Horaires et recettes de collecte sous Windows

## Réglages du poste

1. Dans **Sources GLPI**, choisir **Planification • consulter et préparer** et cliquer sur **Appliquer**. Le panneau affiche les réglages. La zone de saisie contient leur version modifiable précédée de la révision du catalogue. On peut aussi préparer un exemple limité aux titres, conversations, contrôles de qualité et alertes.
2. Modifier le JSON si nécessaire, en gardant la révision et le point-virgule. Les horaires fixes de `fixedTimes` utilisent le format `HH:mm` sur 24 heures. Les jours de `weekDays` vont de 1 pour lundi à 7 pour dimanche. Un horaire vide utilise l’intervalle en minutes, y compris les jours non cochés, comme dans la version 6.3.1.
3. Choisir **Planification • enregistrer** et vérifier la confirmation. Le client contrôle de nouveau le profil, la révision et la saisie. Les valeurs sont conservées dans le même catalogue privé chiffré que les sources. Aucune exécution ne démarre à la sauvegarde.

## Utilisation

- **Lancer la recette** demande confirmation avant la lecture. Elle contrôle l’entité et le profil, compare les deux passages sur la liste, puis applique dans l’ordre les étapes actives. Les étapes disponibles sont `extract`, `quality`, `archive` en mémoire et `alerts` sur le relevé courant. Les conditions `always`, `complete` et `incomplete` et le minimum de lignes portent sur chaque étape. Un export ou enrichissement actif non pris en charge empêche de lancer la recette entière. Les réglages historiques peuvent être enregistrés même avec ces étapes.
- **Surveiller ce relevé** nécessite `scheduledExtraction`, une collecte vérifiée dans la session et aucune tournée en attente d’enregistrement. La fenêtre demande confirmation. Le mode recette a priorité. Le mode campagne sans recette est refusé. Un intervalle repart de la fin de la lecture précédente. Les horaires fixes s’interprètent dans le fuseau Windows. Une heure inexistante est sautée. En cas d’heure double, le calcul privilégie l’heure standard comme la référence. Les rappels du calendrier continuent de refuser les heures ambiguës.
- Les déclenchements attendent le premier plan et la sortie des heures silencieuses. Une commande manuelle suspend les prochains départs. Le bouton **Suspendre** conserve le relevé. **Arrêter** pendant une collecte ferme la session privée. Les modifications du profil, de la page ou de la révision empêchent un nouveau lancement. Aucun mécanisme de connexion, service, tâche système, envoi au serveur ou export automatique n’est créé par la planification.

## Qualification ciblée

Les 32 exemples synthétiques de la référence comprennent 10 configurations acceptées et 22 refus. Les comparaisons portent sur les réglages normalisés, les messages d’erreur, les deux transitions d’heure de Paris en 2026, le calcul de la prochaine échéance et les décisions de recette pour deux états de complétude et trois volumes. Le premier essai a identifié une apostrophe incorrecte dans le message de refus d’une étape. Le test exige maintenant l’égalité exacte. Les contrôles Windows vérifient également le stockage protégé, les rôles et la révision. Le premier parcours échouait à la consultation du relevé 1 car le scénario n’avait archivé que le second. Le parcours corrigé archive les deux lectures et vérifie leur ordre, les deux détails et les filtres de statut. La simulation de bureau force une seule échéance après avoir vérifié l’absence de départ prématuré, répète la lecture et vérifie le réarmement et la suspension sans POST.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/AutomationReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/automation.json"
if ((Get-FileHash "$dir/automation.json").Hash -ne (Get-FileHash rust/parity/automation.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

L’exécution est bornée à la fenêtre et au contexte vérifié. La reconnexion, les actions SSO, les services, la collecte au démarrage, le pilotage des campagnes, la reprise après erreur et le journal de santé multisource restent distincts. Les étapes d’export vers un dossier et d’enrichissement géographique de la recette restent à porter. La simulation utilise une politique synthétique. Le premier plan réel et la durée d’attente d’un intervalle complet ne sont pas chronométrés.
