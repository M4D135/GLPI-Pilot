# GLPI-Pilot 5.9.10 · Windows x64 · Évaluation privée

## Installation complète

Sur la [page de la version](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.10), enregistrez les trois parties du ZIP et `Assembler.cmd` dans le même dossier. Gardez les noms d’origine. Lancez le script sous Windows pour réunir les parties et vérifier le SHA-256. Vous pouvez aussi ouvrir le fichier `.001` avec 7-Zip, les trois parties côte à côte.

Extrayez tout dans un nouveau dossier local court et accessible en écriture, par exemple `D:\Pilot`. Lancez `GLPI-Pilot.exe`. Conservez l’ancienne installation pendant vos essais. La mise à jour automatique d’une édition allégée vers cette édition complète est désactivée.

Le ZIP reconstitué dépasse 4 Go. Choisissez un disque NTFS ou exFAT, avec 21 Go libres si les parties, l’archive et le dossier extrait restent sur le même disque. Il s’agit d’une installation par extraction complète.

Gardez le dossier **models** à côté de **wad** et de **GLPI-Pilot.exe**. Il contient déjà **Qwen3.8-4B distillé · Q4_K_M** d’Empero, le plus petit modèle de conversation du catalogue actuel. Vous pouvez l’utiliser sans téléchargement supplémentaire. Un autre modèle déjà sélectionné dans le profil Windows reste prioritaire s’il est disponible.

Le pack comprend WebView2 fixe, Firefox pour Playwright, FFmpeg, le moteur .NET autonome, llama.cpp pour processeur, les bibliothèques CUDA de génération, OpenCode, le routeur, BGE-M3, le reclasseur et KBZA. Les pilotes matériels compatibles restent à installer sur chaque poste. CUDA se règle par poste. L’accès direct à GLPI dépend du réseau et de la session de la personne.

## Retrouver les réglages

**Réglages › Assistant** s’ouvre sur le modèle local. Les boutons **Importer un GGUF ou un ZIP** et **Créer un MasterPack** restent en haut de la carte, même lorsque la liste des modèles est repliée. La recherche des réglages accepte aussi « MasterPack ».

**Réglages › Chats et consignes** regroupe le contexte commun et les deux profils. Sur un écran large, les formulaires technique et utilisateur se présentent côte à côte. Sur un écran étroit, ils se suivent. Changer de rubrique dans les réglages conserve la saisie en cours. **Enregistrer les deux chats** applique les modifications. Les règles et les mémoires existantes restent en place lors de la mise à jour.

## Libérer de la place

Dans **Réglages › Assistant › Choisir ou gérer les modèles**, cliquez sur **Supprimer…** sur la ligne voulue. Lisez le nom, les emplacements et le volume des fichiers avant de confirmer. Cette opération définitive concerne les copies gérées de ce modèle dans le profil Windows et dans le dossier portable ouvert, y compris les fichiers de téléchargement incomplets. Si vous avez lancé le logiciel depuis un MasterPack partagé, travaillez d’abord sur votre propre copie.

La suppression du modèle utilisé laisse la place à un autre modèle installé. Si aucun modèle ne reste, vous devrez en installer ou en importer un pour utiliser le chat. Les autres modèles, BGE, la mémoire et les tickets restent en place. Vous pouvez aussi retirer un ancien modèle reconnu qui ne figure plus parmi les téléchargements proposés.

## Traitement des demandes

Le modèle de conversation passe par OpenCode. Pour chaque question, l’assistant vérifie que KBZA est prêt, que le rappel a abouti, que BGE a préparé la question et que le reclasseur est disponible. Un rappel réussi peut être vide. Sans passage à classer, aucun score n’est fabriqué.

Le modèle local rédige la réponse dans OpenCode. Si la recherche a fourni des passages sans produire de réponse rédigée, une étape de rédaction reprend ces éléments. Une explication générée doit être confrontée aux extraits cités. Les formulaires, autorisations, confirmations et bilans de lecture restent gérés par l’application.

Quand le modèle ou le rappel KBZA manque, le chat indique le blocage et permet de réessayer. Ce comportement peut aussi se produire si le rappel est exclu volontairement. Pendant le téléchargement ou le contrôle d’un modèle, le modèle déjà installé reste utilisable. L’activation attend la fin de la demande en cours.

Les recherches ouvrent les pages en arrière-plan sur les navigateurs Edge et Chrome compatibles. Un affichage bref reste possible, en particulier avec Firefox ou si le navigateur de repli est nécessaire. Le portail reste accessible pour la connexion et les demandes du SSO.

## Piloter l’application et travailler sur une copie

- Dans **Assistant › Piloter**, décrivez la vue recherchée. Relisez la proposition puis confirmez pour ouvrir une page accessible à votre profil. Les opérations sur les tickets conservent leurs contrôles et leurs confirmations. Le modèle ne dispose ni d’un terminal ni du contrôle général de Windows.
- Dans **Assistant › Fichiers et Web**, ouvrez une copie locale ou collez du texte. Vous pouvez préparer un brouillon avec OpenCode, masquer des colonnes et produire un nouveau fichier. Les formats proposés comprennent XLSX, CSV, TSV, DOCX, PDF, Markdown et texte. Les conversions privilégient le contenu et peuvent perdre la présentation. Pour un classeur, seule la première feuille visible est lue.
- Vérifiez l’aperçu puis utilisez **Enregistrer une copie**. L’aperçu est limité à cinq lignes et vingt colonnes. Contrôlez le fichier entier avant de le transmettre. Le masquage automatique peut laisser des identifiants, des noms et des données personnelles en texte libre.
- Pour rechercher sur le Web, saisissez séparément une requête publique sans donnée interne. Après confirmation, les termes sont envoyés à Microsoft Learn et Wikipédia. L’ouverture d’une recherche dans le navigateur est une action distincte. Un résultat public ne prouve pas qu’une solution a fonctionné sur votre installation.

## Préparer un MasterPack avec les modèles

1. Sur le poste de préparation, allez dans **Réglages › Assistant › Choisir ou gérer les modèles**. Vous pouvez garder le modèle fourni ou installer les autres modèles souhaités.
2. En cas de coupure, relancez le téléchargement. Les téléchargements des modèles de conversation depuis Hugging Face utilisent des plages de 256 Mio, avec trois reprises automatiques par plage pour les erreurs temporaires. Le démarrage et le suivi restent accessibles pendant une attente GLPI. Le programme relit les paramètres du réseau à chaque tentative manuelle. En cas de blocage réseau, utilisez les boutons **Navigateur** sur un poste connecté. Sélectionnez ensuite **Importer un GGUF ou un ZIP**. Les variantes IQ2 et IQ3 utilisent chacune un fichier. Pour GSQ, sélectionnez en même temps les poids et la table n-gram. Les empreintes doivent correspondre au catalogue.
3. Choisissez le modèle à utiliser puis cliquez sur **Créer un MasterPack** en haut de **Réglages › Assistant**. Choisissez un dossier parent, de préférence sur un disque local NTFS ou exFAT. Prévoyez la place de l’application décompressée et de tous les modèles. Attendez la confirmation avant de retirer le disque.
4. Copiez le dossier créé en entier sur chacun des postes autorisés. Gardez ensemble `GLPI-Pilot.exe`, `wad` et `models`. Les fichiers conservent leurs chemins relatifs. Au premier lancement, vérifiez la sélection et la mémoire disponible. Une préférence locale existante reste prioritaire.

Le MasterPack rassemble les modèles de conversation complets et reconnus, y compris ceux installés dans le profil Windows par une ancienne version. Les nouvelles installations utilisent `models` à côté du programme quand le dossier est accessible en écriture. Une réception déjà commencée peut se terminer dans le profil. Pour diffuser l’ensemble, utilisez l’export dédié.

L’export vérifie les empreintes des fichiers de l’inventaire et des poids pendant la copie. Il crée un nouveau dossier et produit `models/SHA256SUMS.txt`. Il conserve uniquement l’identifiant du modèle choisi comme préférence initiale. Il laisse les comptes, historiques, tickets, documents, caches, sessions de navigateur et données KBZA sur le poste de préparation. Les téléchargements partiels ne sont pas inclus. Chaque destinataire prépare sa propre mémoire KBZA. Conservez les licences jointes et limitez la diffusion aux destinataires autorisés.

## Faire entrer l’historique dans la recherche

Dans **Données › Tous les tickets GLPI**, commencez par **Indexer et rechercher les titres** puis **Indexer tous les titres**. Ce passage lit les pages de la liste complète autorisée, tous statuts hors corbeille, y compris les tickets résolus et clos. À raison de 1 000 tickets par page, 181 326 tickets occupent 182 pages, dont 326 lignes sur la dernière. Le total est fourni par GLPI et peut évoluer. Il enregistre les titres et leurs métadonnées. L’indicateur de progression permet de distinguer les pages acquises, les titres et les vecteurs BGE. Si le passage est interrompu, utilisez la reprise du même périmètre.

Pour les descriptions et les solutions, utilisez **Préparer la collecte pour Relais** et vérifiez que le périmètre choisi est l’historique complet. Pour une première collecte longue, examinez le mode **Grand volume** et le budget de temps avant de confirmer. Laissez se terminer l’indexation des titres avant de lancer une autre collecte. La lecture des fiches s’effectue par lots et peut nécessiter plusieurs passages. Un titre indexé ne suffit pas pour confirmer une solution.

**Actualiser tout l’historique** charge le tableau d’analyse. L’actualisation de la recherche affichée, qui peut ne contenir que les tickets actifs, reste indépendante.

## Recherche et mémoire du chat

Pour un incident technique en direct, sans filtre de statut imposé, l’assistant privilégie les tickets résolus et clos, puis recherche tous les statuts. Il peut demander les actifs séparément si les premiers résultats sont tronqués. Un filtre explicite reste prioritaire. Le nombre de tickets du tableau de bord ne limite pas ces recherches.

Le chat rapproche les produits, symptômes et codes d’erreur. Il classe les titres et lit les fiches pertinentes dans les limites de la demande et des droits. La lecture couvre la description, les suivis, les tâches et les solutions accessibles. Les listes et les fiches incomplètes peuvent orienter la suite. Un titre, une clôture administrative ou un nombre de résultats ne prouve aucune résolution. Le bilan de la réponse distingue les statuts effectivement lus, les fiches contenant une solution et les solutions citées. Un même ticket peut apparaître dans plusieurs recherches.

Dans **Assistant › Modèle, réflexion et mémoire**, activez le rappel KBZA, la conservation et l’apprentissage pour enrichir les deux sources locales suivantes.

- L’index du chat enregistre sur le poste les titres et le contenu consulté pour ce compte et ce périmètre GLPI. Il exclut les événements identifiés comme privés. Il se remplit à mesure des questions. La recherche en texte intégral peut ainsi retrouver un terme absent du titre. En direct, la réutilisation exige une nouvelle vérification des droits, de la version et de la couverture de la fiche. Si la date de modification n’est pas fiable à la seconde ou si la fiche a changé, une nouvelle lecture est nécessaire.
- KBZA conserve l’échange et peut relier une solution publique citée à son passage d’origine. Lors d’une question similaire, un rappel pertinent et revérifié peut suffire sans relancer une recherche générale. Les suggestions du modèle restent des propositions. Une correction ou un refus empêche la reprise automatique de la piste concernée.

Si la première piste échoue, indiquez **« Pas résolu »** dans la même conversation. L’assistant reprend le problème initial et cherche d’autres fiches en écartant les pistes déjà proposées. Pour forcer une recherche à jour, demandez explicitement une actualisation. Pour charger tout l’historique, utilisez la collecte dédiée décrite plus haut.

Désactiver l’apprentissage arrête les nouveaux ajouts automatiques à cet index. **Effacer l’index du chat** supprime, après confirmation en direct, les entrées du périmètre courant sur le poste. Les souvenirs KBZA, conversations, sauvegardes et collectes de bibliothèque ont leur propre gestion. Le MasterPack n’emporte aucune de ces données.

## Assistant

- « Chercher une autre piste » reprend le problème en cours. « Créer une demande » ouvre un brouillon modifiable avant aperçu et confirmation.
- La conversation occupe la largeur disponible, y compris sur un écran ultralarge. L’historique se place au-dessus du chat dans une fenêtre étroite.
- Le premier calcul de Qwen4 peut disposer de plus de temps dans la limite du mode choisi. La recherche directe dans GLPI reste disponible si OpenCode ne fournit aucun passage vérifié.
- Les fiches générales sont sélectionnées selon le sujet de la question. Une mention du VPN dans une procédure sur le proxy ne suffit pas pour proposer les réglages du proxy. Le bilan distingue les solutions issues de GLPI des fiches intégrées.
- KBZA 2.36.14 améliore le filtrage des données sensibles, la gestion SQLite, les lots de vecteurs, le contrôle du reclassement, la déduplication et la lecture des extraits. Si sa préparation se termine pendant la réponse, la conservation exige toujours le même espace et la même session.

## Vérification manuelle

Sur un autre poste, ouvrez la copie hors connexion et vérifiez les modèles détectés, la recherche locale, l’absence des conversations du poste d’origine et la largeur du chat. Reconnectez-vous à GLPI pour vérifier séparément la recherche en direct. Les mesures de qualité des variantes Qwen4 et la qualification Windows de cet assemblage restent à faire.
