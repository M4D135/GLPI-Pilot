# Portage de GLPI-Pilot en Rust

Le portage avance en parallèle de l’application Windows. Le programme Rust sait actuellement rechercher dans les fiches publiques sans ouvrir GLPI et restituer les ressources de l’interface. Il ne doit pas remplacer l’exécutable installé. L’interface de référence utilise encore HTML, CSS et JavaScript dans WebView2.

## Essayer depuis la racine du dépôt

Le projet utilise Rust édition 2024. Cargo lit les dépendances figées dans `rust/Cargo.lock`. Une première compilation peut nécessiter un accès au registre. Avec les dépendances en cache, ajouter `--offline` aux commandes Cargo.

```sh
cargo test --locked --manifest-path rust/Cargo.toml --all-features
cargo build --locked --manifest-path rust/Cargo.toml --features checks --bins
rust/target/debug/glpi-pilot inventory
echo "Mon clavier est en QWERTY" | rust/target/debug/glpi-pilot search
```

Sous Windows, les exécutables portent l’extension `.exe`. La recherche lit une question sur l’entrée standard et renvoie un tableau JSON. Elle n’ouvre ni session ni base de tickets. Les vecteurs livrés sont lisibles. Le calcul du vecteur d’une demande, le reclassement par modèle et la génération de texte demandent encore un moteur externe au module.

## Ce que les contrôles vérifient

| Domaine | Contrôle actuel | À vérifier avant remplacement |
| --- | --- | --- |
| Interface | `parity/web.sha256` décrit les 188 fichiers de la révision `0c172c4`. Le test compare les noms et empreintes. Seules les fins de ligne des textes hors bibliothèques tierces peuvent être normalisées sous Windows. | Fenêtre native, autres pages, DPI et écrans multiples. |
| Opérations | `parity/operations.txt` contient les 536 noms déclarés par le code de référence, simulations comprises. Le test signale les ajouts et retraits. | Pour chaque opération, comparer les résultats, erreurs, événements et effets. Ne jamais utiliser cet inventaire pour accorder un droit. |
| Pont WebView2 | Formats, limites, origine, double appel, annulation et fermeture différée. | Connecter la fenêtre et les gestionnaires réels. |
| Droits | Visibilité des 29 opérations Demandeur et contrôle de session sur les données fournies par l’hôte. | Rejouer chaque opération sur une installation fictive avec les différents comptes et états de verrouillage. |
| Notes et brouillons | Validation et transformation du document personnel, projection publique et refus d’écriture simulé. | Adaptateur du stockage réel, cache et reprise après interruption sur une copie de test. |
| Tickets | Numéros, identifiants de cellules et détection des demandes de résumé sur les deux tables d’exemples. | Routage GLPI complet, origines des liens et chargement du ticket. |
| Calendrier | Jours fériés, récurrences, horaires, synthèse et classement des créneaux admissibles. | Fuseaux Windows, exceptions, disponibilités et conflits. |
| Collecte | Plages, temporisation adaptative, filtres, couverture, pagination native. | Adaptateurs du navigateur, horloge, bail, reprise et stockage. |
| Assistant | Fiches, vecteurs, classement et refus des solutions hors contexte. | Recherche dans les tickets, articles, documents, mémoire, modèles, citations et autorisations de bout en bout. |

Les commandes `glpi-pilot export-web DOSSIER_NEUF` et `pilot-compare AVANT APRES` permettent de comparer deux jeux de captures. Le premier outil écrit les fichiers embarqués et refuse un dossier existant. Le second compare récursivement les PNG décodés, y compris le canal alpha. Un fichier manquant, un changement de dimensions ou un seul pixel différent entraîne un échec. Deux dossiers vides ne valident rien.

Le contrôle Windows fait exécuter le même scénario Playwright avec un hôte fictif sur les fichiers de référence, les fichiers extraits du programme Rust et une variante où quatre fonctions d’affichage utilisent Rust/WebAssembly. Le test attend deux captures stables avant de comparer les pixels. Une fenêtre Rust autonome devra ensuite réussir ces comparaisons avec ses propres appels natifs.

## Tester l’affichage Rust/WebAssembly

Le module `pilot-ui` calcule les espacements français, les étapes numérotées, les durées et le bilan de lecture. La copie de test conserve les séquences UTF-16 de JavaScript. Le test Node compare les résultats aux fonctions d’origine. Ces commandes nécessitent une cible WebAssembly installée et un nouveau dossier de sortie.

```sh
rustup target add wasm32-unknown-unknown
cargo build --locked --manifest-path rust/Cargo.toml -p pilot-ui --release --target wasm32-unknown-unknown
cargo run --locked --manifest-path rust/Cargo.toml --example preview -- rust/target/wasm32-unknown-unknown/release/pilot_ui.wasm ../apercu-assistant
node rust/ui/check.mjs ../apercu-assistant
```

La page de test de l’Assistant charge les modules dans un document Playwright isolé. La politique de sécurité du document de production reste intacte et ne permet pas cette compilation WebAssembly. Le passage au véritable hôte doit préserver cette protection, par exemple en exécutant les fonctions côté natif. Ne pas installer la copie de test.

Le projet de test `tests/RustReference` exécute les fonctions C# de référence sur le runner Windows. Il utilise uniquement les fiches livrées, les questions inventées et les dates du 1er janvier 2000 au 31 décembre 2100. L’exemple Rust `parity` compare l’identité et les vecteurs des fiches, les poids des termes, l’ordre complet des résultats, les décisions de résumé, les numéros, les jours fériés et les week-ends. La référence est produite à chaque exécution, indépendamment du portage.

## Nanolize pour le développement

Utiliser une copie Git propre et un dossier d’index **hors du dépôt** sur Linux ou macOS. L’outil de développement analyse le code du commit. Ne jamais utiliser comme entrée un export GLPI, un profil ou un répertoire de données. Le premier index installe le moteur d’analyse épinglé par Nanolize.

```sh
uv tool install --python 3.12 git+https://github.com/NVlabs/nanolize.git@1b8111569a59b7724fa32d254f68d874301b0a79
npm run test:rust
npm run test:nanolize -- ../index-glpi-pilot
```

Pour contrôler un index déjà construit, passer `--receipt CHEMIN_DU_RECEIPT_JSON` à la place du dossier. Le programme vérifie la révision, l’empreinte de la base, les erreurs de lecture et les symboles attendus dans les fichiers C#, Rust et JavaScript. L’analyse structurelle et les tests de comportement sont deux contrôles distincts. Aucune réécriture automatique ni publication de rapport.

## Conditions de bascule

Conserver le chemin de référence jusqu’à la validation des opérations réelles, de l’isolation des comptes, du stockage et des captures. Les données de test restent fictives. Les opérations d’écriture GLPI exigent toujours une confirmation humaine. Les fonctions de collecte et de synchronisation, les connecteurs, le stockage, les mises à jour, les écrans et le déploiement Windows restent à qualifier par lots avant tout changement de version.
