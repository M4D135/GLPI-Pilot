# GLPI-AIPilot 5.8.0 — version candidate

**État au 9 décembre 2026 : candidat non publié, qualification native incomplète.** La dernière qualification privée des deux packs Windows a échoué ; deux correctifs sont préparés pour le candidat suivant. Ces notes décrivent les fonctions présentes dans le candidat ; elles ne signifient pas qu’un nouvel exécutable a déjà remplacé celui installé sur votre poste.

Les derniers packs testés sont issus de `22ede4261822513b9a16ff70dc913fe04f31260c`. La [qualification privée 48301136929](https://github.com/M4D135/kbza/actions/runs/48301136929) réussit les **9 étapes autonomes**, dont les **4 cas d’intégration KBZA**, mais les deux parcours du vrai EXE échouent sur une recherche : PROD après redémarrage, avec 33 assertions réussies et un appel interrompu vers 20,165 secondes ; PROD-LIGHT à la première recherche, avec 15 assertions réussies et un appel interrompu vers 20,220 secondes. Aucun parcours n’atteint la démonstration ; aucun reçu de livraison ni ZIP qualifié n’est produit.

Le prochain candidat prépare la priorité des opérations KBZA au premier plan sur l’index normal et les documents, ainsi que la pause du décor animé d’Accueil pendant une opération. Cette pause visuelle passe 9 contrôles dans un navigateur réel avec un scénario synthétique, sans mesure de gain CPU Windows. La pause du profil normal pendant la simulation, déjà présente dans `22ede42`, reste elle aussi à mesurer dans le parcours natif. Le [rapport de préparation native](benchmarks/2026-12-09-kbza-preparation-diagnostic.md) conserve les preuves et les échecs historiques, notamment ceux de `d07de17bf6efefff507a16b94248641facbdd4b6` sur le budget d’interface de 420 secondes.

Cette version réunit dans l’Assistant les contextes des deux chats, la recherche des titres de tout le périmètre GLPI choisi, les documents, les conversations conservées et la mémoire KBZA. Les réponses montrent les composants réellement utilisés et les sources qui permettent de vérifier leur contenu.

## Remplacer manuellement une installation 5.6.1 ou 5.7

Cette procédure s’appliquera **lorsqu’un pack complet qualifié vous aura été remis**. Les lecteurs de mise à jour 5.6.1 et 5.7 limitent le ZIP à 768 Mio et son contenu décompressé à 2 Gio ; ils ne peuvent pas recevoir le pack complet prévu. Le détail des limites et des tailles est dans [l’audit de distribution](RELEASE-5.8-PUBLICATION-AUDIT.md).

**Sous le même compte Windows, un nouveau dossier d’application réutilise le profil `%LOCALAPPDATA%\GLPI-Pilot`.** Son identité ne dépend pas du chemin de l’exécutable : ce déplacement ne crée donc pas un profil d’essai isolé. Les sessions GLPI restent séparées par navigateur et adresse d’installation ; leurs droits doivent toujours être valides.

1. **Fermer GLPI-AIPilot et ses fenêtres GLPI.** Conserver l’ancien dossier du programme intact. Avant tout lancement de la 5.8, faire une copie privée de tout `%LOCALAPPDATA%\GLPI-Pilot` et du dossier local de bibliothèque si vous l’avez placé ailleurs. La sauvegarde automatique de démarrage ne couvre que certaines préférences, pas toutes les bases, conversations et sessions.
2. **Vérifier le SHA-256 fourni, puis extraire entièrement le nouveau ZIP dans un dossier vide**, avec `GLPI-Pilot.exe` et son dossier `wad` côte à côte. Conserver ensemble les fichiers de ce nouveau pack. PROD fournit WebView2 ; PROD-LIGHT utilise le moteur déjà installé sur le poste, ou son composant fixe déjà installé pour GLPI-AIPilot.
3. **Conserver votre éventuelle configuration de déploiement personnalisée.** Copier uniquement votre ancien `wad\GLPI-Pilot.deployment.json` dans le nouveau `wad`. S’il est absent de l’ancien `wad` mais présent à côté de l’ancien EXE, copier cette version dans le nouveau `wad` : cet emplacement est prioritaire. Sans configuration personnalisée, garder celle du nouveau pack. Les réglages du profil existant sont conservés ; une configuration proposée peut être examinée avant son application.
4. **Lancer le nouvel EXE avec le même compte Windows.** Vérifier « Version installée : 5.8.0 », l’adresse GLPI, l’identité choisie, la bibliothèque et le modèle sélectionné. Corriger ensuite le raccourci pour viser ce nouvel EXE. Garder l’ancien dossier et la sauvegarde jusqu’à validation ; fermer une version avant d’ouvrir l’autre.

Voici les emplacements à conserver. Les chemins de la colonne de droite sont relatifs à `%LOCALAPPDATA%\GLPI-Pilot`, sauf indication contraire.

| Contenu | Emplacement |
| --- | --- |
| Réglages, identité et contextes des chats | `settings.json`, `operator-profile.json`, `assistant-chat-contexts.json` ; les autres préférences restent dans ce même profil. |
| Bibliothèque de tickets et index | Par défaut `Library\glpi-pilot-library.db` ; l’emplacement réellement choisi est enregistré dans `library.local.json`. Sauvegarder tout le dossier concerné, y compris les fichiers associés à la base. |
| Documents importés, passages et vecteurs | `Documents\documents.sqlite` et ses éventuels fichiers associés. |
| Souvenirs explicites ; conversations et apprentissage KBZA en 5.8 | `memoire.sqlite` ; dossier `kbza`. L’environnement d’exécution privé est préparé dans `kbza-runtime`. |
| Modèles téléchargés ou importés par l’Assistant | `Relais\models` ; choix actif dans `Relais\selected-model.txt`. |
| Sessions de navigation et interface | Dossiers `Browser` et `WebView2`. |

Les exports sont par défaut dans **Documents\GLPI-Pilot\Exports**, ou dans le dossier choisi dans les réglages. Conserver aussi les fichiers de travail situés hors du profil. Des poids présents seulement dans l’ancien **dossier du programme** `wad\relais\models` ne sont pas retrouvés dans le nouveau : réimporter leur ZIP de modèle d’origine avec **Importer le pack LLM…**, puis **Vérifier / réparer**. Les poids déjà dans `Relais\models` restent accessibles au même compte.

KBZA prépare son propre environnement depuis le composant livré. **Ne copier aucune mémoire, aucun journal ou dossier personnel KBZA provenant d’un autre outil ou d’un autre compte.** Les échanges anciens qui n’avaient pas été enregistrés ne peuvent pas être recréés par cette installation.

**Retour arrière :** fermer la 5.8, conserver à part une copie du profil devenu courant, puis restaurer la sauvegarde prise avant son premier lancement, ainsi que la bibliothèque locale externe si elle a changé. Relancer l’EXE de l’ancien dossier. Le seul retour à l’ancien EXE ne rétablit pas les données partagées modifiées entre-temps ; une restauration locale n’annule pas non plus une action déjà effectuée dans GLPI ou une base d’équipe.

Chemins vérifiés dans [AppPaths](../src/GlpiPilot/Core/AppPaths.cs), [les emplacements des modèles](../src/GlpiPilot/Core/RelaisModelInventory.cs), [le raccordement KBZA](../src/GlpiPilot/Runtime/PilotApplication.RelaisKbza.cs) et [la configuration de déploiement](../src/GlpiPilot/Core/DeploymentConfiguration.Initializer.cs).

## Démarrer

1. Dans **Réglages › Assistant**, renseigner **Contexte principal et deux chats**, puis enregistrer.
2. Ouvrir une session GLPI avec les droits correspondant au travail à effectuer. Dans la collecte, préparer **Index de recherche du chatbot** avec le filtre souhaité.
3. Dans **Assistant › Documents**, importer les procédures et tableaux utiles, puis lancer leur préparation.
4. Vérifier dans l’Assistant les quatre composants **BGE**, **OpenCode**, **KBZA** et **Modèle local**. Un composant installé peut encore attendre une préparation ; l’état de chaque réponse indique son utilisation effective.
5. Poser une question, ouvrir les sources proposées et poursuivre le même fil. Les conversations conservées se retrouvent dans **Mes conversations**.

Le fonctionnement prévu sans modèle de chat conserve la recherche et la lecture des sources, avec restitution des passages disponibles. L’historique et la mémoire demandent en plus que KBZA termine sa préparation ; cette intégration dans le pack natif reste en qualification. OpenCode et l’analyse générée des documents nécessitent un modèle compatible.

## Contexte principal, préprompt et deux chats

**Réglages › Assistant › Contexte principal et deux chats** permet de définir :

- Un contexte commun : organisation, vocabulaire, rôle général du chatbot.
- Un nom, un contexte complémentaire et des règles pour le **chat administrateur / technicien**.
- Un nom, un contexte complémentaire et des règles pour le **chat utilisateurs**.

Le profil actif choisit le chat autorisé. Les règles sont relues côté application pour chaque nouvelle question. Leur enregistrement ouvre un nouveau contexte de conversation ; une question déjà en cours conserve les règles avec lesquelles elle a démarré.

Exemple de règles techniques : « Distingue la proposition initiale, les essais, leur résultat et la résolution confirmée. Cherche les cas comparables, lis leur détail et cite les passages utiles. En cas de contradiction, présente les dates et demande la vérification manquante. »

Exemple de règles utilisateurs : « Explique avec des mots simples. Donne une étape à la fois et précise quand contacter le service informatique. Ne présente pas une solution ancienne comme un résultat confirmé sur le poste actuel. »

Le contexte commun est transmis aux deux chats : les informations internes réservées aux techniciens doivent être placées dans leur contexte spécifique. Le chat utilisateurs conserve les droits de sa session et ne reçoit pas le contexte technique, l’index technique des tickets ou les documents privés de l’assistant.

## Chercher dans tous les titres GLPI, y compris les tickets clos

Le nouvel **Index de recherche du chatbot** conserve les titres, identifiants et colonnes du tableau GLPI. Il permet de parcourir un périmètre de 180 000 tickets sans télécharger automatiquement l’intérieur de chaque fiche. Ce nombre représente le volume visé et testé par les scénarios de pagination ; il ne signifie pas qu’un parc réel a déjà été synchronisé.

Dans cet index, **Tous, y compris résolus et clos** est le choix initial. Les filtres disponibles sont :

| Filtre | Utilisation |
| --- | --- |
| Statut | Tous ; actifs ; résolus et clos ; ou un statut précis. |
| Titre | Texte que le titre doit contenir. |
| Dates | Date de création minimale et maximale. |
| Priorité | Toutes ou une priorité précise. |
| Technicien, groupe attribué, entité, catégorie | Libellés reconnus dans la session GLPI. |

Les critères se cumulent et sont appliqués dans GLPI. Les droits, le profil et les entités de la session continuent de limiter le résultat. Les tickets de la corbeille sont exclus.

Cliquer sur **Indexer les titres**. La progression affiche les titres et pages enregistrés, le total annoncé par GLPI et la préparation BGE. **Mettre en pause** conserve les pages terminées ; **Reprendre l’index** vérifie le point de reprise avant de continuer. Il n’y a pas d’arrêt silencieux à 180 000 titres : un arrêt, une variation du périmètre ou une limite atteinte laisse un état partiel explicite.

L’application lit une page à la fois, avec un délai configurable. Une question donne la priorité au chatbot et met le travail de fond en pause. L’application doit rester ouverte pour poursuivre l’indexation.

**Tableau entièrement indexé** signifie que toutes les pages du filtre ont été parcourues et vérifiées. Les détails des fiches restent consultés au cas par cas. Un titre repéré est une piste : le chatbot doit ouvrir le contenu utile et vérifier les accès avant d’en faire une source de réponse. La collecte des fiches détaillées reste disponible pour les contenus à conserver hors connexion.

## Documents : PDF, DOCX, Markdown, texte et Excel

Dans **Assistant › Documents** ou **Réglages › Assistant › Documents**, choisir **Importer des documents…**. Les formats pris en charge sont PDF, DOCX, MD/Markdown, TXT et XLSX.

Le texte original est découpé en passages avec leurs repères : page PDF, paragraphe, lignes de texte ou feuille et cellules Excel. Le modèle local peut analyser ces passages et relever les informations utiles. **BGE** calcule les vecteurs des passages originaux pour retrouver une information formulée autrement dans la question.

Les états de l’analyse et de BGE sont séparés. Un document importé reste consultable et recherchable par les mots avant la fin de sa préparation. La synthèse produite par le modèle est identifiable comme telle ; une citation renvoie au passage original.

Activer **Chercher dans les documents** et **Utiliser** pour les fichiers concernés. Les documents peuvent servir seuls, sans ticket conservé. Retirer un document supprime sa copie locale, ses passages, ses analyses et ses vecteurs ; le fichier d’origine reste à son emplacement.

Les PDF constitués d’images nécessitent une reconnaissance de texte préalable. Les classeurs sont lus à partir des valeurs enregistrées : les formules ne sont pas recalculées. Les limites d’import et les formats sont détaillés dans [Documents dans l’assistant](Documents-assistant.md).

## BGE, OpenCode et KBZA dans la conversation

| Composant | Rôle visible |
| --- | --- |
| **BGE** | Recherche par le sens dans les sources préparées : titres, passages documentaires et échanges accessibles. La recherche par les mots reste disponible. |
| **OpenCode** | Avec le modèle local, organise les recherches et lectures autorisées : repérer des candidats, lire les détails, comparer ou demander une précision. Il peut intervenir dans tous les modes de profondeur. |
| **KBZA** | Conserve et retrouve les conversations, gère le rappel, les observations apprises, leur consolidation, les corrections et l’oubli. |
| **Modèle local** | Comprend les demandes et participe à la recherche ou à la rédaction suivant ses capacités et les sources admises. |

Le bandeau du chat technique décrit ce qui est prêt sur le poste. Dans les deux chats, le bilan de chaque réponse distingue **Utilisé**, **Non sollicité**, **Repli** ou **Interrompu**. Installer OpenCode ou BGE ne suffit pas à justifier un badge d’utilisation sur une réponse qui ne les a pas sollicités.

Les deux chats disposent de leur propre parcours OpenCode lorsque le modèle local est disponible. Le chat technique peut rechercher dans les tickets autorisés, les documents et ses conversations. Le chat Utilisateur dispose de cinq outils : chercher une aide publiée, la relire, rappeler ses souvenirs, chercher ses conversations et relire un échange. L’aide regroupe la FAQ publiée du portail, les solutions publiques corroborées dans GLPI et les fiches intégrées activées. Un repère d’aide **A1** désigne un passage effectivement lu ; une conversation conserve son repère **C1**.

La liste des outils est fixée par le profil côté application. Un appel technique fabriqué dans le chat Utilisateur est refusé, et un changement de profil renouvelle les outils du composant. Les passages sont revérifiés avant la réponse. Les demandes de création de ticket conservent leur parcours de brouillon à relire dans l’application.

Une réponse factuelle doit rester appuyée sur les passages vérifiés. Une valeur, une procédure ou un résultat ajouté sans preuve conduit au retour aux extraits exacts ou à une demande de précision. Une ancienne proposition de l’assistant garde sa date et son attribution ; elle ne devient pas une résolution confirmée.

## Retrouver et continuer une conversation

**Mes conversations** permet de rechercher dans les échanges, d’ouvrir un fil, de le renommer, de le continuer ou de le supprimer. Une recherche combine les mots et le sens lorsque BGE est disponible ; le résultat indique le mode et le périmètre effectivement utilisés.

Exemples de demandes : « Retrouve ce qu’on s’était dit lundi sur le copieur » ou « Tu te souviens de ce qu’on avait décidé pour Boréal ? ».

Un résultat ouvre directement la fenêtre autour du message retrouvé. Une citation de conversation, telle que **C1**, conduit au même message, avec sa date et un éventuel avis de correction. Les boutons **Charger les messages précédents** et **Charger la suite de cette conversation** permettent de parcourir le reste du fil. Continuer conserve son identifiant ; le serveur reconstitue les derniers échanges autorisés pour la nouvelle question.

Les messages sont attribués à **Vous** ou **Assistant**. Continuer reprend le fil avec son contexte récent ; cela ne crée pas une branche au message affiché. Les échanges plus anciens peuvent être retrouvés par la recherche, sans charger tout le journal dans chaque demande au modèle. Seuls les échanges effectivement enregistrés dans l’outil sont disponibles : cette version ne recrée pas un historique qui n’avait pas été conservé.

Un message lié à une source devenue inaccessible reste masqué. Ouvrir l’historique ne restaure aucune ancienne commande, instruction système ou confirmation de modification GLPI.

## Historique, rappel et apprentissage : trois choix distincts

Dans **Modèle, réflexion et mémoire**, trois réglages permettent de choisir le comportement souhaité :

| Réglage | Effet |
| --- | --- |
| **Conserver mes conversations pour les retrouver et les continuer** | Enregistre les nouveaux échanges dans le journal du périmètre courant. |
| **Utiliser la mémoire dans cette conversation** | Autorise le rappel des éléments encore accessibles et valides. |
| **Apprendre de mes conversations** | Permet d’extraire de nouvelles observations des échanges conservés. |

Il est possible de conserver les échanges sans en apprendre de nouveaux éléments. Désactiver la conservation empêche l’enregistrement et l’apprentissage des nouveaux échanges. Cet apprentissage enrichit la mémoire consultable ; il ne réentraîne pas les poids du modèle.

Une proposition, un essai, un échec ou un résultat inconnu conserve cette qualification. Une correction et un oubli doivent se répercuter dans les recherches et les éléments dérivés. La mémoire reste propre à l’identité, au chat, à l’installation et au périmètre autorisé.

La suppression d’un fil efface aussi les éléments appris qui en dépendent lorsque cela est possible. Une consolidation liée à plusieurs échanges peut bloquer cette suppression ciblée. L’interface explique alors le blocage et propose une action distincte : **examiner l’effacement de tout cet espace**. Cette action présente son étendue et exige une nouvelle confirmation ; elle n’est jamais déclenchée automatiquement par la suppression refusée d’un seul fil. Après effacement confirmé de l’espace actif, la réponse en cours est annulée et la prochaine question utilise un nouvel identifiant.

## Trois modèles de chat, dont Qwen4

Le catalogue principal comporte trois choix. Les tailles ci-dessous correspondent aux poids à télécharger, en Go décimaux ; elles ne donnent pas la mémoire vive nécessaire ni la taille du ZIP de l’application.

| Modèle | Poids | Positionnement du candidat |
| --- | ---: | --- |
| **Qwen3.5-2B · Q4_K_M** | 1,28 Go | Petit modèle ; les réponses techniques privilégient les extraits vérifiés. |
| **Qwen3.5-9B · Q4_K_M** | 5,68 Go | Modèle plus ample, à choisir selon la mémoire disponible. |
| **Qwen4-35B-A3B · Q2_K** | 27,86 Go, en trois parties | Intégré au catalogue et au moteur avec son format natif de réflexion ; exécution et performances Windows à qualifier. |

**Qwen4 n’a pas été exécuté dans la qualification de ce candidat.** Aucune mesure de vitesse ou garantie de confort Windows n’est attribuée à ce modèle. Les essais synthétiques du 2B sur Linux et du 9B sur Linux puis Windows ne valent pas qualification de votre poste ou de vos données GLPI. Le contrôle des sources et le retour aux extraits restent actifs pour les trois modèles.

Dans **Modèle, réflexion et mémoire**, choisir la réflexion automatique, désactivée, légère, approfondie ou maximale. La température peut rester sur le défaut du modèle ou être réglée entre 0 et 2. Ces choix s’appliquent à la prochaine question et à son parcours OpenCode. La profondeur des recherches reste un réglage distinct de la réflexion du modèle.

Pour le **9B**, le défaut mesuré est la réflexion désactivée, une température de **0,3**, un top-p de **0,9** et aucune pénalité de présence. Sur le source `a8195c64aa7c4693e2e7acde281448e3f2420639`, ce profil réussit les six questions synthétiques à froid puis à chaud, soit **12 passages sur 12**, contre 10 sur 12 pour le profil de comparaison. Le **2B** conserve les réponses par extraits vérifiés : ses résultats ne justifient pas de lui confier une rédaction technique libre. Les réglages Qwen4 restent provisoires et identifiés comme tels. Les conditions, temps mesurés et limites sont détaillés dans [les essais Windows](benchmarks/2026-12-09-models-windows.md) et [les essais du 2B](benchmarks/2026-12-09-generation-2b-linux.md).

Ces mesures historiques ne qualifient pas le nouveau parcours User de `22ede42`. Dans le [diagnostic à froid 48304420285](https://github.com/M4D135/GLPI-Pilot/actions/runs/48304420285), les deux questions avec le vrai 9B et OpenCode atteignent le plafond de 60 secondes après deux outils réussis ; les réponses passent en repli sur les extraits FAQ vérifiés, sans accès interdit observé. Le [diagnostic avec préchauffage 48308220292](https://github.com/M4D135/GLPI-Pilot/actions/runs/48308220292) termine en échec avant toute question : sa barrière d’observation expire à 187,52 secondes. Ce résultat reste non concluant sur le préchauffage du produit, dont les traces complètes n’ont pas été collectées. Ces essais utilisent une FAQ synthétique ; ils ne valident ni une réponse User par OpenCode dans le délai ni une session GLPI réelle. Leur détail figure dans le rapport de préparation native.

Les anciens modèles déjà installés restent conservés pour compatibilité. Choisir un nouveau modèle ne supprime pas leurs poids. BGE reste un composant de recherche séparé du catalogue des modèles de chat.

## Contenu du pack et état de qualification

Le pack complet préparé pour la qualification privée réunit BGE, OpenCode, le composant KBZA et son environnement Windows privé. **Les poids des modèles de chat ne sont pas inclus dans le ZIP.** Ils se téléchargent séparément depuis le catalogue.

Aucune base de tickets, conversation, mémoire personnelle, pièce documentaire, session GLPI ou donnée utilisateur n’est incorporée au pack. Les sources KBZA privées et leur composant restent dans le circuit privé ; leur redistribution publique n’est pas autorisée par ce candidat.

Les CI publiques [Chatbot 48301084175](https://github.com/M4D135/GLPI-Pilot/actions/runs/48301084175) et [Interface 48301084264](https://github.com/M4D135/GLPI-Pilot/actions/runs/48301084264) réussissent sur `22ede4261822513b9a16ff70dc913fe04f31260c`, dès leur première tentative. Elles comprennent les 76 contrôles de résolution et les 3 contrôles de pause du travail de fond. Ces résultats prolongent ceux de `93ba33c5458289b366237b6317e79ccaac0c88c7` et la qualification autonome antérieure de `62df4363` ; ils ne remplacent pas les deux parcours du vrai EXE, actuellement en échec de recherche.

La qualification Windows du pack complet exige les preuves de démarrage, d’isolation entre comptes, de mémoire et BGE réels, d’annulation et d’absence de dépendances extérieures. Le rapport de chaque pack doit rattacher ces preuves à son code source et aux empreintes des ZIP ; un contrôle absent ou non exécuté ne vaut pas réussite. Les nouveaux correctifs de priorité KBZA et de décor Accueil n’ont pas encore été qualifiés dans un pack Windows.

Pour le détail du protocole et des limites mesurées : [Qualification du chatbot](CHATBOT-QUALIFICATION.md), [Conversations enregistrées et reprise](Assistant-Conversations.md) et [Documents dans l’assistant](Documents-assistant.md).
