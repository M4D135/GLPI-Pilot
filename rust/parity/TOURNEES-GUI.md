# Carte, tournées et calendrier dans la fenêtre d’origine

Le client Rust ouvre les ressources HTML, CSS et JavaScript existantes dans WebView2. Aucun fichier de `web/` ni du client C# n’est à remplacer. Utiliser une session technicien ou administrateur et le relevé de démonstration. La simulation démarre avec 60 tickets fictifs répartis sur quatre sites. Fermer l’exercice efface son registre, ses identités supplémentaires, les horaires et les corrections en mémoire.

## Essai manuel sur Windows

1. Depuis l’accueil, ouvrir **Carte des tickets** et vérifier le périmètre. Sélectionner une commune puis **Préparer une tournée**. Vérifier les lieux et le nombre de tickets avant de créer le brouillon. Une deuxième préparation demande de confirmer la perte du brouillon courant.
2. Dans **Préparer les interventions**, changer un horaire et verrouiller une étape. Une permutation impliquant cette étape doit être refusée. Comparer un retard de 5 minutes et un de 60 minutes. Aucun des deux essais ne doit modifier le planning enregistré.
3. Déclarer des capacités dans le registre des techniciens. Essayer de répartir une tournée sans capacité déclarée, puis avec deux créneaux. Vérifier les étapes sans affectation, les verrous, les dates et les demi-journées. Un changement du calendrier doit invalider l’ancienne confirmation de conflit.
4. Enregistrer et rouvrir le planning depuis **Tournées prévues**. Rechercher un ticket du panier, comparer la copie et l’original, vérifier que les identifiants des étapes diffèrent. Comparer les visites par date.
5. Ouvrir la revue, corriger une ligne en conservant le motif et consulter la valeur source. Contrôler le rapprochement de la tournée puis reconstruire les étapes. Dans le référentiel, tester un terme avec une colonne de contexte, préparer un aperçu et modifier la règle. L’ancien aperçu ne doit plus s’appliquer.
6. Sélectionner une identité, contrôler le filtre personnel puis retirer ce choix. Déplacer simultanément deux rendez-vous simples. L’annulation doit restaurer les deux et refuser une deuxième application.

## Référence et reproduction

Le code C# du client 6.3.1 est extrait du commit `b8b521dc998dc695e1e393f50fa58309617747ce` dans une arborescence d’essai indépendante. La seule entrée générée est un jeu de données fictif. La sonde reprend le même calendrier de référence que les tests Rust, avec le 1er mars 2024 à 16 h à Paris comme date du relevé. La tournée se déroule les 4 et 5 mars.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ToursGuiReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Échec de compilation de la sonde' }
foreach ($i in 1,2) {
    dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/tours-$i.json"
    if ($LASTEXITCODE -or (Get-FileHash "$dir/tours-$i.json").Hash -ne (Get-FileHash rust/parity/tours-gui.json).Hash) { throw 'Écart de référence' }
}
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --manifest-path rust/portal/Cargo.toml original::demo
```

Le test `original_projection_matches_631_and_rejects_stale_pages` compare l’ordre des 40 lignes actives, les 20 exclusions, les nombres par commune et les coordonnées. Les coordonnées sont comparées numériquement à égalité stricte. Le test `original_multiday_visits_loads_and_delays_match_631` compare les quatre tickets sur trois étapes, l’ordre après permutation, les horaires et charges pour sept valeurs de retard, les lignes par date, les mesures des scénarios et les champs de rapprochement. L’explication libre, les identifiants aléatoires et les horodatages de création ne sont pas comparés.

Le vérificateur indépendant dans `tests/WindowsPortalReport/main.rs` attend quatre journaux Windows, dont deux pour l’interface d’origine, avec et sans modèle. Il contrôle les appels réussis, les deux refus de brouillon attendus et les captures de la carte, de l’aperçu et du planning. La matrice distingue l’inscription dans la fenêtre, les appels observés et la preuve partielle par référence.

## Exports et contrôle avant départ

Depuis le planning, choisir **Exporter le calendrier** ou la fiche imprimable. La fenêtre sélectionnée conserve sa borne de fin exclusive et les filtres par technicien et recherche. Les noms affichés remplacent les clés internes. Les documents ne contiennent ni notes privées ni données de contact de l’intervention.

Depuis les tournées, préparer une visite puis ouvrir **Partager et autres actions**. Le calendrier iCalendar utilise les instants UTC et des identifiants stables pour chaque étape. Un horaire local ambigu ou inexistant provoque un refus. Le briefing HTML imprime les horaires de Paris, les lieux, les effectifs de tickets et les avertissements. Après une écriture réussie, **Contrôle avant départ** signale les modifications de la tournée et des disponibilités à partir d’empreintes conservées en mémoire. Un export iCalendar ou une annulation ne crée aucun repère de briefing. Le regroupement des tickets par ville produit un CSV dans l’ordre choisi.

Les fichiers sont créés uniquement après choix d’un chemin local et confirmation dans la fenêtre Windows. Un fichier existant est préservé. Les contrôles automatisés de la fenêtre préparent les données et annulent avant le sélecteur système. Les tests Rust séparés vérifient les conversions et le refus d’écraser ou de publier après annulation. Aucun essai automatisé ne valide le choix manuel du chemin.

```powershell
cargo test --locked --manifest-path rust/portal/Cargo.toml terrain::tours::exports
```

La commande de copie de la carte prépare une liste, puis le banc interrompt la copie avant écriture dans le presse-papiers Windows. L’essai des quatre sites attend le texte du fond local et la fin de l’animation d’ouverture avant capture.

## Limites du lot

- Le regroupement par ville ne produit pas encore le classeur XLSX. La mise en page imprimable reste locale et simplifiée. La comparaison de départ exclut le matériel, les préparations partagées et les traitements sur un autre poste. Les empreintes disparaissent quand l’exercice se termine. La conformité octet par octet des fichiers avec le client historique n’est pas établie.

- La simulation ne modifie aucun serveur GLPI et n’écrit pas de tournée dans la base de l’utilisateur. Le registre partagé, la reprise après fermeture et la concurrence entre postes restent à qualifier. Les champs saisis sont locaux.
- Le référentiel permet d’essayer des variantes en brouillon. L’application au relevé de démonstration conserve ses quatre sites et communes. Elle refuse les lieux non reconnus, les nouveaux sites et les rattachements non représentables. Les expressions régulières et horaires d’ouverture personnalisés sont exclus de ce parcours.
- La répartition s’appuie sur les capacités et les plages déclarées. Une plage non compatible est rejetée. Le décalage automatique d’une visite vers la prochaine plage libre, les jours fériés, les séries, les salles exclusives et la synchronisation d’équipe restent incomplets.
- Les adresses de services sont validées hors ligne. Les requêtes réelles de météo et de routage et le chargement de données de production ne sont pas qualifiés par ce scénario. Les visites affichées sur une carte indiquent des lieux planifiés.
- L’interface d’origine utilise toujours JavaScript et WebView2. Les fonctions de calcul, de sélection et les contrôles de version de ce parcours sont en Rust. Une réussite ne certifie pas la parité globale avec le client 6.3.1.
