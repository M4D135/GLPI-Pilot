# Agenda local et liens avec les tournées

Dans le volet Équipe du client Windows, les commandes Agenda s’adressent aux profils techniques. Sauf pour la recherche dans un relevé vérifié, associer d’abord un registre d’essai, de préférence vide. Le jeu C# se limite à des données fictives. Les opérations du calendrier restent classées partielles dans la matrice.

## Parcours vérifiable

1. Créer une intervention simple avec un titre puis la ligne `2026-10-26T09:00;2026-10-26T10:00;Europe/Paris;Alice`. La proposition locale est visible avant publication. Le bilan et la liste utilisent par exemple `2026-10-01;2026-10-31;Europe/Paris`. Les jours sont inclus, avec une limite de 93 jours. Les événements qui chevauchent la période sont comptés pour leur durée entière. Une intervention déplacée conserve la clé de sa date d’origine. Un conflit non résolu bloque la projection.
2. Pour associer un ticket à une intervention simple déjà synchronisée, terminer une collecte vérifiée sur le même site. Chercher par exemple `Messagerie;0`. La dernière colonne donne la clé de calendrier. Préparer le lien avec `identifiant;révision;42`. Contrôler le titre et l’adresse du ticket avant de confirmer. Une publication ultérieure explicite est nécessaire pour le partage. Pour filtrer l’agenda, ajouter à la période un point-virgule et la clé complète du ticket.
3. Pour les deux exports, saisir la période, puis sur la ligne suivante le chemin absolu d’un nouveau fichier local. Les titres, lieux, identifiants de participants et clés de tickets deviennent lisibles en clair. Les notes et le contenu du ticket sont exclus. L’export JSON d’un conflit ne contient que les identifiants, révisions, états, titres, horaires et fuseaux disponibles. Il ne permet pas de restaurer un registre.
4. Le retrait prépare une suppression logique de la série entière à partir de son identifiant et de sa révision. Pour abandonner une proposition avant envoi, indiquer son identifiant. Le jeton de modification est contrôlé à la confirmation. Cette commande ne restaure aucune version déjà publiée. Les séries scindées restent protégées.
5. Les ressources et l’identité personnelle sont enregistrées séparément sous DPAPI, par utilisateur Windows, installation et registre. Saisir la révision de la liste puis une fiche JSON comme dans l’aide. Une clé existante permet de recharger une fiche. Pour les rappels personnels, choisir par exemple `1;Alice` après création. Les rappels sont calculés à la demande, du début moins le délai jusqu’à la fin exclue. Les tâches terminées ou annulées sont exclues. Aucune notification système automatique.
6. Pour suggérer des créneaux, ajouter `;Alice;60` à la période. Le calcul demande une clé présente dans le calendrier, retient les jours ouvrés de 8 h à 18 h et vérifie les marges de trajet déclarées. Il ne consomme pas encore les capacités des fiches locales, les compétences, les astreintes ou les itinéraires. Une suggestion ne réserve rien.
7. Dans Tournées, choisir « Comparer avec l’agenda d’équipe » et fournir le fuseau, par exemple `Europe/Paris`. Les trajets aller et retour et l’attente font partie de la vérification. La correspondance avec les clés de participants est contrôlée par nom en majuscules. Une identité absente ou ambiguë déclenche un avertissement. Cette vérification reste explicite et distincte de la répartition des étapes.

## Reproduire sur Windows

Depuis la racine du dépôt, avec Git, .NET 10, Rust et Edge disponibles, utiliser une extraction dédiée de la référence. Le projet de sonde réutilise le fichier de projet AssistantChecks sans inclure son programme principal.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/AgendaReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/agenda.json"
if ((Get-FileHash "$dir/agenda.json").Hash -ne (Get-FileHash rust/parity/agenda.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde compare les neuf champs de six bilans et les champs sélectionnés de cinq événements iCalendar, y compris un rappel, une annulation et une indisponibilité. Elle vérifie les clés de ticket et les chemins de trois installations, les identifiants et les décisions de validation de dix ressources. Le reste des assertions porte sur le comportement Rust seul, notamment droits locaux, refus des révisions périmées, portée de l’identité, confidentialité des exports, passage à l’heure d’hiver, exceptions, chevauchements et projection après la cinquantième date.

Le contrôle interactif de la fenêtre cherche le ticket fictif 42 dans le relevé vérifié. Rechercher `agenda catalog verified titles no POST ok`, puis le résultat final du contrôle. Les deux sondes ne couvrent pas les mutations sur un serveur réel, les notifications, l’envoi de ressources, les annulations de lots publiés, la parité visuelle ou la totalité du parcours C#.
