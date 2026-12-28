# Profils des deux chats

## Voir son contexte et le modifier

Dans le client Windows, **Profils et moteur** permet de vérifier le profil appliqué sur le site sélectionné. Le profil demandeur affiche le contexte commun et ses propres préférences. Le personnel technique peut aussi lire et modifier la configuration des deux chats dans **Assistant**.

1. Choisir « Relais • charger les deux chats » et afficher le formulaire. Le champ `mainContext` est commun aux deux publics. Il est donc visible par le demandeur. Conserver les informations internes dans le seul champ `technical`. Ne pas saisir de secrets.
2. Modifier les champs `name`, `context` et `rules` de `technical` ou de `user` sans changer la révision. Les limites sont de 4 000 unités UTF-16 pour le contexte commun, 80 pour chaque nom et 3 000 pour chacun des contextes et règlements. Les deux noms sont obligatoires. La révision, le site, le rôle et la configuration chargée sont vérifiés avant validation.
3. Choisir « Relais • enregistrer les deux chats » puis vérifier le périmètre et confirmer. Le client remplace le fichier protégé de manière atomique, incrémente sa révision et vide le dialogue courant. Le verrouillage du poste, le profil demandeur et la simulation bloquent l’enregistrement par ce formulaire. Le site et le compte Windows délimitent le réglage. Les formulaires techniques de la précédente version native n’écrasent ni le profil demandeur ni le contexte commun.

Pour chaque génération sur fiche, le client fige le contexte commun et uniquement le profil actif. Les questions sensibles et urgentes passent toujours par le traitement prioritaire. Les profils ne sont pas transmis comme arguments de processus. L’instruction unique du demandeur reste appliquée après génération. Un contexte dépassant la capacité de la requête est refusé.

## Qualification

La version C# 6.3.1 produit les deux profils initiaux, onze opérations successives, la configuration réouverte et les instantanés des deux publics à chaque étape. Le test Rust compare les champs et les empreintes des instantanés, l’état après chaque opération, quatre succès, six saisies invalides et une révision périmée. Les sept tests de saisie technique de `conversation.json` restent actifs. Un autre test lit le format antérieur, vérifie la séparation des préférences en mémoire et contrôle la persistance chiffrée.

Le contrôle de bureau utilise exclusivement le dossier de simulation et des préférences fictives. Il vérifie l’affichage après passage du technicien au demandeur, le refus de l’édition technique et, avec le pack de génération, les préférences des deux audiences et la présence de la source.

Les deux opérations sont portées pour la consultation et l’édition dans le client du poste. La comparaison porte sur les entrées de référence et les instantanés. Elle ne certifie ni l’identité des réponses générées, ni le rendu de l’application historique, ni la configuration d’une autre installation, ni le redémarrage du service OpenCode historique. Le client Windows autonome conserve un périmètre par site et un contrôle supplémentaire des textes sensibles. Les règles ne sont appliquées ici qu’à la génération sur fiche. Les autres parcours d’assistance conservent leurs propres validations.

## Reproduire sur des données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ProfilesReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/profiles.json"
if ((Get-FileHash "$dir/profiles.json").Hash -ne (Get-FileHash rust/parity/profiles.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
