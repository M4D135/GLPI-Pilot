# Rapport d’indicateurs du tableau personnel

Le menu système de GLPI-Pilot (Alt + Espace) donne accès aux outils Rust de la fenêtre. Après une collecte complète confirmée, utiliser la commande du tableau actif et relever la révision et les identifiants. Dans « Rapport de réunion • prévisualiser », saisir la révision en chiffres puis les identifiants, dans l’ordre souhaité, séparés par des points-virgules. Exemple pour le tableau initial, à révision zéro, avec les tickets actifs, en attente puis résolus.

```text
0;active;pending;resolved
```

Utiliser le même choix pour « exporter en HTML » ou « exporter en CSV ». Le client permet de choisir un nouveau fichier local et demande confirmation. Le sélecteur Windows et la confirmation sont remplacés pendant le contrôle automatique sur l’installation fictive interceptée. Aucun export de rapport n’est disponible pour un demandeur.

## Périmètre

Les indicateurs viennent du tableau actif et des requêtes personnelles dans le contexte courant. Les indicateurs non disponibles restent signalés. Aucun détail de ticket n’est joint. Le rapport affiche les titres et intitulés saisis par le technicien. Les noms de bloc, la date du relevé et les résultats font partie des données exportées en clair. Le format HTML reprend le style du rapport de sélection de la référence et ne demande aucune ressource distante. La production CSV reprend le mécanisme de protection des formules employé dans les relevés historiques. Le client refuse un identifiant inconnu, une révision obsolète, une sélection vide ou répétée et un changement de page, de profil ou de commande pendant la confirmation.

Le raccordement des rapports au bouton de présentation du tableau web d’origine reste à faire. Les dispositions de diapositives, blocs graphiques, tableaux de données détaillés, les formats XLSX, PDF et PNG de ce parcours ne sont pas couverts par ce lot.

## Reproduire

Dans une extraction de la référence C# 6.3.1 b8b521dc998dc695e1e393f50fa58309617747ce, utiliser tests/ReportsReference/Probe.cs comme entrée du projet de tests AssistantChecks et passer le nom de sortie reports.json. Cette sonde utilise ReportService.ToExport, ReportService.WriteHtml et ExportService.WriteCsv. Elle ne modifie aucun profil. Les deux compilations comparées sur le HP produisent le même fichier. Les tests comparent les cellules et les octets du CSV et du HTML à ces sorties. Le jeu comprend un texte multiligne, des chevrons, des guillemets, des caractères non ASCII, un marqueur de formule précédé d’un caractère invisible et un bloc indisponible.

```powershell
cargo test --locked --manifest-path rust\portal\Cargo.toml report_
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
cargo clippy --locked --workspace --all-targets --all-features --manifest-path rust\Cargo.toml -- -D warnings
```
