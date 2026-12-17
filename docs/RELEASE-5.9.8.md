# GLPI-Pilot 5.9.8 · Windows x64 · Évaluation privée

## Installation complète

Sur la [page de la version](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.8), enregistrez les deux parties du ZIP et `Assembler.cmd` dans le même dossier. Gardez les noms d’origine. Lancez le script sous Windows pour réunir les parties et vérifier le SHA-256. Vous pouvez aussi ouvrir le fichier `.001` avec 7-Zip, les deux parties côte à côte.

Extrayez tout dans un nouveau dossier local court et accessible en écriture, par exemple `D:\Pilot`. Lancez `GLPI-Pilot.exe`. Conservez l’ancienne installation pendant vos essais. La mise à jour automatique d’une édition allégée vers cette édition complète est désactivée.

Le pack comprend WebView2 fixe, Firefox pour Playwright, FFmpeg, le moteur .NET autonome, llama.cpp pour processeur, les bibliothèques CUDA de génération, OpenCode, le routeur, BGE-M3, le reclasseur et KBZA. Les pilotes matériels compatibles restent à installer sur chaque poste. CUDA se règle par poste. L’accès direct à GLPI dépend du réseau et de la session de la personne.

## Traitement des demandes

Le modèle de conversation passe par OpenCode. Pour chaque question, l’assistant vérifie que KBZA est prêt, que le rappel a abouti, que BGE a préparé la question et que le reclasseur est disponible. Un rappel réussi peut être vide. Sans passage à classer, aucun score n’est fabriqué.

Si la mémoire est exclue, notamment lors d’une recherche limitée aux documents, ou si un prérequis manque, les recherches et les extraits vérifiables restent accessibles sans rédaction par le modèle. Le détail de la réponse précise les étapes réellement effectuées. Les réglages de rappel, de conservation et d’apprentissage restent distincts.

## Piloter l’application et travailler sur une copie

- Dans **Assistant › Piloter**, décrivez la vue recherchée. Relisez la proposition puis confirmez pour ouvrir une page accessible à votre profil. Les opérations sur les tickets conservent leurs contrôles et leurs confirmations. Le modèle ne dispose ni d’un terminal ni du contrôle général de Windows.
- Dans **Assistant › Fichiers et Web**, ouvrez une copie locale ou collez du texte. Vous pouvez préparer un brouillon avec OpenCode, masquer des colonnes et produire un nouveau fichier. Les formats proposés comprennent XLSX, CSV, TSV, DOCX, PDF, Markdown et texte. Les conversions privilégient le contenu et peuvent perdre la présentation. Pour un classeur, seule la première feuille visible est lue.
- Vérifiez l’aperçu puis utilisez **Enregistrer une copie**. L’aperçu est limité à cinq lignes et vingt colonnes. Contrôlez le fichier entier avant de le transmettre. Le masquage automatique peut laisser des identifiants, des noms et des données personnelles en texte libre.
- Pour rechercher sur le Web, saisissez séparément une requête publique sans donnée interne. Après confirmation, les termes sont envoyés à Microsoft Learn et Wikipédia. L’ouverture d’une recherche dans le navigateur est une action distincte. Un résultat public ne prouve pas qu’une solution a fonctionné sur votre installation.

## Préparer un MasterPack avec les modèles

1. Sur le poste de préparation, allez dans **Réglages › Assistant › Choisir ou gérer les modèles**. Installez les modèles de conversation voulus. Ils sont absents du ZIP initial.
2. En cas de coupure, relancez le téléchargement. Les téléchargements des modèles de conversation depuis Hugging Face utilisent des plages de 256 Mio, avec trois reprises automatiques par plage pour les erreurs temporaires. Le démarrage et le suivi restent accessibles pendant une attente GLPI. Le programme relit les paramètres du réseau à chaque tentative manuelle. En cas de blocage réseau, utilisez les boutons **Navigateur** sur un poste connecté. Sélectionnez ensuite **Importer un GGUF ou un ZIP**. Les variantes IQ2 et IQ3 utilisent chacune un fichier. Pour GSQ, sélectionnez en même temps les poids et la table n-gram. Les empreintes doivent correspondre au catalogue.
3. Choisissez le modèle à utiliser puis **Créer un MasterPack**. Choisissez un dossier parent, de préférence sur un disque local NTFS ou exFAT. Prévoyez la place de l’application décompressée et de tous les modèles. Attendez la confirmation avant de retirer le disque.
4. Copiez le dossier créé en entier sur chacun des postes autorisés. Gardez ensemble `GLPI-Pilot.exe`, `wad` et `models`. Les fichiers conservent leurs chemins relatifs. Au premier lancement, vérifiez la sélection et la mémoire disponible. Une préférence locale existante reste prioritaire.

Le MasterPack rassemble les modèles de conversation complets et reconnus, y compris ceux installés dans le profil Windows par une ancienne version. Les nouvelles installations utilisent `models` à côté du programme quand le dossier est accessible en écriture. Une réception déjà commencée peut se terminer dans le profil. Pour diffuser l’ensemble, utilisez l’export dédié.

L’export vérifie les empreintes des fichiers de l’inventaire et des poids pendant la copie. Il crée un nouveau dossier et produit `models/SHA256SUMS.txt`. Il conserve uniquement l’identifiant du modèle choisi comme préférence initiale. Il laisse les comptes, historiques, tickets, documents, caches, sessions de navigateur et données KBZA sur le poste de préparation. Les téléchargements partiels ne sont pas inclus. Chaque destinataire prépare sa propre mémoire KBZA. Conservez les licences jointes et limitez la diffusion aux destinataires autorisés.

## Faire entrer l’historique dans la recherche

Dans **Données › Tous les tickets GLPI**, commencez par **Indexer et rechercher les titres** puis **Indexer tous les titres**. Ce passage lit les pages de la liste complète autorisée, tous statuts hors corbeille, y compris les tickets résolus et clos. À raison de 1 000 tickets par page, 181 326 tickets occupent 182 pages, dont 326 lignes sur la dernière. Le total est fourni par GLPI et peut évoluer. Il enregistre les titres et leurs métadonnées. L’indicateur de progression permet de distinguer les pages acquises, les titres et les vecteurs BGE. Si le passage est interrompu, utilisez la reprise du même périmètre.

Pour les descriptions et les solutions, utilisez **Préparer la collecte pour Relais** et vérifiez que le périmètre choisi est l’historique complet. Pour une première collecte longue, examinez le mode **Grand volume** et le budget de temps avant de confirmer. Laissez se terminer l’indexation des titres avant de lancer une autre collecte. La lecture des fiches s’effectue par lots et peut nécessiter plusieurs passages. Un titre indexé ne suffit pas pour confirmer une solution.

**Actualiser tout l’historique** charge le tableau d’analyse. L’actualisation de la recherche affichée, qui peut ne contenir que les tickets actifs, reste indépendante.

La recherche technique cible GLPI par mots ou par numéro. Pour retrouver une solution, elle rapproche le produit, le symptôme et les codes d’erreur. Parmi les précédents pertinents, elle privilégie les tickets résolus ou clos avec une solution vérifiée. Le statut seul ne prouve pas que le problème a été corrigé. Elle peut classer jusqu’à 1 000 titres par page native et compléter sa sélection avec l’index local des titres. Les lignes présentées par le chat restent limitées pour la lecture. Le nombre de résultats du serveur ne signifie pas que toutes les fiches ont été lues. L’assistant vérifie les passages retenus dans le contexte de la session en direct. Les restrictions du profil Utilisateur restent en vigueur.

## Assistant

- En direct, la recherche technique demande tous les statuts à GLPI, sauf filtre explicite. Pour une panne, si la première page de titres est pleine et qu’il existe une suite, une recherche ciblée peut aussi privilégier les résolus et les clos. Le bilan affiche le périmètre et les résultats de chaque filtre. Les nombres ne s’additionnent pas car un même ticket peut ressortir plusieurs fois. Les droits, les entités autorisées et les limites de lecture restent appliqués.
- « Chercher une autre piste » reprend le problème en cours. « Créer une demande » ouvre un brouillon modifiable avant aperçu et confirmation.
- La conversation occupe la largeur disponible, y compris sur un écran ultralarge. L’historique se place au-dessus du chat dans une fenêtre étroite.
- Le premier calcul de Qwen4 peut disposer de plus de temps dans la limite du mode choisi. La recherche directe dans GLPI reste disponible si OpenCode ne fournit aucun passage vérifié.
- Les fiches générales sont sélectionnées selon le sujet de la question. Une mention du VPN dans une procédure sur le proxy ne suffit pas pour proposer les réglages du proxy. Le bilan distingue les solutions issues de GLPI des fiches intégrées.
- KBZA 2.36.14 améliore le filtrage des données sensibles, la gestion SQLite, les lots de vecteurs, le contrôle du reclassement, la déduplication et la lecture des extraits. Si sa préparation se termine pendant la réponse, la conservation exige toujours le même espace et la même session.

## Vérification manuelle

Sur un autre poste, ouvrez la copie hors connexion et vérifiez les modèles détectés, la recherche locale, l’absence des conversations du poste d’origine et la largeur du chat. Reconnectez-vous à GLPI pour vérifier séparément la recherche en direct. Les mesures de qualité des variantes Qwen4 et la qualification Windows de cet assemblage restent à faire.
