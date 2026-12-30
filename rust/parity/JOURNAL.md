# Journal d’essai et banc de l’assistant

Le client Rust sert le GUI de la version 6.4.0. Les fichiers de `src/` et `web/` restent ceux de la référence `06d3832239ec3c4dc84754031cbad3829ff09bd5`. À la livraison du module `relais-bench.js`, le moteur WebView2 du client ajoute deux liaisons locales. L’une restaure le jeu demandé depuis le journal, l’autre sélectionne la bibliothèque locale et désactive la transmission des textes. Le test du paquet retire ces deux ajouts et compare les octets restants à l’original. Aucun changement de style ou de disposition.

## Ce que l’opérateur peut faire

1. Choisir une source, ouvrir l’assistant avec le profil Technicien ou Administrateur puis sélectionner **Enregistrer un essai**. Une deuxième demande retrouve le même essai. La simulation, le verrouillage et le profil Demandeur interdisent l’enregistrement.
2. Poser des questions dans la bibliothèque ou dans la session de lecture directe. Les réponses rendues avec succès reçoivent un numéro. Le journal conserve la question, la durée et les identifiants des tickets cités. L’opérateur peut évaluer chaque réponse et corriger son avis. Le contrôle du ticket attendu consulte la bibliothèque du site.
3. Arrêter, relire, enregistrer un bilan sans texte privé ou effacer cet essai. Le bilan ne contient ni la question, ni les commentaires, ni les identifiants des tickets. L’effacement ne touche pas les exports déjà enregistrés.
4. Choisir **Recharger ces questions dans le banc** puis ouvrir le banc dans les réglages de l’assistant. Le panneau retrouve les positions des 200 premières questions au maximum. Le texte privé reste dans le moteur. Aucun passage ne démarre automatiquement.
5. Pour les précédents, choisir **Générer depuis l’historique**. Le jeu rassemble jusqu’à 200 questions réparties par catégorie à partir des solutions publiques confirmées. La recherche lexicale compte les tickets attendus effectivement cités. Le gestionnaire d’examen utilise le même corpus avec exclusion du ticket examiné, des copies et des réponses ultérieures. Un changement de version de la bibliothèque invalide le passage.

Le [journal manuel](ESSAIS.md) reste indépendant. Le journal de l’interface d’origine est chiffré par compte Windows et lié au site. La révision, le rôle et la source sont contrôlés avant la persistance. Le consentement reste en mémoire. Après interruption, les entrées validées sont consultables, l’enregistrement est arrêté. Limites de 12 heures, 300 questions et 50 essais locaux. Les données existantes ne sont pas purgées pour faire de la place.

## Vérification reproductible

Dans un terminal Windows configuré pour le projet, avec .NET 10, Rust et Edge, depuis la racine du dépôt, sur données fictives uniquement.

```powershell
$actual = Join-Path $env:TEMP ('journal-' + [guid]::NewGuid().ToString('N') + '.json')
./tests/LiveRecoveryReference/Check.ps1 -Journal -OutFile $actual
$expected = Get-Content -Encoding utf8 -Raw rust/parity/journal-64.json
$observed = Get-Content -Encoding utf8 -Raw $actual
if ($expected.Replace("`r`n","`n").TrimEnd() -cne $observed.Replace("`r`n","`n").TrimEnd()) { throw 'Journal divergent' }
$env:GLPI_TEST_CHROMIUM = (Resolve-Path "${env:ProgramFiles(x86)}/Microsoft/Edge/Application/msedge.exe").Path
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal -- --nocapture workspace::trial original::journal original::demo::banc original_bundle_only
cargo test --manifest-path rust/Cargo.toml --locked --features checks --test operation_matrix
```

La sonde vérifie les empreintes des fichiers C# et exécute les gestionnaires d’état, de début, d’avis, d’arrêt et d’effacement avec le rédacteur de journal d’origine. Elle remplace la recherche de ticket par une bibliothèque qui connaît le 42, les métadonnées du poste et le rendu du bilan par des doublures. Elle normalise l’identifiant aléatoire après exécution. Le Rust compare les compteurs, les refus et les neuf demandes d’avis. Une autre épreuve utilise une vraie bibliothèque locale avec des tickets fictifs.

Le test Edge charge les modules d’origine et leur fournit les réponses Rust par un pont d’essai. Il vérifie la saisie de l’avis, l’arrêt, le rechargement, l’abandon d’un panneau, les deux étapes et l’affichage du rapport. Les tests de fenêtre complète et les comparaisons de captures sont des contrôles distincts.

## Limites de la comparaison

L’arrêt, la relecture et l’export restent partiels. Le bilan ne reproduit pas les traces internes du modèle, la page HTML privée, les actions préparées ou les questions ayant échoué. Le champ `erreurs` du bilan vaut `null` en l’absence de ce diagnostic. Le compteur affiché par le GUI historique ne prouve donc pas l’absence d’erreur. Le banc de questions JSON et la reprise utilisent les fiches locales. Un ticket attendu ne suffit pas à noter une génération du modèle. La comparaison de modèles, l’archive ZIP d’exercices et la notation complète des réponses générées restent à qualifier. Le gestionnaire d’examen est testé directement, sans ajout de bouton à l’interface.
