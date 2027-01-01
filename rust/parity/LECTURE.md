# Vérifier le portage du client GLPI

La matrice `operations.tsv` reprend dans l’ordre les 537 entrées de `operations.txt`. Ouvrir le fichier UTF-8 avec le séparateur tabulation. La deuxième colonne indique le fichier C# et la ligne de déclaration de chaque opération. Les chemins de la quatrième colonne partent de `rust/portal/src`.

Depuis le 1er janvier 2027, [la séparation de Relais Assistant](CONSOLE.md) est suivie indépendamment. Cette matrice décrit les fonctions de référence et ne mesure ni les droits de la console ni la disponibilité des fonctions dans la nouvelle application.

Le [bureau personnalisable](BUREAU.md) et la commande locale `pilot.desktop` relèvent du client Rust. Ils ne changent ni la liste des opérations 6.4 ni les preuves comparatives.

## Interpréter le relevé

| État du portage | Nombre | Critère |
| --- | ---: | --- |
| Portée | 324 | Le client autonome réalise la fonction ciblée dans son interface. |
| Partielle | 213 | Le code indiqué couvre une partie du besoin ou un périmètre plus étroit. |
| Non portée | 0 | Aucun équivalent opérationnel du client autonome n’a été identifié dans cette revue. |

La correspondance est une revue fonctionnelle conservatrice. Les 537 noms de commandes du pont JavaScript sont présents dans le dépôt. Leur présence, les tests de routage ou les ressources de la fenêtre d’origine ne démontrent pas que le gestionnaire Windows a été réécrit. Un calcul réutilisable dans la DLL hybride peut être disponible sans que son écran soit raccordé. Les fonctions de l’application historique, les ressources graphiques, les permissions, l’apprentissage manuel et OpenCode restent à leur emplacement d’origine.

La colonne de comparaison est indépendante de celle du portage. 483 opérations ont des comparaisons partielles avec les sorties de référence. Trois ont une preuve d’interopérabilité ciblée issue du rapport Windows de la révision `1d937b9`. Les 51 autres ne disposent pas ici de preuve croisée attribuable à l’opération. Aucune ligne ne certifie toute la parité, y compris les erreurs, les profils et le rendu de l’écran.

- [Écarts de conception et décisions](ECARTS-A-TRANCHER.md) liste les écarts acceptés et les chantiers retenus le 31/12/2026.
- [Atelier](ATELIER.md) suit séparément les 160 propositions et leurs essais dans la fenêtre d’origine.
- [Sélections, import et cache](SOURCES-GUI.md) présente la persistance des préférences et les contrôles de session 6.4.
- [Administration et partage dans la fenêtre d’origine](ADMINISTRATION-GUI.md) explique les copies de sécurité, le contrôle du partage et les comparaisons de réinitialisation.
- [Assistant dans la fenêtre d’origine](ASSISTANT-GUI.md) décrit le collage, les solutions citées et les limites des tests sur données fictives.
- [Vues, collecte et actions dans la fenêtre d’origine](DOSSIERS-GUI.md) explique la portée des comparaisons de la grille, des sélections et du contrôle des profils.
- [Pilotage, tickets, archives, matériel et requêtes](PILOTAGE-GUI.md) détaille les essais en simulation, les quatre comparaisons supplémentaires et les limites de l’interface.
- [Répartition, corrections et collecte](PLANNING.md) réunit les références, les limites et la méthode de recette sur Windows.
- [Modèles et bibliothèque](RELAIS.md) détaille les contrôles du client Windows, ses dépendances et les parcours restant à vérifier.
- [Accélération et mémoire](ACCELERATION.md) détaille les comparaisons du moteur local, de la bibliothèque et des cartes.
- [Tournées dans l’interface d’origine](TOURNEES-GUI.md) détaille le panier, les visites, les retards, les comparaisons à la référence et les limites de la simulation.
- [Échanges de données](ECHANGE.md) décrit les essais de lecture et les limites des nouveaux raccordements.
- [Import des paramètres Excel](WORKBOOK.md) décrit la portée et les contrôles du lot.
- [Partage des paramètres métier](SHARING.md) décrit la portée et les contrôles du lot.
- [Relevés et conflits métier](BUSINESS.md) décrit la portée et les contrôles du lot.
- [Rapports de réunion](REPORTS.md) décrit la portée et les contrôles du lot.
- [Équipe, déclarations et couverture](PEOPLE.md) décrit la portée et les contrôles du lot.
- [Contributions et bibliothèque](CONTRIBUTIONS.md) décrit les contrôles du partage de notes, de la comparaison des conflits et de la consultation en simulation.
- [Édition du planning](BOOK.md) décrit les contrôles de créneaux, la confirmation et la restauration des réservations de démonstration.
- [Formulaires simulés](FORMS.md) décrit les sept actions et les quinze étapes comparées aux méthodes de simulation de la version 6.3.1.
- [Accueil, tickets et planning de démonstration](OVERVIEW.md) détaille les comparaisons du client d’origine avec les lectures Rust sur données fictives.
- [Tournées et planning](TOURNEES.md) documente la portée locale, les horaires et les comparaisons de `tours.json`.
- [Agenda et ressources](AGENDA.md) précise les calculs comparés, les contrôles de tournée et la portée locale des préférences.
- [Vue métier et météo](METIER.md) précise les seuils et les sélections couverts sur le relevé vérifié.
- [Chat technique et vocabulaire](CONVERSATION.md) décrit les profils locaux, les confirmations et les comparaisons de saisie.
- [Répartition et disponibilités](REPARTITION.md) détaille les comparaisons des scénarios et les créneaux calculés à partir des ressources locales.
- [Journée et dossiers privés](JOURNEE.md) décrit les passations, les modèles, les brouillons et les regroupements de signalements.
- [Aperçu avant oubli](OUBLI.md) compare le contenu de la confirmation et les refus sur le vocabulaire local.
- [Journal et banc dans le GUI d’origine](JOURNAL.md) décrit les essais volontaires, la reprise privée et la recherche sur les tickets résolus.
- [Essais Relais](ESSAIS.md) précise les limites du journal manuel, le modèle et les vérifications du banc hors ligne.
- [Apprentissage manuel](RETOURS.md) décrit les avis locaux sur les solutions et les propositions de vocabulaire.
- [Référentiel et détection](TERRAIN.md) précise les scénarios d’import, les localisations et les protections du brouillon.
- [Diffusion et mises à jour des sites](DIFFUSION.md) détaille les comparaisons de manifestes et la relecture du CSV dans les deux sens.
- [Guides Relais du poste](GUIDES.md) documente la gestion des versions, la recherche locale, les comparaisons 6.3.1 et les contrôles OCR sur PDF.
- [Copies de fichiers](FILES.md) décrit les limites du volet, les précautions de masquage et les comparaisons de `files.json`.
- [Word et Excel](OFFICE.md) décrit les lectures, la qualification croisée et les restrictions de `office.json`.
- [Profils des deux chats](PROFILES.md) décrit les limites et la comparaison des états et des empreintes de `profiles.json`.
- [Identité personnelle](IDENTITY.md) et clés exactes du calendrier.
- [Historique et examens](PAPER.md) détaille les tirages, la recherche sans le corrigé et la notation.
- [Lecture détaillée de la fiche](READING.md) précise les commandes, les filtres et les comparaisons de la référence.
- [Sauvegardes d’équipe](BACKUP.md) décrit la sélection, la portée locale et la comparaison avec SQLite.
- [Sources GLPI](SOURCES.md) décrit le catalogue local et les refus sur dépassement de limites.
- [Commandes du navigateur](NAVIGATION.md) et choix des profils de campagne.
- [Horaires et recettes](AUTOMATION.md) dans la fenêtre active.
- [Épreuve de l’assistant](ASSESSMENT.md) sur les fiches et précédents locaux.
- [Réglages et configuration portable](TRANSFER.md) pour les sources HTTPS et les versions privées du poste.
- [Préparations de matériel](FIELD.md) liées aux tickets du relevé vérifié.
- [Listes de tickets et simulation](LISTS.md) détaille les imports CSV et Excel et la résolution de 33 rôles.
- [Épreuves et sélecteurs Windows](TIMING.md) précise les calculs de durée et la vérification des cellules vides.
- [Recherche publique de Relais](PUBLIC.md) distingue les essais hors ligne des accès externes à la demande.
- [Journal des collectes](OPERATIONS.md) précise les droits, la reprise et les différences avec l’annulation globale.
- [Écrans et fermeture](SCREENS.md) décrit le placement Win32, les protections des saisies et les scénarios multi-écrans simulés.
- [Démonstration locale](DEMO.md) détaille les 60 exemples, leurs conversations et la restitution de la liste privée.
- [Modèles du poste](EQUIPMENT.md) décrit le choix du modèle local, les recommandations de mémoire et les limites du calcul de taille.
- [Conserver les alertes](INCIDENTS.md) décrit le journal optatif par site, les contrôles de concurrence et la relecture après chaque opération.
- [Fiches de savoir](STUDY.md) présente la lecture sur demande, les relectures et les retours sur une réponse.
- [Listes hors connexion](CACHE.md) documente la reprise après corruption, le contrôle du périmètre et l’effacement du cache de fichiers.
- [Synthèses et requêtes](SYNTHESIS.md) décrit les réglages, les identifiants exclus, les citations locales et les demandes refusées.
- [Titres proches et récurrences](MATCHING.md) précise les critères, les plafonds et la déduplication des observations.
- [Création de tickets](CREATION.md) décrit les limites du formulaire, les refus et les reçus relus.
- [Archives des objets](OBJECTS.md) décrit les profils, la découverte, la continuité des pages et les comparaisons SQLite et JSONL.
- [Lecture ciblée](ENRICHMENT.md) décrit la file persistante, les priorités, les motifs de refus et les résultats comparés.
- [Espace personnel](DOSSIERS.md) décrit les ouvertures, les déplacements de file et la conservation des notes.
- [Aperçu de la carte et copie des identifiants](MAPS.md) sur la page courante.
- [Fournisseurs d’itinéraires et de météo](SERVICES.md) pour la tournée locale.
- [Écarts entre liste et CSV](DIFFERENCES.md) sur les listes privées.
- [Dossiers Windows et export de la bibliothèque](CORPUS.md) au format JSONL.
- [Cellules, qualité des données et présentation des colonnes](QUALITY.md) pour les listes privées.
- [Interface d’origine](ORIGINAL.md) et [veille de Relais](POWER.md) décrivent la fenêtre par défaut, le pont local et les contrôles avec et sans modèle.
- [Inventaire et préférences](ORIGINAL.md#réglages-et-composants) détaille les contrôles du paquet détecté et de la configuration de démarrage.
- [Relevé et vues](RELEVE.md) détaille les huit champs, les changements de structure, le panier et la référence CSV de `records.json`.
- [Sélection, index et solutions](INDEXATION.md) décrit les parcours natifs et les comparaisons de `index.json`.
- [Effectifs, requêtes, tableaux et historique](ANALYSES.md) décrit les limites du client et les sorties de référence de `analytics.json`.
- [Alertes, assistant et réglages](ALERTES.md) documente les comparaisons sur la version publiée 6.3.1. Les lignes marquées `alerts.json` concernent des valeurs et des transitions précises. Une vérification du profil seule ne suffit pas pour compter une opération comme comparée.
- `conversation_reference.rs` compare le texte et les coordonnées de six recherches C# puis les lignes, les dates illisibles et les totaux de huit filtres. Ces filtres portent sur les passages d’une fiche. Les statistiques sur plusieurs fiches relèvent des essais Rust.
- `actions.json` concerne les libellés, les destinataires et les effets attendus des six écritures. La référence antérieure reste inchangée.
- `roundtrip-ordered.log` et `folderinterop.log` se trouvent dans `GLPI-Pilot-1d937b9-Rapports.zip`. Les deux clients y échangent des données fictives. Ces rapports concernent la révision précédente du transport.

## Reproduire sur des données fictives

Depuis la racine du dépôt complet, dans un répertoire de travail sans ancien fichier de sortie, régénérer les données avec le service C# du dépôt. L’option `--conversations` refuse de remplacer un fichier existant. L’adaptateur se trouve exclusivement dans le projet de tests de référence.

```powershell
dotnet run --project tests/RustReference/RustReference.csproj -c Release -p:PlaywrightPlatform=none -- --conversations "$PWD/verification-conversations.json"
if ($LASTEXITCODE) {throw 'Échec de la référence'}
if ((Get-FileHash ./verification-conversations.json).Hash -ne (Get-FileHash ./rust/parity/conversations.json).Hash) {throw 'Écart dans le jeu de référence'}
$env:GLPI_TEST_CHROMIUM = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft\Edge\Application\msedge.exe'
if (!(Test-Path $env:GLPI_TEST_CHROMIUM)) {throw 'Indiquer le chemin du navigateur Chromium'}
cargo test --locked --manifest-path rust/Cargo.toml -p glpi-pilot --lib --test conversation_reference --test operation_matrix -- --nocapture
cargo test --locked --manifest-path rust/Cargo.toml -p pilot-portal --bin pilot-portal -- --nocapture
cargo clippy --locked --manifest-path rust/Cargo.toml -p pilot-portal --all-targets -- -D warnings
```

Le test du navigateur local doit imprimer `DOM PASS`. Sans `GLPI_TEST_CHROMIUM`, seul ce passage est omis. Il emploie le lecteur du client sur un document synthétique à profil isolé, sans serveur. Deux pages de liste, un changement de filtre, un onglet Traitement, un mauvais identifiant et la recherche du symptôme dans le suivi sont contrôlés. Le document simule l’adresse du portail. Il ne valide pas l’authentification.

Sur Windows, construire et lancer le contrôle interactif du paquet selon `rust/README.md`. Attendre la ligne `timeline symptom date statistics verification and erase without POST ok` et le `PASS` final. La compilation croisée ne vérifie pas cette interaction.

## Étapes à qualifier

- Contrôler les grandes chronologies paginées, les onglets personnalisés et le changement de profil sur une installation de recette autorisée.
- Qualifier les indicateurs de délais et d’affectation, la persistance du journal, la signature Authenticode, l’installation et le retour arrière dans un environnement jetable.
- Comparer la fenêtre d’origine état par état, puis les parcours d’apprentissage manuel et OpenCode, avant de remplacer les traitements historiques.

### 1er janvier 2027 · Reprise sur une sélection gelée

Les treize appels de `collectionresume` complètent les neuf appels de `collectiondesk` pour `library.collection.resumePreview`. La comparaison porte sur la session, le dernier succès, l’installation, la fenêtre, la sélection et son inventaire. Le contrôle du journal avant et après lecture et le scénario de confirmation dans la fenêtre sont décrits dans [Sources et filtres](SOURCES-GUI.md). L’opération reste partielle.
