# Portage de GLPI-Pilot en Rust

Le portage avance en parallèle de l’application Windows. Une variante du client utilise la bibliothèque Rust pour les tickets, les profils et le chargement de l’interface. Elle reste destinée aux essais dans un dossier séparé. L’interface utilise HTML, CSS et JavaScript dans WebView2.

## Client Windows autonome en Rust

Le paquet **pilot-portal** lance une fenêtre Win32 écrite en Rust. Sur Windows x64, extraire le paquet dans un dossier neuf et lancer `pilot-portal.exe`. Le moteur Microsoft Edge WebView2 doit être installé. Avec la cible GNU, conserver le chargeur Microsoft signé `WebView2Loader.dll` à côté du programme.

1. Saisir la racine HTTPS de GLPI, par exemple `https://glpi.exemple.fr/glpi/`, sans nom de fichier, paramètres ou identifiants. Cliquer sur **Connexion**, puis se connecter dans le portail privé. Le profil actif doit autoriser la consultation technique.
2. Saisir un titre et choisir **Voir les tickets**, ou ouvrir un numéro. Afficher la colonne ID dans GLPI. La page doit présenter un seul tableau de tickets identifiable. Le client lit uniquement la page courante. Utiliser les commandes de pagination du portail et **Relire la page** après un chargement dynamique.
3. Choisir la synthèse, le traitement complet, un type d’événement ou les documents et relations. La recherche dans le contenu d’une fiche conserve la section et le numéro de ligne. Seules les entrées datées peuvent servir de dernière intervention. Les dates non reconnues restent visibles dans l’historique.
4. Choisir un lien observé en bas du volet. Le client vérifie à nouveau sa présence sur la fiche. Pour un document, choisir un nom neuf en conservant l’extension proposée. Le fichier est limité à 50 Mio. Un téléchargement refusé, annulé ou invalidé ne doit pas remplacer une copie précédente.
5. **Déconnexion** ferme la session privée locale. Les documents enregistrés restent sur le poste. Le volet Actions permet aussi des écritures réelles après confirmation de l’opérateur.

Le processus natif n’appelle ni .NET, ni Playwright, ni la DLL hybride. Le navigateur système exécute les adaptateurs DOM JavaScript de lecture et d’écriture du projet. Les opérations du volet passent par les commandes Win32. La page distante ne reçoit pas de pont de commandes. La navigation principale reste dans la racine choisie. Une authentification nécessitant une fenêtre secondaire ou une redirection vers une autre origine, les installations HTTP, les cadres secondaires, les redirections de documents et les fiches sans ID vérifiable restent hors du périmètre. Aucun serveur local ni port de débogage ne sont nécessaires.

### Construction et contrôle

Sur le HP, utiliser Rust x64 GNU avec LLVM-MinGW dans le PATH. Pour ce couple de versions, le lien GNU par défaut a produit une violation d’accès avant le démarrage. La compilation de référence emploie Clang, LLD et le runtime fourni par Rust. Le script de paquet applique ces réglages pour sa propre invocation. Pour lancer aussi les tests depuis la racine du dépôt complet, utiliser une console de développement PowerShell avec les commandes suivantes.

```powershell
$env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER = (Get-Command x86_64-w64-mingw32-clang.exe).Source
$env:RUSTFLAGS = '-Clink-self-contained=yes'
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml
cargo clippy --locked --workspace --all-features --all-targets --manifest-path rust/Cargo.toml -- -D warnings
.\rust\portal\Package.ps1 -Destination .\client-neuf
.\rust\portal\Check.ps1 -Client .\client-neuf\pilot-portal.exe -Reports .\controle-neuf
```

Sous OpenSSH, ajouter `-InteractiveDesktop` pour vérifier la fenêtre sur le bureau interactif du même utilisateur. La tâche de contrôle temporaire est supprimée en fin de test. L’option `--check` du binaire doit être lancée dans un dossier de rapport neuf. L’essai utilise le domaine réservé `glpi.invalid` et intercepte les réponses dans WebView2. Il ne consulte pas de compte réel. Les tests de contrat de l’espace de travail complet utilisent des sources C# comme référence. Une archive de construction réduite peut être contrôlée avec `cargo test --locked --manifest-path rust/portal/Cargo.toml`.

### Modifier une fiche

1. Ouvrir la fiche par numéro, puis afficher dans GLPI le formulaire voulu. Choisir **Actions GLPI**. Les actions prises en charge sont le statut, la priorité, l’affectation, le suivi, la tâche et la solution.
2. Choisir une seule action. Indiquer l’identifiant d’une option proposée ou le texte à transmettre. Pour les suivis et tâches, la visibilité doit être déterminée. Le volet refuse un formulaire ambigu ou non reconnu.
3. Choisir **Aperçu…**. Vérifier la destination, la fiche, le contenu avant et après, les autres champs, le public et les effets possibles. Le bouton par défaut est **Non**. Un aperçu expire après deux minutes. Le texte d’un ajout comporte une référence pour permettre la relecture.
4. Si l’opérateur confirme, le client contrôle le profil et compare le formulaire avec l’aperçu avant et après l’écriture durable d’une intention. Il prépare le corps dans WebView2, garde les champs d’authentification dans le navigateur, tente un POST et recherche le résultat avec un nouveau GET. Les autres actions manuelles de la page GLPI restent indépendantes de ce journal.
5. En cas de doute, consulter **Journal** et vérifier le ticket sur GLPI. Une réponse HTTP favorable seule ne prouve rien. Le journal interdit un nouvel envoi tant que l’opérateur n’a pas constaté le résultat et sélectionné **Vérification…**. Cette commande lève le blocage local sans réémettre le POST. Une intention restée sans conclusion après un arrêt brutal suit la même règle. La protection est limitée au compte Windows et au poste.

Les formulaires de la page principale doivent fournir un identifiant vérifiable. Les contrôles hors liste, les formulaires concurrents pour la même action, les pièces jointes à transmettre et les aperçus trop longs nécessitent de rester dans GLPI. Les installations qui affichent leurs historiques ou affectations uniquement par chargement différé peuvent exiger une vérification manuelle.

### Volets de travail

- **Assistant** recherche les fiches embarquées ou lance une génération locale dans un processus séparé. La question et la fiche source passent par un tube nommé. La génération n’obtient aucun accès aux commandes du client. L’historique limité reste en mémoire. **Effacer** le vide. La reconnaissance de texte Windows lit un fichier PNG, JPEG ou BMP choisi par l’utilisateur. Corriger le texte et retirer les données sensibles avant toute question.
- Pour la génération, placer le pack vérifié dans `Relais` ou `wad\relais` près du programme, avec les sous-dossiers `bin` et `models`. Le moteur et les poids sont contrôlés par empreinte. Les fiches restent utilisables sans le pack. L’archive légère n’embarque pas le modèle.
- **Assistant • analyse** travaille sur les colonnes d’une liste visible. Par exemple, préparer « tickets en attente par statut » ou « tickets dont le titre contient "VPN" ». Vérifier le périmètre, puis choisir **Calculer**. Toute modification du texte ou de la lecture invalide la préparation. Les requêtes inconnues et colonnes ambiguës sont refusées. **Tableau de bord** indique la répartition des statuts de la page.
- **Dossiers locaux** conserve sur demande une copie du texte visible sans les fichiers joints. Les copies, notes, brouillons, épingles, rappels et positions de file utilisent DPAPI pour le compte Windows dans `%LOCALAPPDATA%\GLPI-Pilot\dossiers`. Ils restent après déconnexion. Indiquer le même site et le numéro voulu pour rouvrir une copie hors ligne. La relève et la comparaison de lignes ne transmettent rien. Une ligne absente peut correspondre à un onglet masqué.
- **Ma journée**, **Agenda** et **File de travail** reprennent ces copies. Les rappels utilisent l’heure locale du poste et sont consultés dans ces volets, sans service en arrière-plan. **Profils et moteur** permet de réduire le rôle dans la fenêtre sous le plafond existant. Un changement ferme la session. Le verrouillage Windows invalide le contexte de travail.

### Travailler en équipe

1. Indiquer la racine HTTPS de l’installation. Dans **Administration**, un administrateur peut initialiser un dossier vide réservé à une équipe. Pour rejoindre une équipe, choisir **Équipe • synchronisation → Associer un registre existant** et saisir le chemin absolu du dossier parent de `GLPI-Pilot-Shared`. Contrôler les droits de ce dossier dans Windows. Les contributions publiées y sont lisibles en clair. Utiliser un dossier distinct par installation.
2. Préparer une note, une connaissance, un commentaire ou une affectation. Pour les deux derniers, saisir le numéro de ticket, le titre et le contenu sur trois lignes. Ces contributions servent à la coordination de l’équipe. Pour modifier le ticket sur le serveur GLPI, utiliser **Actions GLPI**. Les dossiers privés, les coordonnées, les brouillons et les identifiants de connexion restent hors du journal.
3. **Recevoir les changements** lit le registre. **Publier et recevoir** demande un accord par proposition avant de commencer. Chaque contribution validée a son propre reçu. En cas d’arrêt, les transactions déjà acceptées restent enregistrées. Après une coupure, réessayer la synchronisation avec le même dossier. **État et conflits** montre les deux versions. Copier l’identifiant de la contribution puis choisir la version. Une proposition locale conservée devra être publiée. Traiter les propositions et les conflits avant de détacher le registre.
4. **Calendrier partagé** affiche les interventions avec leur numéro de révision. Les boutons d’édition préparent une proposition locale. Pour la partager, utiliser **Publier et recevoir**. Les lots atomiques, y compris les conflits, sont relus sur chaque poste. Les ressources et documents métiers spécialisés restent en lecture seule. Un journal altéré, remplacé ou incompatible suspend l’échange.

Le registre v1 utilise le verrou Windows du client de référence, une chaîne SHA-256 et des reçus. Ces contrôles détectent des incohérences. Les droits Windows déterminent qui peut écrire dans le dossier. Prévoir un système de fichiers qui respecte les verrous exclusifs et les renommages atomiques. Le cache local protégé par DPAPI est limité à 16 Mio, le journal lu à 64 Mio et 100 000 transactions. Un dossier de synchronisation différée peut produire deux copies concurrentes. La qualification sur le partage réseau de destination reste à faire.

### Collecte et conversations

Une session technique GLPI ouverte est nécessaire. Le volet **Collecte et conversations** demande confirmation avant de parcourir la liste des tickets accessibles. L’opération remplace la collecte précédente et navigue dans l’onglet du portail. Elle n’utilise aucun des boutons d’écriture, aucun mot de passe supplémentaire et aucun serveur intermédiaire.

1. Afficher les colonnes ID et Titre, si possible avec Statut, Date d’ouverture et Dernière modification. Enregistrer tout travail en cours dans le portail avant de commencer. Sélectionner **Collecter titres et conversations**. Le lecteur demande tous les statuts hors corbeille dans le périmètre autorisé. Il refuse les restrictions supplémentaires détectées dans le formulaire. L’ordre croissant des identifiants, les compteurs disponibles et le contexte d’entité et de profil sont contrôlés.
2. Chaque fiche est ouverte par son numéro. Si nécessaire, le lecteur peut activer un unique onglet Traitement reconnu par l’adaptateur existant. Une seconde lecture de l’index vérifie les titres et les indicateurs de version disponibles. Les résultats restent inaccessibles tant que cette vérification n’est pas finie. **Arrêter** ferme la session. Naviguer, se déconnecter ou verrouiller Windows efface le résultat en mémoire.
3. Choisir **Chercher un symptôme** pour rechercher dans les titres, descriptions, suivis, tâches et solutions, ou **Chercher dans les suivis** pour ne voir que les suivis. Exemple de saisie `écran bleu;2026-03-01;2026-03-31`. Une borne peut rester vide. Les dates sont incluses, en heure locale affichée dans GLPI. Le titre et la description de la fiche utilisent la date d’ouverture. Les événements utilisent leur propre date. Les dates absentes ou illisibles sont comptées et exclues si une période est demandée. Les lignes privées ou ambiguës sont exclues. Une visibilité absente sur une ligne technique visible entraîne une réserve.
4. **Statistiques par statut et date** compte séparément les tickets et les passages. Un ticket comportant trois suivis correspondants compte une seule fois dans son statut. Le calcul porte sur toutes les correspondances même si le texte affiché atteint 512 Kio. Les mêmes filtres existent dans **Tickets • PostgreSQL et dossier** pour les dernières copies reçues. La recherche locale ignore le journal historique, les variantes de conflit et les propositions non publiées.

La collecte en mémoire ne modifie ni la bibliothèque ni les données GLPI. Elle est bornée à 100 000 tickets et à un budget estimé de 64 Mio, avec un maximum de 1 000 tickets par page, 4 000 lignes par fiche et 2 Mio par réponse de lecture. En cas d’ordre instable, de refus d’accès, de délai dépassé ou de limite bloquante, elle s’interrompt. Un total non communiqué, des éléments repliés ou des onglets non reconnus empêchent de certifier l’exhaustivité. Le compteur de réserves et les exclusions accompagnent la recherche. Deux index identiques ne garantissent pas une photographie transactionnelle du serveur.

La [matrice des 537 opérations](parity/operations.tsv) et le [protocole de comparaison](parity/LECTURE.md) distinguent les fonctions du client autonome, les contrôles croisés et les travaux restants.

### Indicateurs, alertes et assistant

Dans **Collecte et conversations**, terminer une collecte puis ouvrir **Indicateurs de la collecte**. Pour suivre le nombre de tickets en attente, choisir **Alertes • régler ou retirer une règle**, saisir `File;pending;gte;5;value;1;1`, appliquer, puis choisir **Alertes • évaluer ce relevé**. Les alertes portent sur toute la liste contrôlée. Les recherches par symptôme restent indépendantes.

Dans **Assistant**, l’option **Je préfère envoyer une demande** prépare un texte local. Aucun envoi automatique. Les définitions apprises sont saisies et confirmées individuellement sur un site par un profil technique. Le diagnostic OpenCode lit les informations d’installation. Dans **Administration**, la règle locale de signature est indépendante de la mise à jour de la version historique.

Le [guide du lot](parity/ALERTES.md) détaille les mesures, les limites, la référence 6.3.1 et les tests à rejouer sur Windows.

### PostgreSQL et bibliothèque de tickets

Dans **Équipe • synchronisation**, choisir **PostgreSQL • associer l’équipe** ou initialiser le partage avec un compte administrateur. Dans **Tickets • PostgreSQL et dossier**, associer séparément la bibliothèque à une base ou au dossier d’équipe. Le choix reste lié à l’installation. Vérifier la destination avant de l’associer. Le client refuse un changement automatique d’identité ou un recul des révisions.

- Saisir par exemple `db.example.org;5432;pilot;technicien`. Vérifier le nom du serveur, de la base et de l’utilisateur. Saisir le mot de passe exclusivement dans la boîte Windows à chaque échange. Le client exige TLS et la validation du certificat par Windows. Les droits SQL sont gérés sur le serveur. Seul l’administrateur peut demander la création des tables v1 dans le schéma public. Réserver la base et le dossier aux lecteurs autorisés.
- **Recevoir toutes les révisions** réplique les documents publics de l’installation, leur historique et les versions concurrentes. Les onglets, sections, éléments observés, données de couverture et confirmations du document v1 sont conservés. Une page PostgreSQL de 100 révisions au maximum est validée avec son curseur dans une transaction locale. Si une page échoue, relancer la réception après correction. Le dossier partagé utilise le journal v1. Le poste conserve les enregistrements sous DPAPI dans `tickets.redb`. Une fiche JSON est limitée à 8 Mio.
- **Consulter une copie** ou **Historique et conflits** accepte le numéro du ticket. Les pièces jointes binaires restent séparées. La réplication de la bibliothèque ne parcourt pas le serveur GLPI pour y collecter des tickets.
- **Préparer la fiche ouverte** copie uniquement les sections visibles. La fiche est marquée partielle. Les notes privées du poste sont exclues. Pour envoyer cette proposition aux lecteurs de la bibliothèque, choisir **Publier cette proposition**, saisir son numéro, relire l’aperçu puis appliquer une seconde fois dans les deux minutes et confirmer. Une reprise après coupure réutilise le même identifiant de publication. Les versions concurrentes restent consultables. Cette opération ne modifie aucun ticket sur GLPI.

### Modifier le calendrier partagé

Dans **Équipe • synchronisation**, choisir **Intervention • créer**. Saisir le titre, puis l’horaire sur la deuxième ligne et les notes publiques sur les suivantes.

```text
Permanence
2027-03-22T09:00;2027-03-22T10:00;Europe/Paris;tech;;;planned;weekly;1;3;1,3;
Accueil de l’équipe
```

L’ordre des champs est début, fin, fuseau, participants séparés par des virgules, décalages UTC de début et fin en minutes, état. Les décalages lèvent les ambiguïtés du changement d’heure. Pour une journée entière, utiliser deux dates sans heure avec une fin exclue. Les cinq derniers champs facultatifs de récurrence donnent la fréquence (`daily`, `weekly`, `monthly`), l’intervalle, le nombre, les jours ISO et la date de fin incluse. L’exemple programme trois interventions les lundis et mercredis.

- **Intervention • modifier** charge le formulaire avec l’identifiant seul. Conserver la ligne d’identité et de révision. Pour annuler la série, fournir cette ligne à **Intervention • annuler**.
- Pour déplacer une occurrence, saisir `identifiant;révision` puis, en deuxième ligne, par exemple `2027-03-24T09:00;2027-03-25T10:00;2027-03-25T11:00`. Pour l’annuler ou la rétablir, garder uniquement le début d’origine sur cette deuxième ligne. **Calendrier • dates et durées** vérifie les dates et affiche les 50 premières. Les séries scindées restent protégées. Les heures locales inexistantes sont refusées.
- Vérifier les notes et les dates avant publication. Une modification concurrente demande de choisir explicitement la version à retenir. Le calendrier partagé et l’agenda privé du poste restent distincts.

### Vérifier la réplication en local

Sur un HP Windows de test, dans Windows PowerShell 5.1, lancer `.\rust\portal\Check-Postgres.ps1 -Bin 'C:\PostgreSQL\17\bin'` en adaptant le chemin des outils. Le script crée une grappe temporaire vide sur 127.0.0.1, utilise des données fictives, lance le test Rust, arrête PostgreSQL et retire son dossier. Sans ce script, le test ordinaire vérifie la configuration sans démarrer de serveur. Le contrôle de compatibilité croisée avec le client historique utilise en plus les suites C# et un adaptateur de test externe. Aucun de ces outils C# n’est nécessaire à la construction du client autonome.

### Carte et tournées

- Dans **Administration**, saisir par exemple `PAR;Paris;48,85;2,35` ou importer le CSV UTF-8 séparé par des points-virgules du référentiel GLPI-Pilot. Seuls les champs `Type`, `Id`, `Nom`, `Latitude` et `Longitude` des villes et sites alimentent la carte. Les bâtiments et les contacts sont exclus. Un site sans coordonnées garde cet état.
- Dans **Carte et tournées**, entrer une suite comme `PAR,LYO` pour enregistrer une tournée. Pour les identifiants importés, inclure le préfixe affiché, par exemple `site:12`. Le parcours suit l’ordre saisi, avec des distances à vol d’oiseau. **Lieux à proximité** accepte par exemple `PAR;15` pour un rayon de 15 km. Le fond Natural Earth provient du paquet.
- **Tickets de la page par lieu** regroupe la dernière liste ouverte par correspondance exacte du nom après normalisation. Choisir la colonne de lieu si plusieurs existent. Les valeurs ambiguës et absentes sont comptées séparément. Les titres des tickets ne servent pas à deviner une ville. Aucun envoi vers un service de géocodage.
- L’export JSON contient les repères en clair. Un import remplace les lieux et efface la tournée après sauvegarde. Les archives de carte et celles de dossiers privés sont séparées, liées au site et protégées par DPAPI pour le compte Windows. L’administration des dossiers privés affiche les volumes, sauvegarde et vérifie l’état précédent avant une restauration ou une remise à zéro. Utiliser le nom exact de l’archive listée. Le journal d’équipe, les écritures GLPI et les profils ne sont pas restaurés avec ces copies.

### Contrôle du partage

Le test Rust `shared_workspace_interop` rejoue trois transactions synthétiques de `FolderTeamWorkspaceReplica` conservées dans `portal/tests/calendar.ndjson`. Elles couvrent deux interventions, une mise à jour et un lot en conflit. Avec le chemin de `SharedFolderChecks.dll` dans `GLPI_SHARED_FOLDER_ORACLE`, le même test ajoute deux passages réels du programme de référence autour d’une publication Rust. Seule cette comparaison optionnelle utilise .NET. La suite autonome utilise le journal enregistré.

### Vérification et limites

Le contrôle `Check.ps1` utilise une installation fictive interceptée. Il vérifie les six POST, la mutation d’une option, du ticket, du destinataire ou d’un autre champ, les clics concurrents, une erreur 503 et un HTTP 200 sans preuve. La commande `-WithAssistant` ajoute la génération, son annulation et la lecture d’une image synthétique. Elle nécessite le pack `Relais` à côté du client et une langue OCR Windows. Les tests de la référence `parity/actions.json` comparent les libellés, audiences et effets du client historique.

Les 537 noms de `parity/operations.txt` sont un inventaire. Le client Windows autonome ne reproduit pas tout ce contrat. Les comptes et formulaires d’une installation GLPI réelle restent à qualifier. Restent notamment la collecte exhaustive des onglets depuis le portail, les séries scindées, les ressources et les documents métiers partagés, les règles de détection géographique, la collecte, les analyses avancées, le déploiement et les mises à jour. Le dépôt conserve le client historique comme référence. Le paquet autonome se construit sans C# ni Playwright et utilise encore WebView2, les adaptateurs JavaScript et le moteur llama.cpp facultatif.

## Client Windows avec bibliothèque Rust

L’option MSBuild `PilotRust=true` raccorde le client GLPI-Pilot à `pilot_desktop.dll`. Le démarrage ordinaire sans cette option garde le chemin C#. Le client hybride garde WinForms, WebView2, les gestionnaires existants, les formats de fichiers et les confirmations d’écriture. L’exécutable `pilot-native.exe` reste un essai autonome de l’assistant hors ligne.

- Rust fournit les 188 ressources intégrées de l’interface via WebView2, sans serveur. Les messages du document local passent par le contrôle de l’origine, de l’enveloppe et du registre des opérations. Le client transmet ensuite le JSON d’origine au répartiteur C# pour préserver les nombres et les noms de propriétés.
- Le rôle considéré par Rust vient de l’affectation du compte Windows, de son plafond et du choix local. Les changements de profil restent soumis aux contrôles de verrouillage et de simulation. Le client Windows garde la persistance, la relecture des règles Windows et l’invalidation des actions déjà préparées.
- Rust choisit le profil de source par identifiant, retrouve la ligne d’un ticket par numéro, réconcilie les sélections après actualisation et filtre les listes de tickets et dossiers conservés. Le routage de l’assistant distingue une demande de résumé d’une demande d’aide. La session GLPI, l’envoi des requêtes dans le navigateur, la lecture du document retourné et les écritures restent en C#.
- Dans **Ma journée**, Rust sélectionne les dossiers selon les sept filtres, tient compte de la mise en attente et calcule les rappels échus. Le contrôle avant notification réutilise la même règle. Un report qui se termine maintenant laisse passer le rappel. Un acquittement à l’heure exacte du rappel le masque. Les notifications restent dans le client Windows.
- Pour le résumé de session, Rust décide quelles priorités, échéances et évolutions signaler. Le client rapproche les dossiers par clé, valide la comparabilité des relevés et formate les lignes en français. Les dates de rappel représentent un instant UTC. Les échéances du relevé suivent l’heure locale du poste. Seuls les indicateurs, codes et dates nécessaires passent dans ces deux appels, par lots de 512 dossiers au maximum.
- Les échanges restent en mémoire, dans le processus du client. L’adaptateur traite les lignes par lots et ne journalise pas les messages. La DLL est chargée par son chemin absolu dans le dossier du client. Garder l’exécutable et la DLL issus de la même construction.

### Connecteurs de lecture GLPI

Avec `PilotRust=true`, la bibliothèque construit les paramètres de recherche de l’assistant et de l’index. L’assistant conserve les groupes de critères et peut trier sur la date de modification. L’index utilise des critères à plat et un tri par identifiant croissant. Le navigateur choisit l’origine de la requête et vérifie indépendamment les champs et le périmètre du formulaire reçu. La DLL ne reçoit ni les cookies de session ni l’adresse du portail.

Pour ouvrir une fiche ou vérifier une redirection, Rust contrôle l’identifiant numérique strict. Une référence extraite d’un titre ou de texte libre ne suffit pas pour autoriser cette lecture. C# vérifie toujours l’installation, la route, les paramètres de consultation et l’identité demandée.

Lors d’un changement de taille de page, le client transmet à Rust les identifiants et les compteurs observés. Il remplace le périmètre et les intitulés des colonnes par des codes d’égalité locaux. Rust vérifie la stabilité de la page, signale les pertes et doublons et n’accepte une hausse du total initial que dans les conditions d’inventaire prévues. Le navigateur conserve la restauration du filtre et la gestion de l’annulation.

### Connexion, réseau et écritures

Dans la variante hybride, `rust/src/session.rs` choisit la suite du parcours SSO à partir des états observés dans la page et des délais. Un mot de passe ou une validation humaine visible suspend la reprise. La restauration des filtres est limitée à une tentative, la recherche de la cible à trois reprises et le rafraîchissement du portail à deux. La saisie, le fournisseur d’identité et les cookies restent dans le navigateur.

**Session navigateur**. La bibliothèque `rust/src/browser.rs` choisit l’ouverture, la réutilisation ou le remplacement du profil selon le navigateur et l’installation. Elle distingue une redirection SSO, une validation humaine, un repère de connexion et un tableau utilisable. L’hôte sérialise l’ouverture et la fermeture du profil. Un changement de profil ou d’entité observé dans un autre onglet invalide la preuve de connexion au portail d’assistance. Après le SSO, si l’ancienne adresse est introuvable, le client essaie à nouveau `/Helpdesk`.

**Listes et fiches des tickets**. Dans la version hybride, `rust/src/reading.rs` reçoit les identifiants et les codes de statut observés sur la page, les dimensions des sections, les bornes de pagination et les dates et indicateurs des événements. Le navigateur reste nécessaire pour découvrir les contrôles visibles, vérifier les filtres et les droits, ouvrir les onglets et lire le contenu dynamique. Les commandes de lecture Rust ne contiennent ni texte des tickets, ni noms des personnes, ni cookies, ni adresses du portail.

- Une liste native peut contenir jusqu’à 1 000 lignes. Rust vérifie les identifiants sur toute la page, même au-delà de la tranche demandée. Il détermine quelles lignes garder, si une seconde page doit compléter la réponse de 25 tickets et où reprendre. Un ticket déjà montré consomme sa position. Le client conserve la recherche, la session, le périmètre et la date d’expiration associés au curseur.
- Pour chaque section de fiche, Rust vérifie le nombre de lignes attendu et la largeur de chaque ligne. Il distingue les sections complètes des sections limitées. Dans l’assistant, il contrôle aussi la succession des plages d’un onglet et la position du lien suivant. Le client revérifie les contrôles dans la page avant tout clic.
- Pour une chronologie, le client identifie les solutions et les contestations sur le contenu complet. Rust repère la première contestation applicable à chaque solution, y compris si la date est absente ou identique. Le classement Rust garde en priorité les résolutions vérifiées avant de limiter les extraits. Les contrôles de visibilité, les réserves et la mise en forme restent dans l’hôte C#.

**Décodage des champs et du traitement**. La variante hybride utilise `rust/src/decoding.rs` sur les fiches du navigateur. Les commandes `glpiFields` et `glpiTimeline` traitent des lots d’au plus 256 lignes. Le navigateur exclut les éléments masqués ou sensibles, lit uniquement les choix sélectionnés et utilise l’éditeur enrichi visible associé à la description. Le moteur reçoit les types des contrôles et les marques structurelles. Il fournit les valeurs des cases et des boutons radio sans libellé et indique les emplacements des valeurs à conserver. L’hôte assemble les cellules dans leur ordre d’origine, y compris les valeurs vides et les sauts de ligne.

Rust distingue les descriptions initiales, suivis, tâches, solutions, documents, validations et autres événements. Un verrou ou une indication privée prévaut. Une marque inconnue rend l’audience ambiguë. Une audience absente reste vide. La mention de refus exige une solution dont le cadre porte la classe `refused`. Les mots « public » ou « refusée » dans la prose ne suffisent jamais. Les vérifications d’accès, de partage et de contestation de l’assistant restent actives après décodage. Pour une ligne identifiée comme description, `glpiDescription` choisit les colonnes de valeur ou le corps de la chronologie. Une description de chronologie privée, ambiguë ou incomplète est écartée.

Les deux variantes de `TicketDetailChecks --only-ticket-reads` utilisent les mêmes pages fictives. Les cas couvrent notamment les champs mixtes, le texte enrichi, les indications contradictoires, les solutions acceptées qui citent un ancien refus et une coupure de section au-delà du premier lot.

**Échéances et références de la fiche**. Dans la variante hybride, `rust/src/observations.rs` détermine si une tâche est terminée et si elle était en retard au moment de la lecture. Il utilise l’échéance explicite, puis la fin planifiée uniquement si l’échéance est absente. Une date explicite illisible bloque ce remplacement. Une échéance égale à l’heure de lecture n’est pas dépassée. Une date de création, un début planifié ou un état inconnu ne suffisent jamais à confirmer un retard. Le client conserve la lecture des libellés, des dates et du fuseau, et précise la source dans les résultats.

La fiche et la bibliothèque partagent le filtre de liens visibles. Les références à une autre installation, au ticket lui-même, à une action ou à un formulaire de création sont écartées. Un lien cité dans le texte d’un commentaire ne suffit pas à établir une relation. Les références de document et de fiche sont revérifiées à l’utilisation. L’hôte vérifie l’origine et le chemin, puis transmet à Rust les identifiants numériques, le type d’objet, le résultat de comparaison du chemin et des paramètres limités à une liste autorisée. Les URL, les libellés et les données de session restent dans l’hôte.

Une pièce jointe peut être référencée par `docid` seul sur une fiche. Si le lien comporte `tickets_id` ou le couple `itemtype=Ticket` et `items_id`, ils doivent correspondre à la fiche. Une redirection ne peut pas retirer ce rattachement. La lecture n’ouvre aucun lien et ne télécharge aucun fichier. Pour l’archivage, Rust conserve uniquement les extensions prévues, avec repli sur `.bin`. L’hôte vérifie les empreintes des copies locales et conserve les versions modifiées. L’écriture et le nettoyage du fichier de transfert restent locaux.

Les quatre cas du groupe « Références » de `TicketDetailChecks --only-ticket-reads` couvrent ces règles avec des pages et fichiers fictifs. Ils sont exécutables sous Windows avec ou sans `GLPI_PILOT_RUST`. Les tests du cœur Rust sont intégrés aux contrôles de l’espace de travail Cargo.

**Lectures authentifiées sur Edge et Chrome**. Dans la variante hybride, `rust/desktop/src/authenticated.rs` pilote les GET, les redirections, les lectures et les écritures successives via l’entrée native `pilot_authenticated_v1`. Le pilote ouvre un onglet technique vide dans la session dédiée et le relie au protocole DevTools de Chromium par Playwright, sans ouvrir de port de débogage. Il intercepte la demande et la réponse avant affichage. Chromium effectue les échanges réseau et gère TLS et les cookies. Le moteur Rust reçoit seulement des métadonnées filtrées et les blocs à traiter. Les URL, les valeurs des cookies et les en-têtes complets restent hors du protocole natif.

- Pour une pièce jointe, le moteur accepte trois redirections au maximum, vérifiées une par une par l’hôte. Le délai couvre toute la chaîne. Le moteur demande des blocs de 64 Kio au plus, limite les octets transmis au fichier temporaire à 50 Mio et contrôle la taille annoncée si le contenu n’est pas compressé. En cas d’annulation, de changement de session, de réponse partielle ou de page de connexion, le document existant est préservé.
- Pour les onglets AJAX de la base de connaissances et de la FAQ, la taille maximale est de 2 Mio et toute redirection est refusée. Le client lit les fragments HTML dans un modèle inerte. La lecture vérifie le profil et l’onglet d’origine avant de restaurer la recherche précédente. Une modification faite entre-temps dans GLPI est conservée.
- La version de référence et Firefox conservent le téléchargement par `APIRequest` et les requêtes de page. Les formulaires, la navigation dans les tickets et la connexion interactive utilisent encore Playwright. Un échec du transport par blocs ne déclenche aucune seconde tentative par un autre transport.

**Recherche publique sur Windows**. La variante Rust envoie les recherches explicites vers Microsoft Learn et Wikipédia via WinHTTP. Le filtrage de la question et la sélection des résultats restent en C#. Seuls un numéro de fournisseur et la question publique encodée passent à la fonction native `pilot_public_get_v1`. Elle utilise des destinations HTTPS fixes, sans cookie, authentification automatique ni redirection. Elle accepte une réponse JSON de 512 Kio au maximum. Cet appel réseau est distinct du répartiteur JSON, qui peut être appelé deux fois pour dimensionner sa réponse. Sur les autres plateformes et dans la variante de référence, le client utilise HttpClient.

Pour créer un ticket, changer son statut, sa priorité ou son attribution, ou ajouter un suivi, une tâche ou une solution, la confirmation reste obligatoire. La page conserve ses champs natifs et sa protection CSRF. Rust vérifie les conditions d’envoi et classe les requêtes. Le client réserve une autorisation par formulaire, la consomme atomiquement avant de transmettre le POST et la révoque en cas d’annulation. Le formulaire de création exige une navigation depuis le cadre principal. Les actions acceptent aussi un envoi AJAX depuis le cadre inspecté. Une réponse suivie d’une redirection JavaScript peut charger deux pages. Le délai de lecture de la notice couvre ces deux chargements, dans la limite de douze secondes. Un résultat incertain impose une vérification manuelle et ne relance jamais l’écriture.

### Construire et vérifier

Depuis la racine du dépôt, sur Windows avec le SDK .NET 10 du dépôt et Rust x64, les commandes suivantes utilisent la cible MSVC et des répertoires neufs. La compilation croisée GNU est également possible. Dans ce cas, adapter le chemin de la DLL.

```powershell
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml
cargo build --locked --release --manifest-path rust/Cargo.toml -p pilot-desktop --target x86_64-pc-windows-msvc
$dll = (Resolve-Path .\rust\target\x86_64-pc-windows-msvc\release\pilot_desktop.dll).Path
$common = @('publish','src/GlpiPilot/GlpiPilot.csproj','-c','Release','-r','win-x64','--self-contained','true','-p:PilotRust=true',"-p:PilotRustLibrary=$dll",'-p:PublishSingleFile=false','-p:EnableCompressionInSingleFile=false')
dotnet @common -o .\artifacts\bureau
dotnet @common -p:PilotRustChecks=true -o .\artifacts\bureau-controle
dotnet publish tests/WorkplaceBridgeChecks/WorkplaceBridgeChecks.csproj -c Release -r win-x64 --self-contained true -p:DefineConstants=GLPI_PILOT_RUST -p:PlaywrightPlatform=win -o .\artifacts\bureau-tickets
Copy-Item $dll .\artifacts\bureau-tickets
$env:GLPI_TEST_CHROMIUM = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft\Edge\Application\msedge.exe'
.\artifacts\bureau-tickets\WorkplaceBridgeChecks.exe
.\artifacts\bureau-tickets\WorkplaceBridgeChecks.exe --connectors
.\artifacts\bureau-tickets\WorkplaceBridgeChecks.exe --creation
```

Le paquet de test attend aussi `RelaisLiveChecks` dans le dossier `live` et `TicketDetailChecks` dans `details`. Pour rejouer uniquement les lectures dans Edge avec le même moteur Rust que le client, utiliser les commandes suivantes après avoir défini `$dll` et `GLPI_TEST_CHROMIUM` comme ci-dessus.

```powershell
foreach ($project in @('RelaisLiveChecks', 'TicketDetailChecks')) {
    $out = Join-Path '.\artifacts' $project
    dotnet publish "tests/$project/$project.csproj" -c Release -r win-x64 --self-contained true -p:DefineConstants=GLPI_PILOT_RUST -p:PlaywrightPlatform=win -o $out
    Copy-Item $dll $out
    & (Join-Path $out "$project.exe") --only-ticket-reads
    if ($LASTEXITCODE) { throw "Échec de $project" }
}
```

Le scénario `WorkplaceBridgeChecks --authenticated` de la variante hybride teste les lectures par blocs et les articles avec un profil Chromium jetable et des réponses interceptées. Aucun serveur local ni compte GLPI n’est nécessaire. Ces mêmes scénarios sont inclus dans `--creation` pour le paquet Windows. Le banc `TicketDetailChecks --documents` vérifie séparément le chemin de compatibilité et le traitement des réponses tardives.

La commande `--creation` contrôle les réponses HTTP, l’envoi concurrent, l’annulation et les créations sur des formulaires fictifs. Le paquet de contrôle Windows ajoute `AutomationChecks` avec le filtre `SSO` et `TicketDetailChecks` avec le filtre `Actions :`. Les deux hôtes utilisent la même commande de publication que `WorkplaceBridgeChecks`, dans des dossiers séparés avec la même DLL. L’option `--documents` de `TicketDetailChecks` remplace uniquement les réponses de l’API Playwright pour vérifier les redirections, les refus et la préservation des fichiers existants. Les tests de session interceptent les requêtes dans le navigateur. Ils ne nécessitent ni portail réel ni compte GLPI.

La suite Windows prépare les requêtes WinHTTP sans les envoyer par défaut. Pour tester également les deux services publics depuis le client de contrôle, activer explicitement `-PublicHttp` sur `Run.ps1` ou lancer `WorkplaceBridgeChecks.exe --public-http` dans le paquet Rust. Ce test envoie uniquement « Windows 11 » et rapporte le nombre de résultats acceptés par fournisseur. Il réussit si au moins un fournisseur renvoie un résultat utilisable.

La commande `--connectors` utilise Chromium ou Edge avec des réponses GLPI fictives interceptées par Playwright. Elle reprend les contrôles de pagination de `TicketLibraryAcquisitionChecks` et les parcours de `TicketSearchIndexChecks`. La variante Rust compare aussi les requêtes encodées aux constructeurs C# et vérifie les identifiants et les adresses de fiches. Le script Windows enregistre cette suite séparément dans `connectors.log`.

Le test d’intégration lit le dossier `web` de la racine pour vérifier chaque ressource, puis pilote tout le document dans Chromium avec un adaptateur de fenêtre simulé. `PILOT_CHECK_SCREENSHOTS` peut désigner un dossier neuf pour les captures. Sous macOS, placer `libpilot_desktop.dylib` près de l’assembly de test et utiliser la variante Playwright de l’architecture locale.

Lancer séparément `RustWindowChecks.exe` dans un dossier vide sur un PC Windows avec WebView2 Evergreen. Cette variante utilise un profil temporaire, deux tickets fictifs et une fenêtre WinForms réelle, sans port de débogage. Elle doit afficher les huit rubriques, retrouver le ticket demandé malgré une ligne périmée, refuser la lecture en profil Utilisateur et repasser en Technicien. Le test vérifie aussi la file personnelle, les favoris et le report puis l’acquittement d’un rappel. Vérifier le code de sortie et les captures.

Le script `tests/RustWindowChecks/Run.ps1` regroupe ces deux contrôles, les exécutables de test Rust et la comparaison de référence dans le paquet Windows de test. Utiliser un dossier neuf. Dans une session SSH Windows sans bureau (session 0), ajouter `-InteractiveDesktop` pour ouvrir uniquement la fenêtre de contrôle sur le bureau du même compte déjà connecté. Le script refuse tout autre compte. Il utilise une tâche Windows sans déclencheur, sans élévation et sans mot de passe enregistré. Il la supprime à la fin et conserve la confirmation dans `desktop-cleanup.txt`. Sans cette option, l’ensemble des contrôles reste dans la session courante.

## Essayer depuis la racine du dépôt

Le projet utilise Rust édition 2024. Cargo lit les dépendances figées dans `rust/Cargo.lock`. Une première compilation peut nécessiter un accès au registre. Avec les dépendances en cache, ajouter `--offline` aux commandes Cargo.

```sh
cargo test --locked --manifest-path rust/Cargo.toml --all-features
cargo build --locked --manifest-path rust/Cargo.toml --features checks --bins
rust/target/debug/glpi-pilot inventory
echo "Mon clavier est en QWERTY" | rust/target/debug/glpi-pilot search
```

Sous Windows, les exécutables portent l’extension `.exe`. La recherche lit une question sur l’entrée standard et renvoie un tableau JSON. Elle n’ouvre ni session ni base de tickets. Les vecteurs livrés sont lisibles. Le calcul du vecteur d’une demande et le reclassement par modèle restent à intégrer.

## Assistant natif Windows x64

`pilot-native.exe` ouvre une fenêtre Win32 distincte de l’application installée. Une question déclenche la recherche dans les fiches publiques intégrées. Relais propose une réponse en français à partir de la première fiche. Le bouton **Lire la fiche** affiche le texte d’origine. Vérifier ce texte avant d’appliquer un conseil de l’IA. **Entrée** envoie, **Échap** annule. Fermer la fenêtre interrompt aussi le calcul.

### Lancer la fenêtre

Depuis la racine du dépôt, sous Windows avec Rust et un pack Relais de test déjà extrait, utiliser PowerShell.

```powershell
cargo build --release --locked --manifest-path rust/Cargo.toml --features checks --bin pilot-native
$exe = ".\rust\target\release\pilot-native.exe"
$pack = "C:\Essai\wad\relais"
& $exe $pack qwen3.5-2b
```

Le premier argument désigne le dossier local contenant `bin` et `models`. Sans argument, le programme cherche `wad\relais` à côté de son exécutable. Sans identifiant explicite, il utilise le choix et l’inventaire locaux du pack. Aucun parcours des profils Windows. Le programme ne télécharge rien.

- Le dossier `bin` contient `llama-completion.exe` et ses bibliothèques CPU x64, version b13077. Les exécutables et DLL présents sont vérifiés avec `build-tools/relais/runtime.sha256`. Utiliser un pack de confiance dans un dossier protégé.
- Le modèle testé se trouve dans `models\qwen3.5-2b-q4_k_m.gguf`. Les sources et empreintes des archives sont définies dans `build-tools/relais_pack.py`. Chaque fichier du modèle passe un contrôle complet SHA-256 avant lancement. Ce contrôle prend du temps sur les modèles volumineux.
- Le moteur est lancé pour une seule question, en mode CPU hors ligne. La question et la fiche transitent dans un tube nommé local. Le programme vérifie le PID du lecteur et n’enregistre ni la question ni les diagnostics bruts. Aucun serveur, aucun port, aucun accès aux tickets. Les réponses affichées restent du texte.
- Limites actuelles de 600 unités UTF-16 dans le champ, 8 Kio pour la question et la fiche encodées, 160 jetons générés et 180 secondes avec vérifications. Le portage du client complet, des profils personnels et de WebView2 reste indépendant.

### Vérifier avec des données fictives

Utiliser des noms de sortie neufs. Les deux modes intégrés utilisent la même question fixe sur le clavier, les contrôles Win32 et le vrai moteur. PowerShell doit attendre la fermeture de cette application graphique pour lire le résultat.

```powershell
$base = @(('"'+$pack+'"'), 'qwen3.5-2b')
$p = Start-Process $exe -ArgumentList ($base + @('--self-test','reponse.json')) -PassThru -Wait
if ($p.ExitCode -ne 0) { throw 'Réponse non validée' }
$p = Start-Process $exe -ArgumentList ($base + @('--test-cancel','annulation.json')) -PassThru -Wait
if ($p.ExitCode -ne 0) { throw 'Annulation non validée' }
.\rust\tests\native-window.ps1 -Executable $exe -Relais $pack -OutputDirectory .\controle-fenetre
```

Le mode `--self-test` relit le texte affiché et vérifie la source, le raccourci et les mesures de génération. Avec la fonctionnalité Cargo `checks`, il enregistre aussi un PNG du contenu de cette seule fenêtre. Le script indépendant pilote les boutons avec deux questions fictives, vérifie le retour à la réponse après consultation de la fiche, puis ferme en pleine génération. Utiliser un pack dont la sélection automatique désigne Qwen 3.5 2B pour reproduire cet essai. Les réponses exactes peuvent varier.

## Exécuter les tests Rust sur un PC sans compilateur

Sur la machine de compilation équipée de la cible et de son éditeur de liens, produire les tests Windows et relever les chemins `executable` des messages Cargo dont `profile.test` vaut `true`.

```sh
cargo test --locked --manifest-path rust/Cargo.toml --workspace --all-features --target x86_64-pc-windows-gnu --no-run --message-format=json
```

Copier ces exécutables et le `glpi-pilot.exe` de la même compilation dans un dossier de test sur le PC. Conserver les suffixes des noms pour distinguer les tests de la bibliothèque de ceux du programme. Sous ce dossier, reproduire les chemins `src/GlpiPilot/Runtime/PilotApplication*.cs` et `src/GlpiPilot/Desktop/MainForm.cs` de la même révision pour le contrôle des opérations. Lancer chaque exécutable de test et vérifier son code de sortie. Le contrôle des liens symboliques du comparateur est spécifique à Unix.

Le test de texte WebAssembly requiert aussi le dossier `web` d’origine, `rust/ui/check.mjs` et `src/GlpiPilot/Resources/fiches-generales.json` aux mêmes emplacements relatifs que dans le dépôt.

## Vérifier les réglages sans lancer de modèle

`models` prend la RAM totale et la RAM disponible en octets, puis, si nécessaire, l’identifiant du modèle déjà chargé. Les exemples ci-dessous simulent un poste de 16 Gio dont 3 Gio sont libres. La seconde commande estime la mémoire disponible si le modèle 9B était déchargé.

```sh
rust/target/debug/glpi-pilot models 17179869184 3221225472
rust/target/debug/glpi-pilot models 17179869184 3221225472 qwen3.8-9b-distill
```

Le résultat distingue la recommandation matérielle (`recommended`) et la liste des candidats utilisables avec la mémoire libre du moment (`shortlist`). Cette liste conserve une marge de 1 Gio. Les modèles à l’essai restent des alternatives. La commande ne vérifie pas les fichiers installés et ne change aucun choix enregistré.

`profile` affiche les réglages de rédaction, de planification, de copie, de décision et de réexamen des tickets. Choisir le mode de réflexion (`auto`, `off`, `low`, `high`, `xhigh`), la profondeur de recherche (`fast`, `balanced`, `deep`) et éventuellement une température entre 0 et 2.

```sh
rust/target/debug/glpi-pilot profile qwen4-35b-a3b auto deep 0.65
```

Avec ce profil, Qwen4 rédige directement et réserve le réexamen aux tickets incertains. La température indiquée concerne la rédaction. Les décisions utilisent une température nulle.

## Tenir compte de l’installation locale

Avec `--relais`, la commande `models` lit uniquement le dossier Relais indiqué. Elle contrôle les fichiers de `models/` d’après leur taille et leur en-tête GGUF et lit la préférence dans `selected-model.txt` si le fichier ne dépasse pas 128 octets. Elle ne modifie aucun fichier. Sans cette option, le calcul reste indépendant des fichiers installés.

```sh
rust/target/debug/glpi-pilot models 34359738368 26843545600 --relais ./Relais
rust/target/debug/glpi-pilot models 17179869184 3221225472 qwen3.8-9b-distill --relais ./Relais
```

Le résultat `local.selectedId` privilégie le choix enregistré si les fichiers sont présents, puis les modèles installés dans l’ordre prévu par l’application. Si rien ne convient, le modèle proposé par défaut peut être absent. Vérifier `local.selectedInstalled`. Le tableau `local.incomplete` signale les modèles dont un fichier existe mais dont l’ensemble est incomplet ou invalide. Ils sont écartés de `shortlist`. Un modèle entièrement absent peut toujours être proposé au téléchargement.

Ce contrôle ne parcourt ni les autres profils ni les dossiers de la version portable. La présence d’un modèle ne garantit ni son intégrité complète ni son chargement en mémoire.

## Vérifier les poids du modèle

`weights` examine les fichiers d’un seul modèle dans le dossier indiqué. Il n’ouvre aucun autre dossier de modèles et ne télécharge rien. Pour un modèle en deux parties, les deux noms attendus doivent être présents côte à côte. Le rapport donne les noms du catalogue, les tailles attendues et l’état de chaque fichier, sans chemin local.

```sh
rust/target/debug/glpi-pilot weights qwen4-35b-a3b ./models
rust/target/debug/glpi-pilot weights qwen4-35b-a3b ./models --sha256
```

Le contrôle rapide lit la taille et les 24 premiers octets. L’état `unverified` signifie que l’en-tête GGUF est plausible. Seule l’option `--sha256` parcourt chaque fichier entier et peut donner `verified`. Les fichiers manquants (`missing`), invalides (`invalid`) ou illisibles (`unreadable`) entraînent un code de sortie non nul. Les liens symboliques et les points de réanalyse Windows sont refusés.

Le catalogue des 19 modèles et 23 fichiers provient de la référence C#. Pour le régénérer, exécuter `RustReference --weights CHEMIN_NEUF` puis comparer le résultat avec `rust/src/models/weights.json`. Le test de parité vérifie le catalogue et les décisions du C# sur 960 en-têtes synthétiques. Le contrôle ne charge pas les poids en mémoire pour lancer une inférence.

## Préparer le moteur et lire ses mesures

`engine-plan` lit sur l’entrée standard un objet JSON de 4 096 octets au maximum. Il renvoie le tableau d’arguments de base de `llama-completion`, y compris le gabarit de conversation quand le modèle en demande un. Les noms de fichiers et la consigne sont fictifs. L’outil n’exécute rien et n’accepte aucun texte de ticket.

```sh
echo '{"model":"qwen4-35b-a3b","mode":"auto","depth":"deep","processors":8,"shared":false,"tokens":384}' | rust/target/debug/glpi-pilot engine-plan
```

`processors` indique le nombre de processeurs logiques et `shared` signale si plusieurs fils d’exécution partagent un cœur. Le mode CPU est actif par défaut. Les paramètres facultatifs `graphics`, `tiles` et `draft` activent respectivement les réglages graphiques, l’option `--no-repack` et le format du brouillon. Pour un essai, `"tuning":{"threads":4,"batchThreads":2,"batch":64}` remplace les réglages automatiques. Le sous-lot `microBatch` vaut alors 64. Les tailles de lot sont comprises entre 32 et 4 096 et le sous-lot ne peut pas dépasser le lot.

`engine-measure` prend la durée totale en millisecondes et lit les diagnostics UTF-8 du moteur sur l’entrée standard. Les seules sorties sont les durées et les nombres de jetons. Une ligne dépassant 240 caractères est ignorée en entier. La durée de chargement annoncée par le moteur peut chevaucher la lecture de la demande. Pour un processus court, `overheadMs` soustrait donc du temps total la lecture puis la génération.

```sh
echo 'common_perf_print: eval time = 277.18 ms / 6 runs (46.20 ms per token, 21.65 tokens per second)' | rust/target/debug/glpi-pilot engine-measure 500
```

Le contrôle de parité compare 256 configurations de processeur, 1 710 jeux d’arguments sur les 19 modèles et 38 cas de mesure avec le C#. La fenêtre native lance le moteur CPU. Les accélérateurs, la grammaire de sortie et les flux privés de l’application restent à raccorder.

## Assistance et recherche dans GLPI

Dans l’application Windows de référence, un technicien dispose de deux entrées supplémentaires dans **Autres outils de l’assistant**. Elles apparaissent selon les droits et les composants disponibles.

- **Enquête avec OpenCode** reprend le texte saisi. La personne peut le modifier ou annuler avant l’envoi à l’atelier. Celui-ci utilise sa source active, en direct ou hors connexion. Avec GLPI en direct, le navigateur conserve la session du technicien. Selon le formulaire, GLPI peut interroger le titre, la description et les champs textuels autorisés des suivis et tâches. Une piste doit être vérifiée dans le ticket. Un geste effectué reste distinct d’un résultat confirmé. En mode Demandeur, l’aide reste publique.
- **Ce poste Windows** propose un diagnostic système et mémoire, ainsi que l’ouverture de sept pages des paramètres. On peut aussi écrire « Diagnostic du poste » ou « Ouvre les paramètres du son ». La personne choisit une tâche et Windows demande une confirmation. Le bouton d’annulation est sélectionné par défaut. Un changement de session annule l’autorisation. Le texte d’un ticket ne commande jamais le poste. Cette fonction ne donne aucun accès distant au clavier ou à la souris.

Le module Rust `history` traite un historique complet déjà autorisé par l’hôte. Il refuse les données privées ou ambiguës et conserve le geste et la confirmation séparément. Il interprète les dates numériques françaises et ISO locales. Vérifier les autres formats acceptés par Windows avant la bascule.

## OpenCode et NVIDIA NOCA en environnement de test

La commande `glpi-pilot mcp` expose seulement les outils `chercher_aide` et `lire_aide` par entrée et sortie standard. Le premier renvoie au plus deux fiches publiques. Le second accepte un repère de la dernière recherche, par exemple `A1`. Ce processus ne reçoit aucun compte, ticket, navigateur ni commande système. L’atelier Windows conserve son propre serveur MCP pour les opérations authentifiées.

Si une personne indique qu’une fiche essayée n’a rien changé, le client peut demander une autre piste.

1. Appeler `chercher_aide` avec `{"question":"Réparer Office"}`, puis `lire_aide` avec le repère obtenu, par exemple `{"source":"A1"}`.
2. Après l’échec signalé, rappeler `chercher_aide` avec `{"question":"Réparer Office","sans_effet":"A1"}`. Le moteur recalcule le classement en écartant les fiches déjà essayées.
3. Lire les nouveaux repères avant de citer une solution. Chaque recherche acceptée invalide les repères précédents, même si elle ne trouve plus de fiche.

La relance exige la même question et un repère lu dans les derniers résultats de la même session. Une recherche sans `sans_effet` repart de zéro. Le suivi des essais reste en mémoire et s’efface au changement de session ou à la fermeture du processus.

Depuis le dossier du binaire, ces commandes **affichent** des fragments de configuration. Elles ne modifient aucun profil.

```sh
./glpi-pilot config opencode
./glpi-pilot config opencode-v1
./glpi-pilot config noca
```

Le premier fragment utilise [OpenCode v2](https://opencode.ai/docs/mcp-servers/), le deuxième correspond à la version 1. Pour [NVIDIA NOCA](https://github.com/NVIDIA/NOCA/blob/main/agent/docs/guides/mcp.md), générer le registre sur la machine isolée où démarre le serveur. La sortie JSON est compatible avec le format YAML de son registre. Réunir les entrées avec celles du registre existant sans l’écraser. Aucune machine virtuelle, autorisation de pilotage ou capture du bureau n’est configurée par cette commande. Évaluer le contrôleur NOCA séparément, sur un poste de test isolé et sans données de production.

## Ce que les contrôles vérifient

| Domaine | Contrôle actuel | À vérifier avant remplacement |
| --- | --- | --- |
| Interface | `parity/web.sha256` décrit les 188 fichiers de la révision `0c172c4`. Le test compare les noms et empreintes. `parity/features.sha256` couvre les deux modifications explicites des pages Assistant et Réglages. Seules les fins de ligne des textes hors bibliothèques tierces peuvent être normalisées sous Windows. | Fenêtre native, autres pages, DPI et écrans multiples. |
| Opérations | `parity/operations.txt` contient les 537 noms déclarés par le code de référence, simulations comprises. Le test signale les ajouts et retraits. | Pour chaque opération, comparer les résultats, erreurs, événements et effets. Ne jamais utiliser cet inventaire pour accorder un droit. |
| Pont WebView2 | Formats, limites, origine, double appel, annulation et fermeture différée. | Connecter la fenêtre et les gestionnaires réels. |
| Droits | Visibilité des 29 opérations Demandeur et contrôle de session sur les données fournies par l’hôte. | Rejouer chaque opération sur une installation fictive avec les différents comptes et états de verrouillage. |
| Poste local | Douze demandes comparées avec l’hôte de référence. Identité, premier plan, annulation et refus testés sans effet. | Vrai dialogue natif, verrouillage de session et ouverture des paramètres sur un poste de test. |
| Modèles | 176 configurations de mémoire et 1 140 scénarios de génération comparés au C# pour les 13 modèles proposés et 6 anciens modèles. | Temps, consommation et qualité sur le poste cible, puis essai long avant tout changement du modèle conseillé. |
| Notes et brouillons | Validation et transformation du document personnel, projection publique et refus d’écriture simulé. | Adaptateur du stockage réel, cache et reprise après interruption sur une copie de test. |
| Tickets | Numéros, identifiants de cellules et détection des demandes de résumé sur les deux tables d’exemples. | Routage GLPI complet, origines des liens et chargement du ticket. |
| Calendrier | Jours fériés, récurrences, horaires, synthèse et classement des créneaux admissibles. | Fuseaux Windows, exceptions, disponibilités et conflits. |
| Collecte | Plages, temporisation adaptative, filtres, couverture, pagination native. | Adaptateurs du navigateur, horloge, bail, reprise et stockage. |
| Assistant | Fiches, vecteurs, classement, suggestions publiques avant et après un premier échec, dix historiques de référence et refus des solutions hors contexte. | Recherche dans les tickets, articles, documents, mémoire, modèles, citations et autorisations de bout en bout. |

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

Le projet de test `tests/RustReference` exécute les fonctions C# de référence sur le runner Windows. Il utilise uniquement les fiches livrées, les questions et historiques inventés, les profils matériels simulés et les dates du 1er janvier 2000 au 31 décembre 2100. L’exemple Rust `parity` compare l’identité et les vecteurs des fiches, les poids des termes, l’ordre complet des résultats, les décisions de résumé, les numéros, les jours fériés et les week-ends. La référence est produite à chaque exécution, indépendamment du portage.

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
