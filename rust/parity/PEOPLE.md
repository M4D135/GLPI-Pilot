# Équipe et charge dans la fenêtre d’origine

Ouvrir Réglages → Démonstration. Dans Accueil, déplier « Organisation personnelle » et choisir « Équipe et charge ». L’outil du client d’origine montre les six techniciens fictifs. Cliquer sur un effectif pour ouvrir les tickets ou sur un nom pour modifier ses déclarations. Les cases de comparaison, la date de capacité, le filtre des favoris et la recherche restent ceux de l’interface 6.3.1. La vue de couverture répartit chaque date en matin et après-midi. Une capacité inconnue reste distincte d’un zéro. La capacité d’une personne est partagée entre les secteurs et les compétences.

## Limites d’usage

Le moteur de charge de cette fenêtre lit le relevé de démonstration. Il connaît les six statuts de cet exercice et son affectation unique par ligne. Les groupes multiples, les sources hétérogènes, le détail des périodes proches de leur échéance, le calcul du scénario de relève et l’export du panneau web restent à comparer. Les outils Rust complémentaires gardent leur propre parcours de collecte. Le panneau ne remplace pas le tableau de bord complet. La page hôte rétablit la sélection de la vue de service ou du tableau demandé, sans enregistrer une nouvelle sélection.

Le choix d’identité et les préférences sont locaux à l’exercice. La publication reprend les dix champs métier explicitement prévus par le format d’équipe. Les absences et les capacités font partie du document partagé. Les notes personnelles et de disponibilité, les favoris et les objectifs en sont exclus. Ouvrir le travail partagé pour comparer les compétences et appliquer une contribution. La reprise vérifie la source, les personnes connues, le contenu local et le jeton à usage unique. Elle est atomique en mémoire. Elle ne modifie aucun registre partagé, ne transmet aucune donnée à GLPI et ne crée aucune sauvegarde sur disque.

## Contrôles sur données fictives

La sonde tests/PeopleReference/Probe.cs est l’entrée du projet AssistantChecks dans une extraction isolée de la version 6.3.1, révision b8b521dc998dc695e1e393f50fa58309617747ce. Elle écrit people.json à l’emplacement fourni en argument. Elle reconstitue les colonnes utilisées pour la charge au 1er mars 2024 à 16 h. Deux compilations successives de la référence produisent les mêmes octets. Les vérifications couvrent les six charges et leurs indices de lignes, les sept tickets non affectés, la normalisation des fiches, huit jours de capacités, seize cellules sur deux secteurs et deux compétences, l’erreur de capacité, le contenu métier de la publication et la fusion avec des données privées différentes. Les tests de droits, jetons, dates, filtres et navigation sont des contrôles du client Rust.

```powershell
cargo test --locked --manifest-path rust\portal\Cargo.toml original
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
cargo clippy --locked --workspace --all-targets --all-features --manifest-path rust\Cargo.toml -- -D warnings
```
