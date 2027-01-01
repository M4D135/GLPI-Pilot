# Assistant dans l’interface d’origine

## Ouverture de Relais Assistant depuis le 1er janvier 2027

Dans la fenêtre principale Rust en utilisation normale, les entrées Assistant et Relais ouvrent [Relais Assistant](https://github.com/M4D135/Relais-Assistant) sur demande. Le bouton laisse la page active en place. Voir [Commandes et liaison](CONSOLE.md) pour les versions admises, le consentement et les limites. La fenêtre de comparaison `--check` conserve le parcours intégré ci-dessous. Ses essais ne constituent pas une recette de la nouvelle application.

## Référence historique

Le client de départ est `06d3832`. Le code de production C# et le répertoire `web/` ne changent pas. Les essais utilisent un profil isolé et des tickets fictifs. L’interface WebView2 reste celle du produit.

## Étendue des vérifications

- **Collage.** Le banc déclenche un événement de collage d’un PNG créé en mémoire dans le champ de saisie. Le code de la page prépare l’image. Le client Rust valide les en-têtes PNG et JPEG et la taille, puis demande à Windows de lire les pixels en BGRA8. Le contrôle attend « 4257 » dans le champ, prend une capture et remplace ce texte avant d’envoyer une autre question. Il ne modifie pas le presse-papiers de la personne.
- **Référence.** Les 16 couples de [picture-words.json](picture-words.json) correspondent à la fonction `Pictures()` du programme [AssistantChecks](../../tests/AssistantChecks/Program.cs). Ce bloc et les sources C# `PictureWords.cs` et `DashboardService.cs` sont identiques à la révision `b8b521dc998dc695e1e393f50fa58309617747ce` (6.3.1). Les deux langages vérifient les mêmes textes attendus après correction des mots et des codes. La comparaison porte sur le nettoyage, indépendamment de la reconnaissance des pixels.
- **Bibliothèque.** La recherche locale par termes examine les titres et les passages visibles. Elle montre au plus cinq sources avec une solution publique unique. La version locale doit correspondre à la dernière révision confirmée, sans conflit ni modification en attente. L’utilisateur peut rouvrir le ticket cité. La recherche fonctionne sans génération de texte. Le scénario de simulation rouvre la fiche et compare la solution. Le test Rust `reference_631_confirmed_precedents` couvre séparément la bibliothèque, le profil demandeur et une recherche interrompue.
- **Apprentissage.** Une définition explicite produit une proposition. Le scénario la refuse et vérifie que le même refus ne s’applique qu’une fois. Un avis sur une solution exige une citation de la réponse, sa révision, le contexte de la conversation et une confirmation. La conservation chiffrée et le retrait ciblé sont vérifiés séparément de la simulation. Une lecture seule ne crée aucun avis.
- **Confidentialité.** La simulation ne charge ni les réglages privés des conversations ni le journal réel. Les tests de droits distinguent demandeur, technicien et administrateur. Les questions de l’examen restent masquées.

## Reproduire sur Windows

Préparer les dépendances verrouillées et [les ressources de référence](RELAIS.md). `GLPI_REFERENCE_631` pointe sur le répertoire `src/GlpiPilot/Resources` de la révision épinglée, avec le répertoire voisin `Runtime`. `GLPI_BGE_BIN` et `GLPI_BGE_WEIGHTS` désignent les DLL CPU et les deux poids BGE vérifiés par le banc. Depuis la racine du dépôt avec .NET 10 et Rust Windows x64, exécuter les commandes suivantes et contrôler le code de sortie de chaque étape.

```powershell
dotnet run --project tests/AssistantChecks/AssistantChecks.csproj --disable-build-servers
cargo test --manifest-path rust/Cargo.toml --offline --locked -p glpi-pilot --test contracts --test operation_matrix
cargo clippy --manifest-path rust/Cargo.toml --offline --locked -p pilot-portal --all-targets -- -D warnings
cargo test --manifest-path rust/Cargo.toml --offline --locked -p pilot-portal -- --include-ignored --nocapture
cargo test --manifest-path rust/Cargo.toml --offline --locked -p pilot-portal original_registry_matches_each_bootstrap -- --nocapture 2>&1 | Set-Content -Encoding UTF8 (Join-Path $reports 'lot640b-routes.log')
```

Utiliser le [banc Windows](../../tests/WindowsPortalReport/README.md) avec le nom de série `lot640b` et le journal `lot640b-routes.log`. Les deux essais sans modèle précèdent l’ajout de Relais. Le même exécutable est ensuite utilisé avec Relais. Les tests du pont vérifient les réponses de l’interface d’origine sans reproduire un clic pour chaque commande.

## Limites

Les déclarations du registre et les réponses en démonstration ne suffisent pas à prouver la parité métier. La fenêtre propose maintenant la [connexion technique de Relais](RELAIS-DIRECT.md). La recette isolée vérifie deux tickets fictifs. L’authentification sur un serveur réel reste à qualifier. Les commandes de réinitialisation, d’export des sites et de préparation de PostgreSQL sont désormais raccordées à la fenêtre. Voir les [preuves et limites de l’administration](ADMINISTRATION-GUI.md). Cette série ne qualifie ni une écriture en production, ni l’intégralité du parcours OpenCode, ni la parité visuelle pixel par pixel.
