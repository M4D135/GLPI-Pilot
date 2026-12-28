# Contributions d’équipe et bibliothèque dans l’interface d’origine

Le client Rust charge les mêmes pages, icônes et styles. Dans Réglages, ouvrir la démonstration puis le ticket 4. Enregistrer et partager la note, changer uniquement la note privée, l’enregistrer et ouvrir « Voir le travail partagé ». L’aperçu « Examiner et reprendre » présente les deux textes. « Ajouter à ma note » doit garder le premier texte et ajouter la contribution une seule fois. La bibliothèque sous Données permet de relire la fiche, le journal et les solutions.

## Portée de la version

- Les 60 tickets, les contributions et le cache de la démonstration sont en mémoire. La sortie de l’exercice les efface. Seules les données explicitement partagées entrent dans le fichier JSONL. Les statistiques partagées comprennent les actifs, les résolus et clos, les actifs sans technicien et la distribution par statut. Les notes privées, favoris, rappels, brouillons, titres de tickets et textes de suivi ne sont pas joints à ces statistiques.
- La relecture du cache porte sur le relevé simulé entier, même en mode incrémental. Le journal décrit le dernier passage. Le filtre sur les tickets résolus, le classement des termes et les extraits travaillent sur ce cache en mémoire. Le moteur de recherche par proximité, l’historique persistant de tous les passages et la synchronisation entre postes restent à qualifier. Le statut des données communes signale une simulation sans échanges.
- Dans les outils Rust d’équipe, un export JSONL tient compte des modifications en attente et omet les retraits. Le cache conserve une seule paire en conflit par identifiant. Le comparateur lit les valeurs et types, échappe les chemins et borne les aperçus. Les dates de réception et motifs non conservés sont nuls dans l’export JSON. Les nombres sont interprétés par serde_json. La restitution des variantes lexicales, des clés dupliquées et des documents de versions futures n’est pas garantie.
- Les exports sont en clair vers un nouveau fichier local. L’interface WebView demande le chemin à Windows. Les opérations du partage vérifient le profil. Le client ne contacte aucun serveur pour la simulation.

## Reproduire sur Windows avec des données fictives

La référence est le cœur C# du commit `b8b521dc998dc695e1e393f50fa58309617747ce` (6.3.1). Utiliser une extraction isolée dans le dossier voisin `ref631`. Dans le projet AssistantChecks de cette extraction uniquement, remplacer le programme de test par `tests/ContributionsReference/Probe.cs` sous le nom Probe.cs. Le répertoire de base SQLite est temporaire et supprimé par la sonde. Depuis la racine du candidat, dans cmd.exe, après restauration des dépendances de test, exécuter les commandes suivantes.

```bat
dotnet build ..\ref631\tests\AssistantChecks\AssistantChecks.csproj --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet ..\ref631\tests\AssistantChecks\bin\Release\net10.0\AssistantChecks.dll ..\resultat-equipe.json
fc.exe /b rust\parity\contributions.json ..\resultat-equipe.json
cargo test --locked --manifest-path rust\portal\Cargo.toml contributions
cargo test --locked --manifest-path rust\portal\Cargo.toml original
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
cargo clippy --locked --workspace --all-features --all-targets --manifest-path rust\Cargo.toml -- -D warnings
```

Deux builds indépendants de la sonde doivent produire le même JSON. La comparaison porte sur les rubriques explicites de la matrice. Elle exclut les horodatages et les GUID générés, la boîte de dialogue et l’enveloppe JSONL, les interactions entre postes et la parité visuelle. La sonde appelle le cœur métier et SQLite. Elle ne pilote pas le client C#.

Le contrôle interactif du paquet est lancé avec `rust\portal\Check.ps1 -Client <exécutable> -Reports <répertoire neuf> -InteractiveDesktop -Original`. Répéter avec le pack Relais et `-WithAssistant`. Les contrôles de la fenêtre d’outils utilisent la même commande sans `-Original`. Ne pas utiliser de profil réel.
