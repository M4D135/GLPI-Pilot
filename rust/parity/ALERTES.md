# Indicateurs, alertes, assistant et réglages

Portage incrémental depuis `70ea196527cdc37b12fbe465333da9d705945cda`. Les sources de l’application C# et de son interface web sont conservées. Les comparaisons de ce lot utilisent l’objet Git de la version publiée 6.3.1, `b8b521dc998dc695e1e393f50fa58309617747ce`. Les deux catalogues contiennent 213 fiches mais leurs fichiers diffèrent. On contrôle chaque index avec ses propres textes.

## Suivre une file

1. Dans **Collecte et conversations**, terminer la lecture avec un profil technique. Le client relit les identifiants, les titres et les colonnes contrôlées. Les indicateurs utilisent les lignes de la liste entière, même si une recherche vient d’être effectuée. La confidentialité des conversations reste indépendante.
2. Choisir **Indicateurs de la collecte**. Le total inclut toutes les lignes. Les statuts inconnus sont comptés à part. La part résolue ou close utilise les statuts reconnus comme dénominateur. Une colonne absente ou un échantillon inexploitable donne une mesure indisponible.
3. Ajouter une règle avec les champs séparés par des points-virgules dans l’ordre indiqué ci-dessous. Modifier en reprenant son nom. Saisir `retirer;File` pour la retirer.
4. Choisir **Évaluer ce relevé** après chaque collecte. Pour une série, relancer la collecte dans le même volet sans utiliser **Effacer**. L’entité et le profil doivent être détectés, cohérents et stables. Un total inconnu ou une portée non confirmée suspend l’évaluation. Un changement de colonnes ou de périmètre interrompt la série. Par défaut la série reste en mémoire et disparaît à l’effacement, à la réinitialisation de la session ou à la fermeture. Pour conserver les alertes, ouvrir le [journal chiffré](INCIDENTS.md).
5. Le journal affiche le numéro local de l’incident. Saisir ce numéro pour consulter ou prendre en compte, `1;60` pour reporter d’une heure et `1;File traitée` pour résoudre. Ces gestes agissent uniquement sur le journal. Aucune modification du ticket. Les indices de lignes sont liés au relevé courant. Comme dans la référence, une action manuelle invalide ces indices. Les identifiants des contributeurs restent disponibles.

| Champ | Valeurs |
| --- | --- |
| Nom | 1 à 120 caractères, unique dans le volet |
| Mesure | `total`, `active`, `new`, `processing`, `pending`, `resolved`, `closed`, `unknown-status`, `completed-share` |
| Opérateur | `gt`, `gte`, `lt`, `lte` |
| Seuil | Valeur finie, virgule ou point décimal |
| Calcul | `value`, `delta` ou `percent` |
| Relevés consécutifs | 1 à 20, sans compter deux fois le même relevé |
| Taille minimale | 0 à 1 000 000 |
| Retour facultatif | Strictement du côté normal du seuil de déclenchement |

La règle `File;active;gte;10;value;2;1;7` ouvre un incident après deux relevés consécutifs d’au moins dix actifs. Il reste ouvert à sept et se ferme sous sept. Les variations exigent une base exploitable. Un pourcentage sur une base nulle reste indéterminé. Les contributeurs sont conservés dans l’ordre de la liste, avec une limite de 20 000 identifiants, 500 ajouts et 500 éléments affichés par liste.

Le client limite le journal à 50 règles, 1 000 incidents, 100 événements par incident et 100 relevés suspendus. Une limite mémoire supplémentaire peut écarter les anciennes listes de contributeurs d’incidents inactifs. La configuration par nom, la portée unique et le sous-ensemble des indicateurs empêchent de déclarer une parité complète du service.

## Assistant et administration

- **Premier avertissement**. La détection locale d’une transmission d’identifiants et d’une batterie gonflée précède l’appel au modèle. Le texte d’un signalement détecté est écarté de l’historique affiché et du brouillon. Une réponse ordinaire en mode demandeur propose une première consigne. **Je préfère envoyer une demande** garde l’avertissement au-dessus d’un brouillon local. L’éditeur d’origine, les pièces jointes et l’envoi GLPI ne sont pas raccordés à ce brouillon.
- **Apprentissage manuel**. Un technicien ou administrateur peut confirmer une définition courte, consulter la liste, utiliser au plus trois correspondances dans la recherche de fiches et confirmer l’oubli d’un mot. Exemple de saisie • `RPV;réseau privé virtuel`. Les définitions sont séparées par site et profil Windows, protégées par DPAPI et exclues de la synchronisation. Les textes de tickets et réponses ne deviennent jamais automatiquement des définitions. La mémoire demandeur reste fermée faute d’identité GLPI prouvée. Le contrôle de format est plus restrictif que le C#. Ne saisir aucune donnée personnelle ni confidentielle.
- **OpenCode**. La lecture technique du reçu 2.4.2, de la taille et des préférences respecte la désactivation explicite. Ce diagnostic ne vérifie pas le contenu du binaire. Aucun téléchargement, lancement ou changement d’activation.
- **Mises à jour**. Un administrateur peut lire une règle avec le champ vide ou proposer `oui;` suivi de l’empreinte publique de l’éditeur sur 64 chiffres hexadécimaux. `non` rend la signature facultative après confirmation. La règle est protégée par DPAPI, limitée au site et séparée du programme historique. Le contrôle sur métadonnées n’authentifie aucun exécutable. Authenticode, préparation, installation et retour arrière restent à raccorder.

## Reproduire sur des données fictives

Utiliser un dépôt complet contenant l’objet Git épinglé, .NET 10, Python 3, Rust et un navigateur Chromium local. Depuis la racine du dépôt, sur le Mac avec les dépendances en cache, lancer les commandes suivantes.

```sh
export DOTNET="$HOME/.dotnet/dotnet"
export GLPI_TEST_CHROMIUM='/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'
export CARGO_PROFILE_DEV_DEBUG=0 CARGO_PROFILE_TEST_DEBUG=0 CARGO_INCREMENTAL=0 CARGO_BUILD_JOBS=3
python3 -B tests/AlertsReference/compare.py
python3 -B tests/AlertsReference/requester.py
cargo test --manifest-path rust/Cargo.toml --workspace --locked --offline --all-features -- --include-ignored --nocapture
cargo fmt --manifest-path rust/Cargo.toml --all --check
cargo clippy --manifest-path rust/Cargo.toml --locked --offline -p pilot-portal --all-targets -- -D warnings
cargo clippy --manifest-path rust/Cargo.toml --locked --offline --target x86_64-pc-windows-msvc -p pilot-portal --all-targets -- -D warnings
```

Le contrôle des vecteurs publiés est explicitement inclus grâce à `--include-ignored`. Il nécessite l’historique Git. Le contrôle croisé demande la cible Rust MSVC. Les fonctionnalités de développement dont Nanolize sont limitées aux tests. Le client ne les appelle pas.

| Preuve | Portée exacte |
| --- | --- |
| `tests/AlertsReference/compare.py` | Extrait uniquement les sources et ressources requises depuis l’objet épinglé dans un dossier temporaire sous `rust/target`. Compile le projet de test avec `Probe.cs` et la garde de profil extraite du runtime. Compare le résultat à `alerts.json` puis supprime le dossier. L’option `--emit` imprime une nouvelle référence pour examen. |
| `signals.rs` | 27 mesures avec lignes et effectifs, 20 étapes du journal avec états, occurrences, ajouts et actions, 8 validations de règles et de politique. Les 48 décisions de profil couvrent 16 noms et trois profils dans la garde commune. Les restrictions supplémentaires du volet natif sont testées séparément. |
| `update.rs`, `vocabulary.rs`, `harness.rs` | 64 décisions de confiance sur métadonnées fictives, six définitions et erreurs, 20 états OpenCode sur un reçu fictif et neuf octets inertes. |
| `guidance.rs` et `assistant.rs` | Comparaison des avertissements de première question, deux profils. Lecture des 213 vecteurs de fiches et des 20 phrases de référence. Le C# utilise un vecteur fourni et des scores simulés comme le test publié. Rust utilise ici des règles de texte et vérifie séparément le calcul de similarité. La pertinence en inférence réelle reste à mesurer. |
| `tests/AlertsReference/requester.py` | Charge les modules publiés de la page demandeur, des libellés et des contrôles dans un profil Chromium jetable. Hôte simulé, aucun serveur. Vérifie la consigne unique, le formulaire après accueil, arrêt, résolution ou reprise, puis l’avertissement au-dessus du formulaire. Ce contrôle du DOM publié est distinct des tests Rust. |

## Suite Windows

Une fois l’accès HP rétabli, suivre [Construction et contrôle](../README.md#construction-et-contrôle) dans l’environnement de test isolé, sans installation en production. Vérifier le test `local_settings_respect_windows_roles_and_site`, puis les lignes `dashboard incident rows acknowledge snooze resolve without POST ok`, `safety warning and local written fallback without POST ok` et le `PASS` final de la fenêtre. La vérification croisée du compilateur ne couvre ni DPAPI, ni WebView2, ni le rendu Windows.

Ensuite, comparer les changements d’entité et de session, les métriques de délais et d’affectation, le journal persistant, les corrections et les solutions mémorisées. Vérifier le parcours OpenCode complet avec un composant authentifié et les mises à jour signées dans un environnement jetable avant toute activation.
