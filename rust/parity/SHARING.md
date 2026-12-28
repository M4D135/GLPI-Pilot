# Partager les paramètres métier

Depuis la démonstration Windows, ouvrir Données puis Échanges de l’équipe, partager la configuration actuelle puis examiner la contribution. Le client Rust fournit à la fenêtre d’origine les sections 8, 16, 32 et 64, les différences champ par champ et les arbitrages possibles. L’exercice est en mémoire. La sortie restaure les réglages locaux.

- Le document est construit par le client. Le formulaire ne définit que le titre. Les préférences du technicien et l’ouverture automatique du tableau personnel sont exclues. Les champs hors périmètre de la configuration portable ont les valeurs initiales de la référence.
- L’application refuse une autre section, un document modifié, un profil demandeur, un jeton antérieur, périmé ou déjà consommé. La configuration courante reste intacte en cas de refus. Une variante reprend les références de requêtes, villes et sites. Un seul profil de priorités météo peut être retenu.
- Les documents n’entrent ici que par la publication locale de la démonstration. La validation métier complète d’un document externe, les échanges réels entre postes, la persistance du choix et tous les cas de normalisation .NET restent à vérifier.

## Vérification

Sur une extraction isolée de la référence C# 6.3.1 b8b521dc998dc695e1e393f50fa58309617747ce, utiliser le programme de tests AssistantChecks et y substituer uniquement son point d’entrée par tests/SharedConfigurationReference/Probe.cs. Passer comme argument le chemin de sortie de sharing.json. Le témoin crée des réglages normalisés et des identifiants fixes. Aucun profil de la machine n’est consulté. Le premier essai sans disposition normalisée a été rejeté par la référence. Après correction du jeu de données, deux compilations indépendantes ont produit les mêmes octets.

Les tests Rust comparent les propriétés du document 6.3.1, les quatre sections, le détail des champs et des conflits, les décisions locale et entrante, les deux variantes de site et le refus du double profil météo. Le client transmet sa propre version 6.4.0, dont la lecture par une version antérieure n’est pas garantie. Les autres contrôles Rust couvrent la réorganisation, les références de bâtiments et l’expiration d’une décision. Le contrôle de bureau publie la configuration courante, ouvre le dialogue, confirme puis vérifie la révision unique.

```powershell
cargo test --locked --manifest-path rust\portal\Cargo.toml configuration_
cargo clippy --locked --workspace --all-features --all-targets --manifest-path rust\Cargo.toml -- -D warnings
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
```
