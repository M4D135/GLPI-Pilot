# Sources et filtres dans la fenêtre d’origine

Le client Windows utilise le pont de l’interface d’origine. Les tests de fenêtre passent par ce pont dans un profil de vérification isolé. Le code C# sert uniquement à produire les références de comparaison.

## Sélection de tableau de bord

Les commandes `dashboard.selection.get` et `dashboard.selection.remember` portent sur la dernière sélection générale, personnelle ou métier. Elles fonctionnent aussi avant l’ouverture d’une liste. Les identifiants sont dédupliqués. Réordonner la même sélection n’écrase pas l’ordre enregistré. Une modification effective déclenche la notification des paramètres sans changer la révision des tickets. Cette distinction empêche le rejet injustifié de la prochaine requête.

Le profil Windows enregistre ces préférences chiffrées. La simulation et le fichier de test gardent leurs propres valeurs en mémoire. Le test Windows relit les paramètres depuis le disque, vérifie l’isolement du fichier de test et contrôle le retour aux préférences précédentes. Les filtres enregistrés par nom et la copie des identifiants font l’objet de comparaisons séparées.

## Import, colonnes et cache

Le choix d’un fichier et son ouverture sont deux étapes. La seconde vérifie de nouveau le profil, la révision, le délai et les octets du fichier. La limite de lecture est de 16 Mio. Les formats pris en charge sont CSV, TSV, TXT, XLSX et XLSM. Le lecteur n’exécute ni macro ni formule. L’import privé peut lire les résultats déjà enregistrés dans le classeur. Les valeurs absentes et les exclusions de lignes ou colonnes masquées sont signalées.

La grille, les cellules et les indicateurs lisent les colonnes identifiées dans la liste ouverte. La dernière liste privée peut être rouverte sans le fichier initial depuis le cache local chiffré du profil. Les essais et la démonstration n’alimentent pas ce cache. Son effacement confirmé conserve les lignes et le panier en cours. Les documents et les conversations GLPI ne sont pas inclus dans une liste importée.

## Reproduire sur des données fictives

Le flux [rust-parite.yml](../../.github/workflows/rust-parite.yml) vérifie les sources 6.4.0 et exécute les comparaisons sur Windows. Les sorties de référence sont indépendantes de la matrice.

| Générateur | Référence | Ce que le test compare |
| --- | --- | --- |
| WeatherReference, Check-Saved | selection-saved.json | 36 lectures, écritures et erreurs de sélection |
| SourceSessionReference | selection-session.json | État, changement de révision et notification dans la session d’origine |
| WeatherReference, Check-Selection | weather-selection.json | Seuils, suppression et copie d’identifiants |
| RecordReference, Check-Access | source-access.json | Droits des 537 commandes selon la source et 18 cas de panier |
| RecordReference, Check-Cells | cells-640.json | Coordonnées, rôles de colonnes, valeurs et états de cache |

Exécuter les tests du paquet `pilot-portal` puis `rust/portal/Check.ps1` avec `-Original` et ensuite avec `-Original -WithAssistant`, dans deux répertoires de rapports distincts. Le vérificateur de `tests/WindowsPortalReport` exige les marqueurs de réouverture et les résultats des contrôles. Ces scénarios ciblés ne certifient pas les autres parcours ni une identité visuelle sur chaque écran.

## Colonnes et vues nommées

Le mode `--views` de SourceSessionReference produit `views-session.json`. Les 33 appels de la version 6.4 couvrent la lecture, les colonnes manquantes ou en double, le classement, le remplacement, les limites des filtres et tris, les identifiants invalides et le retrait. Le stockage Rust conserve séparément les préférences et la présentation calculée. L’écriture est verrouillée et recontrôle le profil avant le remplacement. Une erreur de déchiffrement ne déclenche pas la réinitialisation du fichier.

Les deux parcours du GUI enregistrent une vue et une largeur de 444 sur une liste, vérifient l’isolement d’un fichier de test, rouvrent cette vue à partir du cache, appliquent ses filtres puis la retirent. Les fichiers chiffrés appartiennent à ce client Rust. La reprise automatique d’anciens fichiers de préférences C# et la comparaison pixel par pixel avec le client C# restent à qualifier.

## Relevé de tickets et panier

Le bouton d’actualisation de tout l’historique exige une demande explicite et une confirmation. La fenêtre privée vérifie les permissions, le site, le profil GLPI, l’entité, les critères, le total et l’ordre des identifiants. Les champs affichés doivent être identiques sur les deux passages entourant la lecture des conversations. La grille accepte au plus 100 000 lignes, 256 colonnes, un million de cellules et 64 Mio de valeurs. Aucun relevé partiel n’est installé si la vérification échoue. Cette commande ne remplace jamais une recherche affichée par la lecture de toute l’installation. Le relevé du navigateur reste lié à la session privée. Seules les préférences, les clés du panier et la structure de colonnes sont conservées.

Le test Windows `-Live` utilise le navigateur et intercepte les requêtes vers un site fictif. Il vérifie la publication de deux lignes et six colonnes, la relecture d’une cellule, le refus d’une révision périmée, l’effacement en mémoire et la sélection du passage cité sans écriture sur le serveur. Il ne valide pas une authentification sur une installation réelle.

`history-session.json` est produit par SourceSessionReference avec `--history`. Les 36 appels C# concernent six observations et deux installations. Les tests comparent les colonnes, les clés, la position des numéros, la sélection après réorganisation, le refus d’une révision obsolète, la non-sélection des doublons et l’acceptation du schéma. Cinq comparaisons supplémentaires couvrent les doublons d’en-têtes, les réordonnancements et les suggestions de renommage.

## Classeur et CSV du relevé

Le moteur Rust prépare le fichier depuis les valeurs complètes et propose sa destination dans le dialogue Windows. La projection de la vue conserve l’ordre et la visibilité des colonnes et applique les critères de la grille sans pagination. Le moteur vérifie une nouvelle fois la révision, le profil et, pour une lecture du navigateur, la session avant de publier le fichier. Il ne remplace aucun fichier existant.

La référence `exports-session.json` provient de la commande `--exports` de SourceSessionReference. Elle compare dix parcours de la version 6.4 sur données fictives, dont la vue complète, le panier trié, la vue vide, l’annulation du dialogue et la révision périmée. Le test vérifie les octets CSV et, dans le classeur, les parties Open XML, la feuille de données, les types, les zéros en tête, la protection des formules et les filtres. En recette du GUI, le client prépare les octets puis annule avant l’écriture sur le disque. Les classeurs préparent au maximum 64 Mio de données. Un test exporte 603 lignes malgré une pagination limitée à une ligne. Une cellule de 3 200 unités UTF-16 est conservée intégralement.

## Correspondances et configuration active

Le moteur restitue les libellés des 33 rôles et les six premières observations. Le décalage UTC du relevé s’applique aux dates. Une affectation locale ne modifie ni le profil GLPI ni les autres sources. L’aperçu ne remplace aucune valeur. Les neuf champs modifiables depuis l’éditeur suivent la configuration de l’installation et du profil Windows. Le stockage privé vérifie l’ancien contenu et le rôle avant publication. Une archive est en lecture seule. La simulation reste en mémoire. Pour un fichier importé, le cache reçoit la nouvelle interprétation sans modification du fichier.

La référence `mapping-session.json` est le résultat de `--mapping` sur la session originale de la 6.4. Les 30 appels couvrent la configuration sans relevé, le fichier, le navigateur, une autre installation, une recherche non vérifiée et une portée non vérifiée. Le test compare la projection des réglages, les en-têtes, les rôles et leurs libellés, les aperçus, les révisions, les erreurs, le titre du profil et les événements attendus. La recette Windows passe par le pont du GUI, modifie le statut interprété, ferme le fichier, contrôle l’isolation puis restaure le cache. La validation des structures de tableau de bord non éditables ici et de toutes les cultures Windows reste distincte.

Deux essais du scénario de simulation, avec et sans IA, ont révélé un appel d’export avec la révision antérieure à l’enregistrement des correspondances. Le contrôle vérifie désormais la révision suivante, la relit depuis la session et s’en sert pour l’export. Le refus des révisions périmées reste actif.

## Personnes et périmètre de la vue

Le répertoire combine le calendrier local et les techniciens de la colonne affectée, en préservant les accents dans les clés. Une simulation sur fichier garde sa propre identité en mémoire. Pour les données ordinaires, le calendrier est chiffré sur le poste et relu sous verrou. Le contrôle simule un refus de publication, la fermeture, la réouverture et l’effacement du choix sans suppression de ressource. Aucune modification du technicien sur le serveur GLPI.

La référence `people-session.json` provient de 54 appels dans trois sessions, sans relevé, sans technicien reconnu et avec correspondances. Les tests comparent les réponses, erreurs et révisions. Les clés des techniciens sont recherchées à l’identique. Le filtre personnel remplace la sélection de techniciens et les groupes se combinent sur les tickets actifs de la matrice groupe/statut. Les deux exports sont rouverts après l’intersection du panier, d’une équipe, d’un groupe et du choix personnel. Un seul ticket sur six doit s’y trouver. Le GUI Windows vérifie le choix depuis une colonne attribuée, la vue personnelle, la préparation des deux fichiers, puis l’effacement de l’identité.

## Modèles et historique des tableaux

Les 58 appels de `boards-session.json` sont reproduits par le mode `--boards`, avec et sans relevé. La sonde contrôle l’unicité des identifiants de tableaux et de widgets avant normalisation des valeurs aléatoires. Le fichier embarqué `boards.json` contient uniquement les définitions de tableaux et les écarts de présentation par rapport aux valeurs communes. Les dix modèles sont comparés champ par champ aux modèles originaux. Les essais comparent aussi le tableau actif, le nom, les erreurs, les changements et le nombre d’étapes d’annulation. Le GUI Windows crée un modèle service sans relevé, l’annule, le rétablit et retrouve son état initial. Le moteur conserve un maximum de 20 changements par disposition. La recette ne démontre ni l’équivalence de tous les calculs des 163 widgets, ni une identité visuelle sur les écrans non exercés.

## Rapport de qualité du relevé

La sonde `--quality` rejoue huit états du moteur 6.4, dont un relevé vide et l’absence de source. L’analyse suit le relevé intégral aux dates de l’extraction. Ni le filtre affiché ni le dictionnaire d’affichage des statuts ne changent les valeurs de départ. Le test vérifie les libellés, les rôles absents, la couverture, les exemples et l’ordre des anomalies. Pour 10 011 erreurs, la comparaison porte sur les totaux, la première colonne, la dernière anomalie retenue et le résumé. La référence fixe la culture d’affichage française. Le test Windows sur fichier ouvre aussi la commande après une modification de correspondance et vérifie que le total et la couverture sont cohérents.

Le compteur de réception indique « non confirmée » pour un fichier local. Lire toutes les lignes d’un classeur ne démontre pas la complétude de la collecte GLPI. Le diagnostic détaillé des cellules divergentes et son export constituent deux autres commandes.

## Bibliothèque et requêtes sur le relevé actif

La sonde `--queries` exécute deux sessions du moteur publié 6.4, avec et sans relevé. Les 48 appels contrôlent les réponses, erreurs, événements et changements de révision. La sonde lit aussi chacune des 80 définitions publiées. Le client charge les valeurs communes et leurs différences à partir du catalogue, puis calcule ses réponses sur les données du relevé. Un identifiant de calcul ou une date dynamique fait l’objet d’un contrôle avant normalisation pour la comparaison.

Le test de stockage Windows vérifie le chiffrement, la séparation des profils et le refus d’une écriture en cas de retrait de droit. Dans le GUI, une requête temporaire est enregistrée, calculée, parcourue et expliquée. Elle est relue après fermeture du relevé puis supprimée. Le moteur isole les fichiers de simulation et invalide le calcul si une autre fenêtre remplace la bibliothèque. Les commandes de lecture paginée portent sur le résultat du calcul en cours. Leur qualification ne couvre pas toutes les formules ni toutes les sondes du moteur, notamment la géographie et l’impact d’une modification dans les widgets.

## Packs et exports des calculs

La sonde `--packs` travaille dans un répertoire temporaire avec une bibliothèque fictive. Elle teste l’export de la catégorie Villes, la catégorie absente et l’annulation, puis onze appels d’aperçu ou de validation. Les contrôles portent sur le nombre de définitions, la dernière entrée, les conflits, les événements, la révision et les refus des validations périmées, rejouées ou précédées d’une sauvegarde. Les fichiers corrompus, les identifiants répétés, le dépassement de profondeur et la limite de 2 Mio sont aussi testés en Rust. L’aperçu ne vaut pas validation exhaustive des formules complexes.

Les dix essais d’export du calcul comparent les deux formats, les sélections et les hiérarchies, l’annulation, l’identifiant périmé et la révision invalide. La sonde vérifie le contenu CSV, les adresses, les valeurs, le style Excel des cellules, le filtre et les intitulés de la feuille d’information. La référence conserve les chiffres de la hiérarchie comme du texte. La grille ordinaire continue à proposer des types numériques et des dates. Le parcours du GUI prépare les octets sans écrire dans le profil réel et vérifie qu’un pack déjà présent ne modifie pas la révision.

Le premier essai Windows du pack a révélé une erreur du scénario. Une douzième requête temporaire de catégorie Villes était présente lors du contrôle de l’export. La recette vérifie douze définitions avant suppression et onze ensuite. Les étapes déjà réussies du parcours restent distinctes de cet échec.

## Dispositions et widgets issus d’une requête

La sonde `--layouts` exécute deux séquences de quinze étapes du client 6.4, avec et sans relevé. Elle contrôle deux types de widgets, l’édition de la vue personnelle et de la vue d’équipe, les états du journal, les erreurs, les confirmations périmées, l’export et l’import. Le test Rust compare les documents et les événements de modification. Les identifiants générés sont contrôlés puis remplacés par des alias stables. L’import conserve les identifiants des widgets, y compris dans la présentation. Un conflit de nom de tableau produit « (importé) » puis « (importé 2) ». Le parcours Windows sur CSV relie un widget aux lignes de la requête privée et annule les deux créations. L’import d’anciens formats et les sondes non encore disponibles restent à qualifier.

## Diapositives du tableau de bord

La sonde `--slides` compare vingt appels de lecture et d’écriture au niveau de la session, sur le même calcul. Les comparaisons portent sur les empreintes exactes, la disposition conservée, les refus et les événements. Un champ inconnu est refusé dans les deux moteurs, le détail technique de l’exception de désérialisation .NET est propre à ce moteur. Le test Windows sauvegarde, relit puis restaure la présentation du premier tableau. Le test Rust vérifie séparément les 300 placements, la réutilisation d’un widget sur une autre diapositive et les identifiants répétés. La production de rapports de réunion est une fonction distincte.

## Écarts entre la recherche affichée et le CSV

Le bouton de la fenêtre GLPI déclenche la lecture de la recherche choisie. Seul un lien CSV visible, unique, de la même installation, sur le rapport natif toutes pages est suivi. La requête est limitée à 1 Mio sans redirection. Sans lien, il faut toutes les lignes à l’écran et un total vérifiable. Les identifiants doivent être uniques, le total doit correspondre et les colonnes doivent être identiques. Une liste modifiée pendant la lecture est refusée.

La sonde `--differences` teste onze appels sur huit écarts synthétiques, avec une paire de substituts, un caractère combiné, des contrôles et la troncature d’un texte long. Les réponses et le document JSON sont comparés après normalisation du chemin choisi. Le test Windows sur site fictif lit un export direct, vérifie les deux phases et l’invalidation à la fermeture de la source. Il ne valide ni une installation GLPI réelle ni le remplacement d’un fichier. Les données détaillées sont chiffrées en mémoire et ne sont pas incluses dans les informations générales du relevé. La conservation entre sessions n’est pas reproduite.

## Profil métier, diagnostic et intervention du registre actif

La session de référence 6.4.0 `--weather` exécute 36 appels répartis entre un poste vide, un relevé fictif et un profil hérité. Empreinte SHA-256 du résultat `7089689342431edb5e034d23e3d218ba4feaf186e61b493e36da19b6dab4fe52`. La comparaison porte sur les champs du profil, ses règles, les neuf vues, quatorze préréglages, les priorités, les valeurs nulles et zéro, les révisions périmées, les doublons et la restauration. Le test du GUI appelle les deux lectures sur le même fichier et vérifie leur identité. Les changements de sites complexes et le rendu de toutes les dispositions personnalisées ne sont pas couverts par cette sonde.

Les essais de remplacement du diagnostic simulent une annulation, un fichier modifié pendant la confirmation, une perte de droits et un remplacement explicite réussi. Ces essais utilisent un fichier temporaire privé.

La sonde SQLite isolée `--calendar` comporte dix appels de lecture de fiche sur la même installation fictive, avec et sans relevé. Empreinte SHA-256 `83fb9b23d70d6244c5a95fda6739c101b48a6cf568c365b3ea0ee696f5bace4c`. Dans le client autonome, une fiche provient du registre du profil actif. Les propositions distantes, les métadonnées internes et les objets d’un autre type ne sont pas retournés. Le test de lecture locale ne suffit pas à valider un cycle d’édition, de publication et de résolution de concurrence entre deux postes.

## Planning du relevé actif et tickets à planifier

Les lectures de calendrier de la fenêtre d’origine utilisent le registre chiffré de l’installation et la source active. Le modèle d’essai est séparé. La création d’une URL de fiche exige une installation validée, le chemin du formulaire en lecture et un identifiant unique. Une ligne issue d’un fichier ordinaire ne reçoit pas de lien GLPI déduit de sa valeur. En dehors du relevé, le repli local n’est consulté que sur une clé exacte, sans filtre. Cette restriction est plus stricte que le repli 6.4.0.

* `--calendartickets` rejoue 61 appels avec ou sans relevé, deux contextes de navigation et des fichiers locaux. Le jeu inclut les révisions périmées, la pagination, les doublons, les groupes et la recherche imbriquée. La vérification Rust refuse aussi le profil demandeur. Empreinte SHA-256 `01b7845659ea9c1d52d3ce155dce889ebe20138d19a6087be465f58e6eea751a`.
* `--agenda` rejoue 21 lectures de la session SQLite de référence avec et sans source, une série hebdomadaire, un report, une annulation, des visites passées et des fenêtres invalides. La comparaison porte sur les réponses, les erreurs, les fiches liées et le maintien de la révision. L’erreur de fuseau est comparée par catégorie. Empreinte SHA-256 `e343a44265149e09d594bbdf1cc82c96c3e8ae332eef62471f7c1097622b1cb9`.
* Les contrôles Windows du fichier à trois tickets passent par le pont de l’interface et vérifient les deux tickets actifs, le filtre du ticket 20, l’absence d’URL inventée et un calendrier vide. Les autres contrôles Rust incluent un rendez-vous hors de la semaine affichée, les temps de trajet, capacités, demi-journées, échéances et conflits avant filtrage.

La projection à cette révision ne fournit pas encore les cartes de visite des tournées, les horaires d’ouverture des sites ni la prochaine heure de synchronisation. Les conflits non résolus bloquent la détermination des tickets disponibles. Une lecture réussie n’atteste aucune mutation d’intervention.

## Tournées du planning, disponibilité locale et rappels

La projection en lecture réunit les visites et les étapes des tournées. Elle écarte les liens ambigus ou provenant d’une autre installation. Les tests comparent la projection des étapes et les deux transitions d’heure, puis vérifient les filtres par fiche, les visites supprimées et les états de ticket. Le fuseau est celui du poste pour les tournées de ce modèle. Les horaires d’ouverture des sites, certaines disponibilités externes et la synchronisation partagée restent incomplets.

* `--agendaresources` utilise une session SQLite isolée 6.4.0. Sur 28 appels, 23 sont rejoués dans la comparaison locale. Les cinq appels relatifs aux conflits distants sont exclus de ce décompte. Empreinte SHA-256 `724fd5372f1c209e9b4e6c492dbf20034e704ae7a77e368c61096e5d2347e60b`.
* `--agendatime` contient douze appels autour des changements d’heure du 26 mars et du 29 octobre 2028 à Paris. Les tests comparent les occurrences, les alertes et leur visibilité. Le champ `dueReminders`, dépendant de l’horloge, est exclu. Empreinte SHA-256 `0abddf453e41f3f29965087440f7c9e93bfd422a11660a33685098fda22f344f`.
* Les parcours de l’interface d’origine demandent la création d’une ressource, la révision 2 après modification et la vérification des rappels sans notification. La remise d’une notification par le bureau Windows n’est pas observée. Le contrôle de l’affichage s’appuie sur le message de la fenêtre principale et évite la dépendance de démarrage à `GetWindowSubclass`, absente sur le banc. Aucun titre de ticket ne figure dans la bulle.

## Seuils et copie dans le tableau de bord actif

La session de référence `--thresholds` exerce 31 appels du client 6.4.0, dont les révisions périmées, les profils non autorisés, les règles incompatibles, les copies de rubriques et les décisions après changement des réglages. Les tests comparent les réponses, l’absence de mutation en cas d’erreur et les réglages relus. La notification des changements est déduite des mutations dans le test de session. Le test ne compte pas les événements effectivement reçus par la fenêtre. Un essai complémentaire porte sur la 64e règle, son remplacement et son retrait. Empreinte SHA-256 `cb5de12cc275790447108e40d29759df9d74fca5cceca9690fefe68098080336`.

Le catalogue est calculé à partir du périmètre initial, avant les filtres croisés. La sonde `--indicatorcatalog` vérifie six états du relevé et 25 appels. Les comparaisons portent sur les entrées prises en charge, les choix de présentation, les dates, les volumes et les refus. Un statut non interprétable n’est pas assimilé à un statut actif. La classe « Date indisponible » est conservée pour l’âge. Le catalogue complet de la 6.4 contient davantage d’indicateurs et n’est pas déclaré porté. Empreinte SHA-256 `7ba468462b46957cd5cdcb4003a179b04403b00a3a81a05c4944170166d447ed`.

## Participation, agenda imprimable et fichier iCalendar

Les onze situations de `--participation` couvrent onze calculs initiaux et 51 autres appels, soit 62 comparaisons. Elles incluent les noms multiples, les participants configurés, l’absence d’identifiant ou de rôle, les cinq mesures, l’accès demandeur et les calculs périmés. Un ticket compte une seule fois par personne et par mesure. Dans le parcours Windows, le relevé privé attribue « Rappel » au ticket 20 et le contrôle suit cette personne jusqu’à la ligne et aux identifiants. Le presse-papiers de l’utilisateur n’est pas remplacé. Les sites vérifiés et les anciens dictionnaires indexés par libellé de colonne demandent encore une vérification. Empreinte SHA-256 `b0f45a8a418b0c54f6dc390d53ac843a76c6cc46899377a34063b68ce8043bf4`.

`--agendaexports` compare les octets de trois calendriers dans les deux formats 6.4.0 à date de génération fixée. Les vérifications couvrent les doublons, les réservations de journée entière, les rappels, l’annulation, les caractères spéciaux, les retours à la ligne et le repli UTF-8. Les libellés lisibles remplacent les clés dans la copie seule. Le client reconstruit la vue après le dialogue et contrôle le profil avant la publication atomique. Par précaution, il exige un nouveau fichier local et une confirmation pour les informations en clair. Il ne remplace pas un fichier existant. La recette Windows s’arrête avant l’ouverture de la boîte de dialogue et vérifie la préparation des deux fichiers. Empreinte SHA-256 `390dd37cb8d846776a2bb7b3be3a37181a3782327ecf9092a33ee42f7f7c9ce9`.

## Propositions de créneaux et tableaux croisés

La sonde `--agendaslots` rejoue 18 demandes sur SQLite, dont la préférence pour une heure exacte, le pas de quinze minutes, les trous du calendrier, les compétences, les chevauchements et les heures inexistantes. Le moteur vérifie les réservations même hors du filtre d’affichage et ignore les réservations ajoutées dans la demande. Les limites sont de 31 jours et de 30 résultats. La portée `occurrence` transmise par certains écrans est refusée par la 6.4.0 et ce refus est reproduit. Les contraintes d’ouverture des sites et des tournées restent à compléter. Le parcours du HP vérifie la première proposition à 10 h 07, son score et le nombre de résultats. Empreinte SHA-256 `96d94152c206a7b8b490e07170f6e4248f884f4801f4c45f1120dc29bd8a6d4f`.

La sonde `--matrices` compare dix calculs et 46 appels associés pour les statuts par catégorie, groupe et type, dont les appartenances multiples, les cellules vides, les détails, les droits et le refus de copie d’identifiants. Le client pagine au-delà de 400 cellules et limite la sélection à 2 048 clauses. La recette de l’interface d’origine retrouve le ticket 20 dans la catégorie « Rappel ». Les combinaisons ville et technicien, ville et statut, urgence et impact restent à qualifier. Empreinte SHA-256 `8ae46ee498900cade047c18ccb56f2f561b185a8c0c5eed5c26dda30b8dda5d2`.

## Planning privé actif, chronologie et sélections répétées

La sonde `--agendachanges` exécute 33 étapes avec le client 6.4 sur SQLite. Le test Rust ferme le registre après chaque commande et compare la réponse, le refus et tous les éléments en attente, suppressions comprises. Les identifiants de transaction sont remplacés par des alias et les heures d’écriture sont validées puis normalisées. Un autre scénario fractionne une série en conservant une exception puis annule les deux fragments en une seule écriture. La fenêtre d’origine pilote la création, la consultation, le décalage de 25 minutes, l’annulation et le retrait sur le fichier chiffré du poste. La file privée est séparée des mutations d’équipe. Le mode partagé refuse les écritures de ce parcours, qui reste donc partiel. Empreinte SHA-256 `0947b8afdf0a9acd5fcd627b30c9d9ec52026f487a21931e3295a67993aa06be`.

La sonde `--chronology` couvre onze archives, 66 appels, les dates absentes, futures et invalides, les affectations multiples et les égalités, la pagination des groupes et les refus. Les détails et les copies utilisent l’heure retenue au calcul. Le jour d’une archive est celui de son extraction. L’écran « Plus anciens » explique l’absence de date d’ouverture sur le relevé Windows. Empreinte SHA-256 `2739f73a7ba18d0cac3dff4d57709ffae8663911832ef3792d88eec6dee9f702`.

Les 39 appels de `--choice` contrôlent les sélections et effacements répétés sur trois états du relevé. La sélection conservée garde la même révision, le filtre et les vues, et le client publie les trois notifications attendues sans invalider la session. Le scénario de la fenêtre vérifie la révision sur deux commandes successives avant de rouvrir les tickets de la personne choisie. Empreinte SHA-256 `2da37a6eb1d65329afcc48dd16a5e632a13d6a754e5bff98e38c2edd0e872c5a`.

## Charge et préférences des techniciens

La sonde `--workload` couvre 64 appels sur sept contextes 6.4.0, dont une archive complète, des colonnes manquantes, des statuts inconnus et l’absence de source. Les affectations multiples comptent une seule fois dans le total collectif. Les tests comparent les huit indicateurs, les trois sélections collectives, les lignes, les objectifs, les favoris, la capacité du jour, les absences, la pagination, les erreurs, les changements et les droits. Un test sur le stockage Windows relit les préférences après fermeture, change d’installation et révoque une écriture juste avant sa publication. Le fichier d’essai reste en mémoire. Les préférences du poste sont liées à l’installation et distinctes des scénarios de répartition. Elles ne provoquent aucune affectation sur le serveur GLPI.

La recette de la fenêtre d’origine enregistre un favori et un objectif de quatre tickets, retrouve « Rappel » et sa ligne 20, puis retire le favori. Le fichier de référence a pour empreinte SHA-256 `9818529b1b1e2c6fcc69f46a9fc36c51973c5463c62e2a41092605413f79f7c5`.

## Équipe, relais et export des charges

Les 18 appels de `--technicianfiles` couvrent un relevé complet, un relevé vide et l’absence de source. L’export des neuf colonnes conserve l’ordre par nom, les cellules vides, les caractères spéciaux, les retours à la ligne Windows, la neutralisation des formules et la capacité effective le jour choisi. Les octets de chaque fichier sont comparés. La fenêtre contrôle le nombre de lignes préparées avant l’ouverture du sélecteur. Une création réelle exige un nom libre et une confirmation du fichier en clair. Le choix de la personne passe par la même identité que le calendrier, avec les mêmes révisions et notifications. Empreinte SHA-256 `1f03cc14e9669de66aaf8806ee0259de6d017c3ba2c5edf956fa31d38dccd081`.

Les 41 appels de `--coverage` couvrent la couverture par demi-journée et le remplacement en cas d’absence déclarée. Les salariés et les tickets sont fictifs. L’interface prépare les déclarations, retrouve deux demi-journées et vérifie l’absence de relais sur une liste locale sans identité de ticket vérifiée. Le secteur de répartition privilégie le nom de la ville contrairement au lieu du rendez-vous, qui peut être un bâtiment. L’ordre de lecture des préférences du poste reste à vérifier avec une saisie non alphabétique. Empreinte SHA-256 `318409fe10c7588698e14de576df9a58bfbe0d4e97ee9730495a70890083e375`.

Le premier passage graphique sans IA a atteint la limite de temps pendant la dernière série de manipulations de tableau de bord. Le même binaire a réussi cette étape et le parcours complet sans compilation concurrente. Le passage graphique avec IA a réussi au premier essai. Les résultats du premier échec restent conservés séparément.

## Propositions de répartition, aperçu et pannes

Les 55 appels de `--planning` reprennent les six configurations de couverture. Les essais rouvrent les états enregistrés, comparent les refus et les résultats des recommandations, les passations, le presse-papiers demandé et les octets du CSV. Le scénario contient des propositions privées, sans affectation sur le serveur GLPI. Le test d’ordre des préférences vérifie deux territoires saisis dans un ordre différent de celui du dictionnaire après sérialisation. Les anciennes préférences sans ordre enregistré conservent leur ordre disponible. Empreinte SHA-256 `556fa4e6812e86d36a1562da36e8738d086ee0e8b187a42dd3cdb3253f3da667`.

Les 58 appels de `--overview` contrôlent la lecture de l’aperçu, des lignes associées à la sélection et des groupes de pannes. Ils incluent l’absence de source, de statut et d’attribution, une collecte incomplète, des équipes, des personnes et des sélections périmées. Les identifiants de sélection générés à chaque ouverture sont comparés par leur validité au fil des appels. Empreinte SHA-256 `480719e3ba9a136e235a41cb3235b20c62b189a0259d9bf8aa11f52bdd1ccdf6`.

Le contrôle de la fenêtre d’origine porte sur un CSV isolé de trois lignes. Il vérifie la priorité des lignes actives, le message d’absence de service et de date d’ouverture, les techniciens, l’absence initiale de propositions, la passation et la préparation de l’export. Le classement en commande portée décrit le chemin natif sur le périmètre documenté. La colonne de comparaison reste partielle.

## Poste personnel, journée et onglets

Les 55 appels de `--personal` comparent les réponses, les droits et les refus, l’ordre de la file et le document rechargé. Un modèle renvoie les valeurs saisies puis affiche les valeurs normalisées à la relecture. Le poste Rust isole ses fichiers chiffrés par installation et vérifie la version avant remplacement. Empreinte SHA-256 `5a0ebba38df974dc11b37cc07a8210013e5d391f8905f63871574ba1538e33b9`.

Les 43 appels de `--day` utilisent une horloge contrôlée et la référence de la session précédente. La comparaison exige un même périmètre pour les deux relevés. Le contrôle de la fenêtre rétablit les préférences après lecture et vérifie les rappels différés. L’apparition d’une notification Windows et les actions en attente dans la bibliothèque ne sont pas démontrées par ce scénario. Empreinte SHA-256 `990468cb0dd4946d554b9db879291b94786449c2134870e0e82dee519dbe97a1`.

Les 73 appels de `--tabs` couvrent les listes du poste et du relevé, les recherches, la pagination, les positions de lecture, la fermeture et la restauration des onglets. Le contrôle sur le fichier isolé vérifie également la recherche de « Rappel » et la liste des dossiers conservés. Empreinte SHA-256 `631ca116f5bfaca6985a5e9b8acdf2434be1a7ec6be2c5bf97ac32197f7323af`.

## Fiches, contenu privé et consultation

La sonde `--opening` comprend 57 ouvertures et deux modifications du mode hors connexion. Le test Rust ferme et rouvre le stockage pour contrôler l’ordre des onglets, le dossier actif et la présence du contenu après chaque appel. Pour les horodatages et les jetons variables, les vérifications portent sur la date imposée au poste, la forme des jetons et leur stabilité entre deux ouvertures comparables. Le dossier et le corps chiffré sont distincts. Le fichier du corps porte l’empreinte du contenu chiffré et contient les identifiants de l’installation et du ticket. Les essais de refus sur un autre numéro et sur une autorisation révoquée laissent le contenu précédent lisible. Empreinte SHA-256 `47a9528e098eeed5a7682e30f8f3ee6fc059cf4b78f790a54bf93f7aea1469bc`.

La sonde `--sections` compare 28 consultations de rubrique, 19 lectures de cellule et 15 recherches, y compris les refus et les filtres par date et auteur. Le contrôle dans l’interface d’origine vérifie également qu’un fichier CSV seul ne donne pas accès aux fiches et ne change pas la liste privée. Les formats de dates testés comprennent les dates numériques françaises et les horodatages ISO. La reconnaissance de toutes les dates rédigées en toutes lettres n’est pas établie. Empreinte SHA-256 `9c9afc26934ac4296e3d7366f10e556a73e92c2db1055a1fb4377998ac81d2b3`.

Ces comparaisons portent sur le poste, l’ouverture et la lecture du contenu déjà disponible. Elles ne qualifient ni la récupération d’un nouvel onglet sur le serveur ni l’envoi d’une modification dans GLPI.

## Lecture privée et brouillons de suivi

Sur Windows, les sondes `--observed` (18 appels), `--waiting` (32), `--panels` (7) et `--drafting` (55) rejouent la version 6.4 sur des profils jetables. Elles comparent la trace d’une lecture, le passage en attente, la dernière action après lecture d’un onglet, la sélection de rubriques et quatre modèles de brouillon. Le contrôle de copie compare le texte transmis à un hôte de test. Il laisse le presse-papiers de l’utilisateur intact. Le test de référence des onglets emploie les interfaces navigateur du témoin C# en mémoire.

Le client Rust ouvre un contrôle WebView2 séparé dans la session de la liste. Il refuse les requêtes vers une autre origine et les méthodes d’écriture de cette vue. La recette Windows lit le ticket fictif 75 et son onglet, rouvre la copie privée et rejette un autre numéro. La liste reste à sa place. Aucun envoi de formulaire n’est nécessaire. Les contrôles portent sur ce site fictif, les sélecteurs de lecture automatique et l’état local. Ils ne valident pas toutes les personnalisations possibles de GLPI.

## Périmètre du poste, rapprochements et enregistrement des brouillons

Les 15 appels de `--scopechoices` portent sur cinq configurations. Les 24 appels de `--intelligence` confrontent onze jeux de données au client de référence. Le client Rust part de la fiche liée au ticket, y compris depuis une copie personnelle. Le contrôle vérifie la même installation, les identifiants absents ou répétés, les colonnes, l’ordre des résultats et le refus des importations sans fiche. La réponse ne retransmet ni paramètres de requête ni fragment de l’adresse du relevé. Les formats de dates atypiques et les variantes Unicode ne sont pas tous comparés. La détection des récurrences entre plusieurs relevés a son propre contrat.

L’enregistrement direct du brouillon passe aussi par l’hôte privé de l’interface d’origine. Le test Rust sérialise puis relit le document, vérifie le texte normalisé après réouverture et contrôle la limite de 20 000 unités UTF-16. Il compare le contenu avant et après une tentative refusée. Le contrôle Windows ouvre le sélecteur après changement d’identité, vérifie les noms et refuse le rapprochement sur un fichier CSV.

Le vérificateur de recette exige à la fois un rapprochement réussi sur une source avec fiche et un refus CSV unique avec le motif exact. La première vérification comptait ce refus attendu parmi les erreurs. Les deux journaux Windows complets ont été revérifiés sans modifier les réponses du client. L’essai du décodeur des onglets couvre aussi les systèmes sans WebView2.

## Relève et réglages des formulaires de la fiche

La relève recherche les actions de la bibliothèque locale existante dans un fil de travail séparé. Le poste vérifie à nouveau la source, le profil, la révision et les clés de la sélection avant de restituer le résultat. Des essais sur la base de tickets du client Rust contrôlent la réouverture, les conflits, l’absence de base et une autre installation. Les 43 appels précédents à la référence pour la journée et les 32 scénarios d’attente restent distincts de ces essais Rust.

Les 38 appels de `--adapters` vérifient les réglages réels sur six contextes C# jetables. Le catalogue précédant l’enregistrement est fourni en mémoire à la référence. La sonde `--inspection` compare six projections de formulaires. Sur le HP, une WebView2 du client Rust inspecte ensuite les six formulaires de la fiche 42, contrôle une seconde fois leur structure et refuse le mauvais ticket et le rôle demandeur. Aucun POST n’est admis. Le fichier du poste chiffre le registre et contrôle sa version au moment de la sauvegarde. Les réglages privés restent en dehors du document retourné à l’interface et des partages d’équipe.

L’inspection se limite ici aux formulaires visibles de la fiche principale. Le formulaire n’est ni rempli ni soumis pendant cette qualification. L’envoi, la vérification d’un résultat incertain et les aperçus nécessitent des essais distincts.

## Fiches liées, documents et reçus privés

Les 70 appels de `--details` comparent les synthèses, la pagination des liens, la comparaison et la relève, avec et sans copie locale. Les heures d’attente utilisent les dates de la source. Une liste sans fiches rend le motif de refus prévu. Les 77 appels de `--transfers` couvrent l’ouverture des dossiers liés, les refus et l’annulation du choix de fichier. La référence ne sauvegarde aucun fichier téléchargé. Les 64 appels de `--receipts` vérifient l’état du journal et des intentions en mémoire sur les profils de la 6.4. Un contrôle manuel n’atteste jamais qu’une écriture GLPI a réussi.

Sur le HP, une seconde vue WebView2 du client Rust relit le ticket 42 depuis le site intercepté, enregistre le PDF observé et refuse un document absent. Elle affiche ensuite le ticket 75 sans perdre la liste et sans POST. Cette preuve Windows porte sur le lecteur Rust. Elle ne constitue pas une comparaison du téléchargement binaire ou de l’affichage du navigateur avec le client 6.4. Les essais sur les équipements associés et le cycle d’envoi demandent des vérifications séparées.

## Confirmation et relecture dans le dossier privé

Le contrôleur de la fiche vérifie le ticket, la grille, la session et l’installation. Le moteur calcule dans la page une empreinte de l’état du formulaire, avec ses valeurs métier. Les champs masqués d’authentification restent dans la page. L’aperçu de deux minutes est consommé après confirmation explicite. Le poste chiffre le reçu initial et le dossier dans une transaction locale avant d’autoriser une requête POST vers la destination inspectée. L’autorisation ne sert qu’une fois et disparaît à la sortie du contrôle. La confirmation d’un texte demande la présence de sa référence et de son contenu. Un brouillon différent est conservé.

La sonde `--confirmation` fournit 87 appels sur des pages en mémoire, avec 11 aperçus acceptés, 41 refus de préparation et 35 refus de confirmation. Les valeurs éphémères et l’heure de fin sont vérifiées puis normalisées. La référence ne déclenche aucun envoi. `--recheck` couvre 45 appels, dont huit lectures sur des pages en mémoire et trois décisions locales. Les fiches, brouillons et journaux doivent rester intacts lors du contrôle manuel.

L’essai Windows du client Rust utilise uniquement le site intercepté par WebView2 et un répertoire temporaire. Sur la fiche 42, les six familles de formulaires donnent chacune une soumission vérifiée. Un septième envoi fictif reste incertain, avec conservation du reçu et refus d’un nouvel aperçu. Le contrôle vérifie la présence de l’intention persistée avant chaque envoi et le refus de réutiliser l’aperçu. Il vérifie également l’ouverture de l’équipement 21, réellement référencé sur la fiche. Cette séquence complète les réponses de la référence sans comparer un POST C# à un POST Rust. Les parcours spécifiques à Relais, les formulaires absents de la page principale et les affectations rendues hors formulaire demandent encore une vérification.

## Alertes du poste et règles

La référence `--alertport` fournit 74 appels, dont 29 refus, 10 notifications et 6 incidents nouveaux. Sur le tableau à trois colonnes, les deux clients donnent la même liste de 109 mesures, dont 14 calculables et 95 indisponibles. Les essais Rust sur des relevés enrichis complètent cette comparaison. L’interface d’origine vérifie également la relecture des règles et l’absence de création d’incidents depuis un fichier importé.

Le journal chiffré du poste est commun aux rôles autorisés, avec séparation du profil de test. L’enregistrement contrôle la version et les droits. Les lignes en mémoire ne survivent pas à la fermeture du journal. Les contributeurs et les ajouts sont conservés. Le fichier historique de l’ancien client reste intact, sans reprise automatique. L’évaluation se fait à la demande. L’état de santé provient de la configuration locale des collectes quand elle est disponible. La collecte planifiée et les autres combinaisons de mesures restent à vérifier.

## File de lecture ciblée du poste

La référence `--fillqueue` donne 103 appels sur cinq commandes dont 77 refus. Le test Rust reprend la file après chaque réponse et compare l’ordre des tickets, les erreurs, les changements des dossiers et les événements. La préparation accepte des lignes ou des références de la même recherche. Le poste valide la session, l’installation et la révision avant de poursuivre. Une mise à jour des résultats exige une confirmation pour les effacer.

Le client Windows utilise le lecteur WebView2 du poste, une fiche à la fois, sans écriture sur le site. Le scénario intercepté lit 42 et 75, contrôle la progression après réouverture du journal chiffré et vérifie que le plan suivant est vide. Un essai Rust distinct traite un résultat invalide, les statuts contradictoires, l’échec, l’interruption et la reprise sélective. Le parcours de bout en bout avec déconnexion en milieu de lot reste à qualifier.

## Historique du poste et récurrences

La commande d’archivage contrôle la recherche active avant d’enregistrer un relevé dans la bibliothèque privée de l’installation. Une seconde demande pour le même relevé conserve son identifiant. Le fichier est compressé puis chiffré par Windows et son empreinte est enregistrée dans l’index chiffré. Le poste conserve les relevés protégés, le plus récent par source et le dernier comparable. Les tickets sont cherchés seulement dans les relevés qui ont des identifiants uniques. Le résultat est trié par ordre chronologique après application de la limite.

La sonde `--archivebook` compare 37 appels, dont 17 refus. Elle recharge les archives, vérifie les protections et l’identité des relevés. Les identifiants sont remplacés par des numéros stables. La longueur compressée et l’empreinte des règles sont contrôlées séparément car les deux formats diffèrent. Essais Rust distincts pour le cloisonnement des installations, une altération du fichier, la rétention et le retrait des droits. Le format Rust actuel accepte jusqu’à 256 Mio décompressés et moins de 16 Mio compressés. Les anciennes archives, les éléments géographiques, les populations datées et le grand format restent à traiter.

La sonde `--recurrence` fournit 23 appels dans douze situations sur les mêmes données fictives. Un essai place 25 archives à disposition et vérifie que seules 19 s’ajoutent au relevé actif. Les relevés ultérieurs, de date identique, d’une autre installation ou d’un périmètre incertain sont exclus. Le client compte les dossiers uniques et distingue les répétitions des dates de création connues. Un essai Rust couvre le plafond de 500 000 lignes et les 200 premiers résultats sur 205.

## Écarts entre relevés et référentiel des lieux

Les trois commandes de comparaison travaillent sur les archives locales de la même installation. Les valeurs sont relues à partir des positions de lignes et de colonnes dans les deux relevés, sans recopier la totalité des cellules pour chaque changement. Une ligne absente ne signifie pas que le ticket est clos. La sonde `--comparereceipts` rejoue 38 appels dont 18 refus. Elle couvre les consultations sans comparaison préalable, la chronologie, les colonnes, l’identité et les droits.

Les dix-sept commandes du référentiel sont accessibles au poste Windows depuis le GUI d’origine. Elles distinguent l’état enregistré, le brouillon, le fichier retenu pour l’import et le calcul des écarts. Une modification périme les confirmations antérieures. Le profil actif, l’origine de la page, les préférences et la révision sont contrôlés avant la sauvegarde. Un profil de demandeur ne peut pas éditer le référentiel.

La sonde `--terrainbook` compare 115 demandes, dont 55 refus. Elle contrôle les réponses, les événements, les révisions et le contenu de trois sauvegardes. Une identité stable remplace chacun des quatre jetons d’aperçu et celui de l’import. Rust recharge chaque sauvegarde après chiffrement. L’export de 21 colonnes est annulé avant écriture. Les motifs propres au moteur .NET, la reprise des anciennes corrections de localisation et les autres encodages d’import restent à qualifier. Les contrôles de pagination et de fusion portent sur une prévisualisation déjà constituée.

## Sélection de collecte et effectifs datés

Le poste prépare les filtres à partir des colonnes du relevé GLPI. Une ligne en double identique ne crée pas de deuxième lecture. Une identité avec des lignes incompatibles est écartée avant filtrage. Les équipes proviennent des règles du tableau de bord. Les dates locales ambiguës au changement d’heure et les dates exprimées sans convention certaine restent à vérifier. Le contrôle de fraîcheur consulte la bibliothèque de l’installation sans modifier les confirmations.

La sonde `--scopeplanner` compare 52 appels, dont 26 refus, sur six états de la source. Les deux moteurs calculent leurs empreintes à partir de représentations différentes. Le test exige une correspondance dans les deux sens et distingue les plans issus de filtres différents. Les files ne sont plus accessibles après un changement de recherche, de profil ou de révision. La reprise du plan, le décompte global en ligne, les reports et le démarrage effectif du processus de collecte restent à qualifier.

La sonde `--populationbook` compare les six commandes des effectifs datés sur 80 appels, dont 43 refus, dix modifications persistées et trois exports relus. Les entrées sont liées à une source, un site, une période et une unité. Le registre est chiffré pour l’utilisateur Windows. Le contrôle de concurrence vérifie les octets précédents avant de remplacer le fichier. L’import complet est testé sur 201 entrées avec une prévisualisation limitée aux 200 premières. Les dialogues Windows de choix de fichier ne sont pas automatisés. L’intégration des effectifs aux indicateurs et aux archives est un chantier distinct.

## Archives, échanges CSV et conflits de calendrier

La sonde `--readreceipts` rejoue 16 demandes de réouverture et d’export. Trois réouvertures aboutissent. Les tests comparent les octets du CSV, le contenu des cellules et le filtre du classeur, y compris les valeurs qui pourraient être interprétées comme des formules. Deux annulations conservent les fichiers existants. La parité des métadonnées, des grands volumes et des données géographiques et démographiques historiques reste à vérifier.

La sonde `--terraincsv` exerce 18 appels sur les échanges de référentiels en UTF-8, UTF-16 dans les deux ordres et Windows-1252. Elle vérifie les zéros initiaux, le séparateur, les guillemets, les octets exportés, l’état du brouillon et le rejet d’un fichier UTF-32.

La sonde `--calendarclashes` exerce 51 appels, dont 28 refus. Le poste retrouve le lot depuis les reçus du dossier partagé ou du registre PostgreSQL. Un ancien conflit enregistré sans cette identité exige de relire le registre. Il est impossible de modifier isolément un membre en conflit ou de remplacer la décision d’un groupe en attente de synchronisation. Les tests couvrent la réouverture chiffrée et une résolution de deux rendez-vous sur deux postes simulés. Le test PostgreSQL rejoue la décision après perte de l’accusé de réception. Ces essais utilisent uniquement des données fictives.

## Séries d’archives et édition du calendrier partagé

La sonde `--longview` utilise 14 relevés fictifs et compare 49 appels de la 6.4, dont 18 refus. Quatre analyses et les événements de progression sont comparés. La première couvre huit intervalles, neuf jours et quatre flux d’affectation. Les neuf rubriques comprennent les mouvements avec leur solde, jours sans observation, transferts, cohortes, durées, intervalles, variations de contribution, anomalies et scénarios. Une rupture interrompt les estimations. Les lectures ne modifient aucune règle d’alerte.

Le test de la première analyse attend les 28 mêmes variations, dont quatre provenant de requêtes. Les conditions, opérandes, calculs et regroupements doivent pouvoir se rattacher à des colonnes uniques avant le comptage. Le portage vérifie la révision et le contexte avant d’afficher les tickets encore visibles. Les anciennes archives sans réglages ou requêtes conservent un repli. La mémoire des cellules retenues est plafonnée à 256 Mio, en plus des limites du lecteur et des deux millions de lignes de la référence. Les grands volumes et l’annulation de l’analyse en cours doivent encore être qualifiés.

La sonde `--calendareditor` compare 54 commandes et huit synchronisations sur un registre fictif déjà rattaché. Elle contrôle les réponses, révisions, notifications, sélections et données relues après chaque étape. Le registre privé reste isolé et réapparaît après détachement. Le client vérifie la destination avant toute écriture partagée. Les écritures exigent une première synchronisation et une résolution des conflits déjà connus. Les tests supplémentaires vérifient la reprise après perte d’un reçu, la révocation des droits et la conservation des champs futurs.

Les contrôles de disponibilité des techniciens et des sites, les choix de ressource inactive, les indicateurs de synchronisation en cours et les conflits multiples d’une même intervention restent à comparer. La trace d’édition partagée utilise un registre local. Le test PostgreSQL distinct ne démontre pas à lui seul ces dix commandes dans l’interface.

## Localisation des tickets, réglages de tournée et heures de présence

Trois sondes reproduisent 127 appels de la version 6.4 sur des données fictives. Les deux captures de chaque sonde doivent être identiques. Les échecs attendus portent notamment sur les droits, la version du relevé, les doublons et les saisies invalides.

- `--terraindecisions` suit 65 appels dont 29 refus. Le test vérifie les cellules natives à chaque étape et rouvre les décisions locales chiffrées. Il contrôle cinq modifications, les aperçus sans effet, le remplacement des explications automatiques et le retrait des corrections. Les dates de mise à jour et les identifiants de sélection sont comparés après normalisation. La sélection est limitée à 2 000 lignes et les identifiants doivent être uniques dans tout le relevé.
- `--tourservices` compare 25 appels dont 17 refus. Les paramètres sont protégés par Windows, isolés par installation et relus après chaque appel. Le client refuse aussi les adresses ambiguës. Aucune adresse de fournisseur n’est appelée pendant ce test. Ces réglages ne prouvent ni le calcul routier ni le téléchargement de prévisions.
- `--calendarcoverage` compare 37 appels dont 10 refus concernant les plages horaires, les sites et les conflits. Le premier choix d’une identité inactive, la compensation en cas d’erreur d’écriture et les indicateurs du partage nécessitent des contrôles complémentaires.

Les impacts sur les tournées déjà enregistrées, la restauration à froid des anciennes archives avec corrections et les parcours complets dans la fenêtre restent à vérifier.

## Choix du technicien, créneaux, tickets personnels et rappels

La sonde `--calendaradvice` recharge cinq tickets d’une installation fictive, trois lieux et les interventions d’un calendrier partagé. Les 39 appels comprennent 15 refus. Les essais comparent aussi l’identité locale, les événements, les mutations en attente et les révisions. Une erreur de désérialisation est comparée par type et chemin du champ. La valeur de l’horloge est commune aux deux relectures.

Une ressource inactive peut être choisie dans le calendrier sans devenir disponible pour une intervention. Le technicien choisi retrouve deux tickets dont un seul reste à planifier. Le filtre des tickets réservés tient compte des interventions masquées par la page et de l’installation d’origine. Les suggestions comparent les horaires d’ouverture et les salles compatibles. Aucun rappel système n’est envoyé durant ces contrôles.

Deux autres tests Rust vérifient la conservation des indisponibilités sur le poste et l’interruption entre l’enregistrement de la ressource et celui du choix privé. Le rétablissement ne peut écraser une publication concurrente. La reprise après arrêt brutal entre les deux fichiers, les notifications Windows réelles et le registre complet des tournées restent à éprouver.

## Tournées du relevé et calendrier du poste

Cinq sondes de la version 6.4 exercent 177 appels dont 78 refus sur données fictives. Les 63 étapes de `--tourjournal` comparent le panier, les brouillons, les versions et le contenu du registre après chaque commande. Les 42 étapes de `--tourchanges` couvrent aussi les verrous, la comparaison et la reconstruction. Les 24 appels de `--tourselection` vérifient les filtres de recherche, les sélections périmées, les coordonnées et le réordonnancement de trois étapes.

Les 37 appels de `--tourschedule` comparent les visites, retards, capacités et alertes de présence. Le calcul remplace la version sauvegardée de la tournée par la proposition pour interroger le calendrier. Les 11 appels de `--terrainimpacts` montrent notamment que le regroupement de deux sites fait passer la tournée de trois à deux étapes et les trajets cumulés de 45 à 30 minutes. Le registre de la tournée est relu et comparé octet par octet après chaque action de correction.

Les identifiants et les horodatages générés sont contrôlés puis stabilisés pour les comparaisons. Les opérations du registre privé Rust utilisent un verrou et une écriture chiffrée commune aux tournées et au brouillon. Les essais supplémentaires vérifient les accès révoqués, les écritures concurrentes, la corruption, la seconde observation de même date et le cloisonnement des installations.

Les contrôles ne prouvent pas la reprise des anciens fichiers de tournées C#, les trajets fournis par un serveur, le rafraîchissement météo ni tous les conflits entre plannings partagés. La comparaison de réponses ne garantit pas la parité visuelle.

## Bibliothèque locale, journal de collecte et mémoire de Relais

La sonde `--libraryshelf` rejoue 74 appels, dont 31 refus, sur cinq fiches fictives et un conflit d’import. La recherche et les précédents sont comparés en détail, avec une tolérance de 10⁻¹² sur le score. Un second essai reproduit les recherches sans index, avec index et après invalidation du même nombre de fiches. Le préfiltre inclut les fiches privées et conserve les compteurs nécessaires au classement des fragments. La comparaison ne couvre pas toutes les écritures Unicode décomposées ni une bibliothèque d’un million de lignes.

La sonde `--captureledger` compare 106 étapes du moteur de collecte dont 27 refus. Le bilan et les pages sont relus après interruption, changement de rôle et vérification des fiches. La commande de collecte de la fenêtre a un contrôle distinct. Le scénario Windows `-Live` utilise une session WebView2 interceptée. Il lit le relevé tous statuts, sélectionne uniquement le numéro 75, relit le relevé et rouvre la bibliothèque. La fiche 42 reste exclue et aucune requête POST n’est émise pendant ce passage. Les essais suivants de confirmation emploient leurs propres écritures interceptées.

La sonde `--relaismemorybook` compare 115 commandes et six étapes de préparation ou de réouverture, dont 39 refus. Elle contrôle l’état du fichier chiffré, les changements de propriétaire, le contenu des exports et les dialogues de confirmation. La onzième correction montre onze versions antérieures dans la réponse immédiate. La réouverture en conserve dix comme en 6.4.

Les refus de navigation externe, les statistiques partielles de bibliothèque et les résultats du moteur pour deux propriétaires fictifs ne démontrent ni une ouverture réelle de GLPI ni l’identité du demandeur dans la fenêtre. La collecte automatique, les onglets supplémentaires, la mémoire liée aux tickets et l’usage intégral de cette mémoire par l’assistant restent à qualifier.

## Affectation des visites, examen de Relais et index des titres

Les quatre sondes de tournée cumulent 119 appels et 49 refus. Les 42 appels de `--tourgrouping` comparent le regroupement et les déplacements, les paramètres relus et le contenu du CSV. La tolérance de 10⁻⁹ porte sur les calculs géographiques. Le test vérifie la signature du classeur généré, sans établir son identité cellule par cellule. Les deux parcours de 24 étapes `--tourassignment` et `--tourstaffing` font varier la capacité déclarée. La proposition sans capacité ne place aucune visite, celle avec capacité en place trois. Le contrôle utilise les mêmes compétences pour le planning et pour l’agenda. Les 29 appels de `--tourstates` couvrent quatre changements d’état acceptés et dix refus de transition. Le registre est relu après chaque commande. Un conflit non arbitré reste bloquant. Le texte de refus Rust demande de consulter les détails du calcul au lieu d’en répéter les quatre premières alertes.

Les 57 appels de `--relaisexam`, dont 33 refus, comparent l’examen sur la bibliothèque fictive, les réponses en recherche seule, la notation et les exports. Les comparaisons portent sur les champs sémantiques, le rôle et la reprise. Le passage en direct et le ZIP isolé de 144 questions restent à porter. L’essai Windows du modèle local ne qualifie pas les réponses du banc avec génération.

La sonde `--titleindex` contrôle 65 commandes, neuf réouvertures et dix recherches internes. Les 41 refus et le classement sur vecteurs fictifs sont distincts du test du modèle BGE réel. Les réglages de cadence sont chiffrés par source. La collecte en ligne, les filtres détaillés, l’acceptation d’un pack proposé et l’ouverture externe restent à vérifier.

## Documents de Relais, briefing et services de tournée

Les 35 étapes de `--tourbriefing` comparent les visites, les changements après écriture et les fichiers HTML et ICS. La vérification contrôle les dates et les identifiants avant de normaliser les seules valeurs variables. Le rattachement du matériel au départ reste à vérifier. Les 33 étapes de `--tourproviders` vérifient les demandes et les refus. Les huit cas de `--tourresponses` passent par des réponses HTTP en mémoire, dont six en erreur. Le transport Windows est raccordé sans contacter les fournisseurs pendant les essais.

Les 68 appels de `--relaiscopies` couvrent le chargement, l’aperçu, les fichiers enregistrés, les annulations et 42 refus. Les 103 étapes de `--relaisguides` incluent deux réouvertures, une réécriture de source et 41 refus. Les 20 étapes de `--relaispreparation` vérifient la reprise et la préparation. Les 22 classeurs de `--relaisworkbooks` testent sept lectures et quinze refus. La conservation du dernier résultat lors d’un changement de profil diffère du témoin pour protéger les données. Le PDF, l’OCR positif et la consultation pendant le traitement restent incomplets.

Les essais Windows de BGE vérifient que les deux vecteurs chiffrés sont réutilisés après réouverture. Le test CPU de Qwen 3.5 2B contraint la structure de sortie et vérifie que la citation figure dans le guide fictif. Il ne valide ni une réponse libre ni le circuit complet OpenCode.

## Préparations des visites et contrôles des mises à jour

Les essais de référence Windows emploient uniquement des données fictives. Les 33 appels de `--fieldcatalogue` comparent les droits, les révisions et le catalogue relu après fermeture. Les 48 appels de `--fielddesk` vérifient les fiches par ticket et les besoins en matériel. Les 57 appels de `--fieldvisits` couvrent dix états de calendrier avec répétition, modification, suppression et réouverture. Les 38 appels de `--fieldprint` comparent les pages HTML, les marques d’impression, les annulations et les refus. Des essais Rust complémentaires vérifient les kits non vides et la sélection d’une tournée entière.

Le registre Windows est chiffré et séparé par installation. Le client refuse de le transférer implicitement dans un espace partagé. Les versions concurrentes et leur résolution, la réplication des fiches et le rattachement des marqueurs à la vue de départ demandent encore une validation distincte.

Les 72 cas de `--updatedesk` comprennent 47 appels de l’interface et 25 paquets rejetés. Trois réponses favorables au Technicien dans la référence sont refusées par le magasin administrateur Rust. Ces écarts sont vérifiés séparément et restent ouverts. Aucune installation, restauration ou écriture dans une version distribuée ne fait partie de cet essai. La préparation finale et la vérification Authenticode restent à porter.

## Carte de travail, reprises de collecte et préférences

Sur le HP, les 100 appels de `--mapdesk` portent sur trois relevés fictifs et trois profils. La vérification compare les réponses, les erreurs, le contenu destiné à la copie et le brouillon de tournée, y compris après sa réouverture. Seuls les identifiants générés sont renommés de manière bijective. La carte distingue les doublons des tickets uniques, les statuts inconnus des tickets clos, les sites vides, les affectations et les lieux ambigus. Les 16 appels de `--tiledesk` après 52 ouvertures vérifient l’accord par aperçu, sa révocation et l’éviction, sans requête vers le fournisseur. Les parcours du portail utilisent le JavaScript de la 6.4 et un fichier synthétique pour vérifier les lignes et la sélection.

Les 69 appels de `--collectiondesk` couvrent le suivi d’une lecture, les demandes de pause et d’arrêt et la réception des fiches. Les 25 étapes de `--collectionrecovery` comparent les reçus de lecture, dont les réutilisations et les arrêts successifs. Le changement de source ou de périmètre invalide une reprise. La qualification de la reprise complète après reconnexion, des anciens journaux sans sélection figée, des quotas et de la planification reste ouverte.

Les 43 appels de `--launchdesk` vérifient le démarrage, les rôles, la copie, le choix du dossier et une sélection de champs des réglages. La référence utilise un sélecteur et un presse-papiers de test. L’état chargé est comparé sur les droits, la visibilité, les compteurs et les révisions. Les titres, dates et libellés de provenance de l’historique de test restent propres au moteur qui les génère. Ces relevés ciblés ne certifient ni l’ensemble des réglages ni l’identité visuelle de tous les écrans.


Le vérificateur de la carte exige la séquence réelle de sélection, un unique refus pour la ligne hors périmètre, la relecture des lignes et du point ciblé, puis la désélection. Une erreur de sélection différente ou une récupération incomplète échoue avec et sans modèle.

## OpenCode, lecture des PDF et corrections de sites

Les quatre scénarios de `tests/SourceSessionReference` utilisent des fichiers fictifs et une archive officielle vérifiée. Leurs sorties de référence sont conservées dans `rust/parity`. Rejouer les tests `harnessdesk`, `ocrdesk` et `sitedesk` du paquet Windows `pilot-portal`. Les profils, erreurs, décisions et modifications du stockage sont vérifiés séparément.

- `--harnessdesk` couvre 74 appels, avec des transferts simulés pour les états en cours, annulé et en erreur. `--opencodehp` et le test isolé `hp_pinned_opencode_242_import_toggle_remove_and_reopen` comparent neuf actions sur la vraie archive Windows x64 2.4.2 indiquée par `GLPI_OPENCODE_ZIP`. On vérifie les empreintes de l’archive et de l’exécutable, l’état après réouverture et le retrait. Le contrôle réseau séparé `hp_opencode_242_winhttp_download` avec `GLPI_OPENCODE_TEST_DOWNLOAD=1` a reçu les 132 591 756 octets de la distribution, contrôlé l’installation désactivée et retiré la copie temporaire. OpenCode ne tourne jamais pendant ces essais. Le client conserve la préférence d’activation et le choix graphique. L’exécution du composant et l’accélération graphique restent à faire.
- `--ocrdesk` compare 27 appels. La référence 6.4 a échoué pendant le rendu de la page sur ce poste. Trois préparations explicites `@review` permettent de poursuivre les essais après cet échec. Le client Rust produit réellement un JPEG et appelle la reconnaissance Windows sur un PDF fictif vierge. Les passages importés, les refus et la révocation sont contrôlés. Le résultat de la reconnaissance sur une page imprimée et la réussite du rendu C# restent à comparer.
- `--sitedesk` reproduit 72 des 76 résultats, dont 53 refus. Les étapes 5, 68, 69 et 70 gardent une restriction supplémentaire pour le technicien sur la distribution partagée. Les trois opérations de correction restent partielles. Les tests contrôlent aussi les échecs de sauvegarde et de validation, le contenu avant et après et le profil autorisé.

## Sauvegardes, identités et corrections de sites

Ces tests utilisent des comptes et des données fictifs dans un répertoire temporaire Windows. Rejouer les options de `tests/SourceSessionReference` puis les tests de `pilot-portal` avec les filtres `backupdesk`, `identity_book` et `sitedesk`.

- `--backupdesk` et `--techbackupdesk` exécutent le même scénario de 53 appels en faisant varier le plafond du profil. La deuxième sortie doit correspondre à la première après substitution du seul rôle administrateur. Les tests comparent 38 étapes administrateur et 43 étapes technicien, les dix refus demandeur et les notifications. Ils contrôlent les copies de sécurité, la réouverture, les conflits, l’interruption et la file de publication. Les deux profils utilisent des espaces chiffrés distincts. Les sauvegardes restent partielles. Le client Rust a son propre format, ne reprend pas les anciennes archives et limite la reprise personnelle aux notes et aux préférences reconnues. Les copies de sécurité du technicien restent visibles dans sa liste.
- `--identitybook` compare 86 appels dont 35 refus. Le répertoire tient compte des affectations, des ressources, du planning et des tournées rattachées au relevé navigateur vérifié. Le choix rapide ne parcourt pas le relevé. Les tests contrôlent le retrait, les séparateurs, la réouverture, les révisions et la distinction entre sélection et création de ressource. La comparaison ne couvre pas tous les tris régionaux et fuseaux Windows.
- `--sitedesk` reproduit désormais les 76 étapes dont 54 refus. Le technicien peut consulter et appliquer une correction depuis les deux fichiers configurés sans accès à l’export administratif. Un test de réussite distinct contrôle la mise à jour et sa sauvegarde. Le changement de profil et l’échec de persistance invalident la confirmation. Le client protège toujours la grille active.

Les outils facultatifs de la palette et le mode compact sont des extensions du client Rust. Ils ne gonflent pas le décompte des 537 commandes. Les essais de la palette utilisent un répondant en mémoire pour les contrôles d’écran, complété par des tests Windows du stockage chiffré. Aucun brouillon ne déclenche d’envoi.

## Suivi des envois, affichage, liste et travaux en cours

Les quatre jeux fictifs de la 6.4 s’obtiennent en exécutant deux fois les options `--receiptrecovery`, `--jobsdesk`, `--recordsdesk` et `--displaydesk` de SourceSessionReference sur des destinations neuves. Comparer les octets puis lancer les tests Rust du portail sous Windows avec les filtres `receipt_recovery`, `jobsdesk`, `recordsdesk` et `displaydesk`.

- Après interruption, les reçus, brouillons privés, profils et limites de texte sont contrôlés après réouverture. Le rapprochement du brouillon couvre 42 cas distincts. Les essais de formulaires interceptent les requêtes. Le statut inconnu exige une relecture et ne déclenche jamais une seconde écriture.
- Les activations et les arrêts du journal sont privés. Les ordres d’annulation répondent aussi à l’utilisateur simple. Les messages du journal global de la 6.4 ne sont pas repris. Le client garde le résultat d’une transaction en cours de validation et ne force pas l’arrêt d’un processus tiers.
- Les listes et l’atelier de correction partagent les mêmes localisations. Le retour à une ligne exige un identifiant unique et le même périmètre. Une page isolée ne prouve pas l’équivalence d’un relevé à l’autre.
- Les réglages affichés sont relus sur disque. Un autre profil ou une écriture concurrente invalide le contexte de sauvegarde. Ces tests comparent les données et le comportement. Ils ne certifient pas les pixels ni le placement sur un second écran.
- La comparaison par ticket et les aides de la palette complètent la fenêtre d’origine sans modifier le total des 537 commandes. Les essais visuels utilisent un répondant en mémoire pour ces aides et des contrôles Rust séparés pour les données.

## Requêtes de service, chronologie et relevés hors connexion

Les options `--querydesk`, `--querylinks` et `--offlinecollection` de SourceSessionReference produisent chacune un fichier sur une destination neuve. Deux exécutions indépendantes ont produit les mêmes octets. Sous Windows exécuter les tests du portail avec les filtres `requetes::desk`, `offlinecollection_`, `guide_` et `retention_`.

- Sur trois relevés, 89 demandes d’aperçu et 164 explications couvrent aussi dix refus. Les identifiants de calcul sont vérifiés puis remplacés par leurs indices d’émission dans les deux programmes. Quatre autres contextes contrôlent 168 effets de 12 comparaisons sur les indicateurs, y compris les refus de filtre et la conservation du résultat antérieur. Les essais ne prouvent pas les temps d’annulation sur une très grande table.
- Sur deux caches fictifs sans passage conservé, 58 commandes vérifient l’état, les droits et les refus. Le fuseau doit être celui de Windows et l’instant de l’activité doit être lisible avant remplacement par deux repères fixes. Une installation non prouvée ne peut pas reprendre le journal du profil sélectionné. La consultation d’un journal existant pour un cache de navigateur est couverte par la sonde `--savedcollection`.
- Les aides de chronologie exigent des mentions publiques explicites et refusent de déduire un intervalle sur un extrait filtré ou incomplet. Les repères privés recherchent une empreinte unique de la ligne entière sans copier le message. Le nettoyage facultatif des versions ne retire que les anciennes versions du type retenu. Chaque texte courant reste conservé. Les contrôles de fenêtre sur répondant fictif complètent ceux du stockage Windows et ne comptent pas comme de nouvelles commandes de la 6.4.

## Contributions, apprentissage manuel et simulations de charge

Les options `--teamdesk` et `--relaydesk` de SourceSessionReference produisent sur des chemins neufs deux séries de commandes sur des données fictives. Refaire les deux passages et comparer les octets. Exécuter les tests Windows du client avec les filtres `teamdesk_`, `relaydesk_`, `workload_observed_age`, `workload_rounding` et `demo_priority_change`.

- Les 38 appels d’équipe couvrent 20 refus. La réouverture contrôle le tri, la suppression et les révisions. Le mode privé a son propre registre chiffré. La synchronisation ultérieure ne reprend pas les documents privés. En mode partagé, les écritures confirmées entrent dans la file de synchronisation, même si le document porte le statut de brouillon. Le contrôle utilise un dossier fictif sans connexion. Le contenu JSONL est contrôlé séparément de la boîte de dialogue.
- Les 67 commandes de mémoire, dont 19 refus, couvrent aussi deux réouvertures. Les identifiants variables sont remplacés après contrôle. Un ticket modifié, un passage remplacé ou un changement d’identité invalident la preuve. Les anciens avis opaques restent conservés. Le test d’un demandeur utilise une identité fictive explicite, sans l’inférer d’une entité ou d’une adresse.
- L’âge et les simulations lisent le relevé courant. Les tickets sans identifiant unique ou sans statut reconnu sont décomptés séparément. Le rang des 90 % utilise le plafond du rang croissant. Le groupe le plus ancien contient le plafond de 10 % des ouverts datés, avec départage par identifiant. Seul un compteur explicite autorise à indiquer l’absence de suivi public. Les tests de palette sur répondant fictif vérifient les hypothèses, leur invalidation et le retour aux lignes du relevé. Aucune hypothèse ne crée une affectation ou un rendez-vous.

## Modification des requêtes et dates de synchronisation

Les deux sorties de `--queryedits` sont identiques. Les tests Windows `queryedits_` relisent les définitions chiffrées à chaque étape des 90 commandes de référence, y compris 59 refus et 11 états. Les calculs et les aperçus d’import sont identifiés par ordre d’émission après contrôle du format. Les variantes de vocabulaire propres à la démonstration sont testées séparément.

Le contrôle `sync_timing_` utilise deux emplacements fictifs de partage sur disque. Un succès suppose l’échange des tickets et de l’équipe, et ne déclenche jamais une seconde écriture si son reçu local échoue. La consultation du calendrier ne lance aucune synchronisation. Elle exclut les reçus étrangers, incomplets ou illisibles et ne recrée pas l’autorisation d’envoi automatique après redémarrage.

## Alertes et santé des collectes

Les tests `alertdesk_` rejouent les observations d’une collecte sur les deux moteurs, en mémoire côté référence et avec un journal chiffré côté Rust. Les 34 commandes comprennent sept évaluations automatiques. Les essais de santé séparent le dernier succès, la dernière tentative et le seuil d’échecs. Un changement de sélection invalide la liaison au catalogue. Le test ne contacte aucun serveur GLPI.

La référence `--alertseries` complète les mesures sur quatre configurations par trois séries de 109 mesures. La comparaison porte aussi sur les indices des contributeurs lorsque deux lignes ont le même numéro et sur les valeurs remplacées par le dictionnaire du rôle.

## Plannings et conflits simultanés

`--calendarpairs` enregistre sept demandes dans la base SQLite jetable, dont un refus de profil et deux divergences pour le même rendez-vous. La projection Rust décompte séparément les conflits par identifiant. `--calendarclock` compare les quatorze états exposés par la fiche et le résumé, après réouverture ou changement de destination. Les dates fixes sont injectées uniquement dans le profil temporaire. Les pannes et interruptions de synchronisation ne sont pas couvertes par ce dernier essai.

## Calendrier par profil, tournées, export de carte, total, conservation et routines

Les options `--calendarroles`, `--calendarroutes`, `--mapexport`, `--librarytotal`, `--retentiondesk` et `--routinedesk` de SourceSessionReference produisent chacune un fichier sur une destination neuve. Sous Windows, exécuter les tests du portail avec les filtres `calendar_roles`, `calendar_routes`, `mapexport_`, `retentiondesk_` et `routinedesk_`, ainsi que les tests du module `relais_live::connection::totals`.

- Les 97 appels du calendrier rejouent l’aperçu, le déplacement, l’enregistrement et la synchronisation pour chaque profil, avec réouverture du registre à chaque étape. Un aperçu ne franchit ni un changement de profil, ni une expiration, ni une réouverture. Un identifiant falsifié n’est pas ramené à la série connue.
- Les 31 appels des tournées relisent le registre chiffré et l’agenda réel à chaque appel. Les étapes enregistrées ou terminées bloquent les créneaux proposés. Les tournées d’un autre portail, d’un profil verrouillé ou d’un registre corrompu sont exclues. Le passage de minuit UTC et deux tournées qui se chevauchent sont testés séparément. Aucun écran ni réseau n’intervient dans cet essai.
- Les 40 exports CSV et Excel depuis la carte combinent lieux, panier, recherche et tri, y compris une sélection périmée ou invalide. Le client transmet des numéros de ligne issus du résultat de la carte Rust. Un nom de lieu ou un périmètre fourni par la page n’autorise jamais un export.
- Les 70 appels du total des tickets couvrent les profils, les modes et les refus. La page peut demander un total, jamais en fournir un. Seule la session native apporte l’identité, l’observation et les titres. Le total reste indisponible hors source vérifiée.
- Les 21 appels de conservation lisent et enregistrent la durée, le nombre maximal d’archives et le budget disque pour tous les profils. Un refus conserve les réglages précédents et les valeurs injectées sont rejetées. Les anciens profils restent lisibles.
- Les 29 appels de planification lisent et enregistrent la même planification chiffrée que le panneau Sources. Lire ou enregistrer ne rattache ni navigateur, ni partage, ni tâche de fond. Une source non vérifiée, un conflit ou une annulation n’activent jamais de collecte. Le journal des services et la santé des sources ne sont pas couverts.

Le tri privé expliqué, la relecture d’une journée et le mode compact sont des extensions du client Rust. Ils ne modifient pas le décompte des 537 commandes. Les extensions de la fenêtre d’origine sont contrôlées avec des fins de ligne Windows et Unix.

## Recherches mémorisées et démarrage de la collecte

L’option `--sourcedesk` de SourceSessionReference produit un fichier sur une destination neuve. Sous Windows, exécuter les tests du portail avec le filtre `sourcedesk_`.

- Les 39 commandes, dont 21 refus, rejouent l’enregistrement, la sélection, la capture et le retrait pour les trois profils. Chaque état persistant est scellé puis relu avant d’être comparé. L’identifiant généré est remplacé par son rang dans les deux programmes.
- La sélection, les limites et la connexion sont enregistrées en une seule écriture chiffrée, après confirmation. Un changement de portail efface la recherche active et le total attendu. Le catalogue de veille séparé n’est pas modifié et aucune collecte n’est lancée.
- La fenêtre ne reprend que sept réglages d’acquisition. Une recherche qui contient des sélecteurs ou d’autres réglages est refusée et la source précédente est conservée. La 6.4 compte aussi un retrait sans effet sur une liste vide, le client Rust ne compte que les changements réels.

L’option `--collectdesk` enregistre 25 situations de démarrage et d’interruption de la collecte, identiques sur deux exécutions. Sous Windows, exécuter les tests du portail avec le filtre `collectdesk_`.

- Les 163 appels sont rejoués en pilotant `startup::Offer` directement, pas le répartiteur : offre unique par lancement, jeton du lancement, demande consommée une seule fois, y compris si le poste est occupé ou en cours de saisie.
- Une fois l’exécution réservée, les réglages, le relevé affiché, le poste et l’état des interfaces réseau sont contrôlés une seconde fois. Un changement depuis l’ouverture annule la collecte automatique sans la reporter. Une autre collecte demandée pendant le lancement désarme l’offre.
- Seul le détenteur du lancement peut l’interrompre. La lecture des tickets arrête la collecte automatique avant de poursuivre.
- Comme dans la référence, la collecte ordinaire et la lecture des tickets sont fictives dans cette comparaison.

### Raccordement au collecteur de la fenêtre

Depuis la décision D5 du 31/12/2026, l’offre de démarrage lit l’état réel de la fenêtre d’origine : réglage du poste, source GLPI utilisable, relevé affiché, formulaire ouvert, traitement en cours et état des interfaces Windows. L’offre est unique par lancement. Une offre admise ne lit rien tant que l’opérateur n’a pas réglé la recherche puis cliqué sur « Charger cette recherche » dans la fenêtre GLPI privée, ouverte après confirmation ; l’attente expire après 15 minutes. Le client ne conserve aucune session GLPI. La réponse de la lecture devient celle de `collect.startup`. Un refus de la confirmation ou la fermeture de la fenêtre privée répond `skipped` avec le motif `declined`, sans échec. La consultation des tickets ou `collect.startup.interrupt` arrête la lecture en cours. Une liste GLPI rouverte depuis le cache peut recevoir l’offre de démarrage. Les copies de fichiers et les archives historiques restent exclues.

Le test `original_startup_reads_the_window_and_owns_its_deferred_reply` couvre `Live::seen` et la reprise de la réponse par `Offer` (`hold`, `settle`, `release`), pas les fonctions de `Host`. Les parcours Windows tournent en simulation, où l’offre reste fermée. Le lancement et l’arrêt réels n’ont pas été exercés sur un GLPI.

L’export du diagnostic de collecte reproduit l’écriture indentée de .NET sous Windows : deux espaces, fins de ligne CRLF et échappements `\uXXXX` hors ASCII imprimable.

## Issue des échanges dans le planning

L’option `--calendarfaults` de SourceSessionReference lance de vrais échanges 6.4 sur un dossier partagé jetable, puis relit le planning. Seule la date de la dernière réussite est fixée. Deux exécutions donnent les mêmes octets. Sous Windows, exécuter les tests du portail avec les filtres `calendarfaults_` et `sharing::tests`.

- Les 14 relevés de `calendar.get` et `calendar.summary` sont rejoués après une réussite, deux documents en attente, un dossier remplacé par un fichier, la reprise et un registre endommagé. L’état, le libellé, les files, la dernière réussite et l’échéance sont comparés.
- Le client Rust garde l’issue du dernier échange en mémoire, pour un site, un profil et une destination. Un changement de réglages la masque. Après un redémarrage, seule la dernière réussite enregistrée réapparaît.
- Les envois et réceptions comptent les documents, y compris ceux que le poste relit après les avoir publiés, comme la 6.4. Un test échange un ticket et une visite entre deux postes sur un vrai dossier.
- Une destination absente est signalée comme indisponible. Tout autre refus demande de vérifier le partage. Une demande annulée avant son admission ne change pas le libellé. L’interruption en cours d’échange n’est pas couverte par la référence.
- Deux écarts volontaires demeurent. La 6.4 publie les réglages métier au premier échange et annonce donc un envoi que le client Rust ne fait pas. Après un échec, la 6.4 réessaie seule à l’échéance suivante, le client Rust attend un nouvel accord.

L’option `--exchangedesk` rejoue les mêmes échanges et relit la bibliothèque. Sous Windows, exécuter les tests du portail avec le filtre `exchangedesk_`.

- Les 7 relevés de `library.get` comparent l’état, le libellé, le conseil affiché après un dossier indisponible, le mode, les files de tickets et de contributions, les documents du dernier échange réussi et la présence d’une tentative. Un échec garde les décomptes de la réussite précédente.
- La référence ne conserve que la présence de l’heure de tentative et du détail d’un registre endommagé. Le client Rust affiche un conseil fixe et jamais le texte d’un refus, qui pourrait citer un chemin ou une réponse du serveur.
- La chronologie de publication du collecteur, le retard d’import et les conflits du dernier échange ne sont pas suivis par le client Rust. Ces champs restent vides.

## Inspection d’une recherche GLPI dans la fenêtre d’origine

Hors démonstration, « Connecter le navigateur » demande une confirmation native. L’opérateur ouvre Tickets, règle la recherche et clique sur « Confirmer cet onglet ». La fenêtre vérifie le profil, l’installation et le contexte GLPI. Elle attend ce clic jusqu’à quinze minutes sans extraire de relevé. « Afficher le navigateur » restaure la fenêtre privée. La réduction maintient la session en mémoire jusqu’à sa fermeture ou son expiration.

« Actualiser les onglets » annule le choix précédent. « Inspecter » expose le libellé, les en-têtes et les dimensions des tableaux visibles du document principal. L’adresse affichée exclut la recherche. Un changement de fenêtre, d’adresse, de révision, de tableau ou de colonnes invalide le choix. Les clés des tableaux restent dans le contrôleur privé. La surbrillance est temporaire.

« Extraire cette page seulement » compare deux lectures de la page, sans téléchargement. Si le nombre de lignes est inférieur au total annoncé, le logiciel indique un relevé incomplet. Pour étendre la lecture, il faut une page complète ou un seul tableau avec un export CSV direct toutes pages vérifié. Le remplacement de la grille intervient après les contrôles. L’archivage suit le réglage de l’historique.

La sonde 6.4 `--browserchoices` lance 31 appels aux gestionnaires sur une surface Playwright fictive. Elle couvre les révisions, les deux tableaux, la recherche modifiée, les profils, la visibilité et trois refus de lecture manuelle. Le test Chromium vérifie la projection, la surbrillance et le refus après modification d’en-tête. Le parcours Windows `--check-live` exerce séparément la connexion sur des pages interceptées, la sélection, la lecture, le masquage et le refus après actualisation. Ces essais ne couvrent ni un serveur réel ni le SSO. La référence ne mesure pas la réussite de la lecture manuelle.

Le contrôleur gère une seule page Tickets. Les onglets multiples, les cadres internes, les repères persistants, la préparation des colonnes et la pagination sans export direct restent à couvrir. Le choix ne survit pas à la fermeture de la connexion.

## Dernier relevé GLPI hors connexion

Le client conserve la dernière grille vérifiée par le contrôleur privé après la collecte de l’historique, de la recherche affichée ou du tableau choisi. La protection Windows et la séparation des profils sont celles du cache automatique des fichiers. Les anciennes copies de fichiers restent compatibles. Le logiciel conserve les lignes, l’interprétation des colonnes, la date, le total attendu, la méthode et l’installation. Il ne garde ni session de navigateur, ni cookie, ni paramètres de recherche. Une page partielle reste incomplète à la réouverture. Si le stockage échoue, l’application signale l’erreur et conserve la génération précédente.

La restauration ferme le contrôleur privé. La fiche de la source indique une lecture hors connexion. Les actions en ligne restent bloquées. Le journal est recherché uniquement dans la bibliothèque de l’installation enregistrée. Une liste de fichier ne fournit aucune installation. La lecture ne crée pas de bibliothèque, ne reprend pas un traitement interrompu et n’attribue pas la couverture d’un ancien passage aux lignes affichées. Le bilan décrit le dernier passage terminé, même si un autre passage est en cours.

- `--browsercache` exerce 16 appels de la version 6.4 sur deux relevés, complet et partiel. Les réponses de restauration sont comparées sur les champs de source et de couverture. Seule l’heure d’écriture du cache est normalisée après vérification.
- `--savedcollection` exerce dix appels après changement de source. Il compare le bilan, le périmètre, le dernier rapport, les entrées, la pagination des événements et les refus. Le test Rust rouvre la bibliothèque chiffrée. Les vérifications portent sur les champs indiqués dans la sonde, sans comparaison graphique.

La copie chiffrée reste limitée à 16 Mio. La restitution des preuves géographiques et des populations d’analyse depuis cette copie reste à faire.

### Revue du lot 77

Le rejeu Windows de `browsercache` et de `savedcollection` a réussi. Le client d’origine expose les métadonnées des listes GLPI conservées et des fichiers sans exiger une connexion. La matrice classe désormais `cache.state` comme portée. La restitution des populations et des localisations reste à contrôler pour `cache.restore`. Les cas de journaux interrompus restent à vérifier séparément.

### Lecture après interruption, lot 78

La référence 6.4 relit le dernier passage de l’installation par heure de début puis identifiant. Le cache GLPI applique cet ordre même si le journal n’a pas d’heure de fin. Un ancien passage explicitement demandé reste accessible. Une installation étrangère, un changement de profil ou un identifiant incorrect ne donnent accès à aucune entrée. Cette lecture n’appelle ni la récupération des journaux abandonnés ni la reprise du collecteur.

Les sondes `savedrunning`, `savedpaused`, `savedstopped` et `savedinterrupted` ajoutent chacune dix appels au scénario `savedcollection`. Elles quittent le passage après la lecture d’une fiche, avant sa confirmation. Le contrôle vérifie le dernier rapport, l’état, la disponibilité, la préparation, les entrées à reprendre et la pagination des événements après changement de source. Il relit aussi le statut après chaque appel, y compris après un refus. Le passage reste indisponible pour les actions en ligne. L’état affiché provient du journal et ne signifie pas que le processus correspondant tourne encore.

### Revue du planificateur au lot 79

Les contrôles Windows du lot 78 rejouent les deux passages de préparation, le changement de source, les cinq états du journal conservé et les refus sur changement de profil. La fenêtre appelle le planificateur sur le relevé chargé et consulte l’installation conservée pour un cache. Ces essais couvrent les files, le périmètre et les événements. Les trois opérations passent à l’état porté. La collecte réelle sur un serveur de production reste hors de ces essais.

Le bilan `library.collection.get` garde un écart distinct. Le modèle général indique encore une limite fixe et doit tenir compte de la restauration en attente dans les réglages automatiques.

### Limites de lecture et restauration, lot 80

La fenêtre calcule la taille du passage avec la limite de la recherche, bornée entre 1 et 25. Le mode grand inventaire prévoit 25 lignes. En consultation du cache, le modèle hors connexion conserve son propre motif de suspension.

Le client examine uniquement le journal des préférences de colonnes de cette installation et de ce navigateur. Un enregistrement en attente, étranger, illisible ou dont la fin ne peut pas être vérifiée suspend la collecte à l’ouverture et la programmation. La décision est contrôlée une seconde fois après réservation de l’offre. La surveillance native d’Edge revérifie son journal avant chaque passage. Aucun journal n’est créé, modifié ou effacé par ce contrôle.

La référence `collectionlimits` compare neuf lectures de `library.collection.get`, neuf états de programmation, neuf décisions d’ouverture et quatre déclenchements du minuteur. Les appels utilisent un profil temporaire et un échange de bibliothèque neutralisé. Seul l’horodatage variable de la dernière écriture est normalisé dans le journal exporté. Les tests comparent les motifs techniques et la présence de l’explication. Le texte Rust renvoie vers le client 6.4 pour terminer la restauration. Il ne promet pas que la prochaine lecture manuelle modifiera les préférences GLPI. Une adresse de préférences sur une autre origine reste considérée comme non vérifiée.

## Vérifier une reprise de collecte · 1er janvier 2027

Dans la fenêtre d’origine, « Reprendre » confronte la session GLPI au passage arrêté. La confirmation distingue cette vérification de la comparaison entre le relevé chargé et le relevé utilisé pour la sélection. Elle indique les entités sélectionnées et celles du relevé courant. Un changement de profil, de révision ou de passage invalide la confirmation. Le changement de relevé ne modifie jamais la liste gelée. Sans empreinte exploitable, notamment pour un ancien journal, la comparaison du relevé reste indéterminée.

Les treize appels de `collectionresume-session.json` utilisent le gestionnaire 6.4 et son journal SQLite temporaire. Le navigateur fournit une page synthétique. Le rejeu Rust rouvre la bibliothèque et contrôle le rapport après chaque aperçu. Il distingue le passage sans index, la session inconnue, le changement de liste seul, le changement de session seul, le profil refusé, le passage actif et la bascule de source. Les empreintes calculées par les deux moteurs sont opaques et comparées à correspondance constante. La lecture d’un serveur réel et le traitement complet des anciennes sélections restent à vérifier.
