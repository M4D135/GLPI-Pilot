# Historique des versions

Ce fichier regroupe les notes de version qui figuraient auparavant dans le [README](../README.md), de la plus récente à la plus ancienne. Le texte est inchangé ; seuls les liens ont été adaptés à ce dossier. Le détail de chaque version se trouve dans le fichier `RELEASE-<version>.md` correspondant de ce dossier. Les versions 1.x sont décrites dans [Historique 1.x](Historique-1.x.md).

## 5.7.0 · BGE, OpenCode et documents dans l’assistant

BGE-M3, OpenCode et le modèle local ont chacun un rôle visible dans la conversation et les réglages. Le bilan d’une réponse indique les composants effectivement utilisés, les replis et les interruptions. OpenCode activé peut orchestrer les demandes compatibles avec le modèle en Rapide, Équilibré et Approfondi, en direct et sur la bibliothèque, dans des budgets bornés. L’avancement de BGE distingue les sources prêtes, la préparation, la pause et les indisponibilités. [Notes 5.7.0](RELEASE-5.7.0.md).

Une bibliothèque documentaire locale accepte DOCX, PDF, MD, TXT et XLSX. Le modèle analyse les passages par lots avec extraits vérifiés, puis BGE les indexe. La conversation recherche et cite ces documents avec leurs emplacements, y compris sans tickets GLPI ; OpenCode peut les chercher et les lire. L’import, la progression, l’arrêt, la reprise, l’exclusion et le retrait sont intégrés aux réglages et à la conversation. [Guide des documents](Documents-assistant.md).

## 5.6.2 · Recherche filtrée au démarrage

La collecte automatique à l’ouverture conserve le périmètre de la recherche GLPI configurée. Elle pouvait auparavant appeler l’actualisation de tout l’historique et parcourir des centaines de pages dès le démarrage. Les contrôles couvrent les arguments transmis, le parcours de l’interface et la différence entre recherche filtrée et historique sur un portail synthétique. [Notes 5.6.2](RELEASE-5.6.2.md).

## 5.6.1 · Modèles locaux et actualisation GLPI

Les réglages ne rétablissent plus un ancien téléchargement après sa fin ou son échec. Chaque modèle installé conserve un bouton **Vérifier / réparer**, y compris le modèle utilisé. La présence d’un fichier de la bonne taille ne suffit plus : son en-tête GGUF est contrôlé, les fichiers incorrects sont signalés, et une réparation remplace les poids seulement après vérification SHA-256 complète en conservant l’ancienne copie. Les refus HTTP, le proxy, le DNS et les certificats sont distingués dans le message et le journal. **Actualiser** attend que la liste GLPI soit stabilisée avant de contrôler la pagination ; un réordonnancement des mêmes tickets est accepté, tandis qu’un vrai changement de périmètre ou des tickets manquants restent refusés. [Notes 5.6.1](RELEASE-5.6.1.md).

## 5.6.0 · Mémoire de l’assistant et assistant approfondi

L’assistant retient, sur confirmation explicite, des consignes, corrections, mots de vocabulaire et retours sur les solutions dans un magasin SQLite séparé chiffré par le compte Windows, avec filtre de secrets, espaces isolés par profil et installation, écran **Réglages › Assistant › Mémoire** et oubli vérifié. Un composant facultatif épinglé (OpenCode 2.4.2, installé à la demande et désactivé par défaut) ajoute un **assistant approfondi** en mode Approfondi : il s’appuie sur le serveur `llama-server` de llama.cpp b12921 et cinq outils prêtés par l’application via un tube privé, sous gardes sur les numéros de tickets et les états inventés, avec arrêt complet et repli sur le parcours habituel. [Notes 5.6.0](RELEASE-5.6.0.md).

## 5.5.0 · Un assistant qui répond

Une question écrite comme elle vient reçoit une réponse rédigée à partir des tickets résolus : le modèle local la comprend, l’application cherche par les mots et par le sens, le modèle écrit et chaque renvoi montre le passage de sa source. Une suite reste sur le même problème, « ça n’a pas suffi » écarte ce qui a déjà été proposé, 213 fiches générales complètent les tickets et l’assistant dit quand aucun ticket n’en parle. Qwen3.5-4B devient le modèle conseillé en dessous de 24 Go de mémoire. Le banc d’essai sait interroger la bibliothèque locale, sans appeler GLPI. [Notes 5.5.0](RELEASE-5.5.0.md).

## 5.4.1 · Un assistant qui converse

L’assistant répond à la politesse sans chercher, explique sa réponse précédente à partir de la conversation et ne montre plus de ticket sans rapport avec la question. Un conseil général du modèle local se demande d’un clic et reste signalé comme tel. **Réglages › Assistant** indique la génération Qwen de chaque modèle et ajoute Ternary-Bonsai-2.5-27B, un Qwen 3.8 pour un poste de 16 Go, à titre d’essai et trop lent pour converser. [Notes 5.4.1](RELEASE-5.4.1.md).

## 5.4.0 · Un assistant qui cherche

**Assistant** devient un espace du menu principal : une conversation en fil, qui se poursuit d’une question à l’autre, s’arrête d’un bouton et cite ses sources sous la réponse, avec le passage surligné. Le modèle, la source, le raisonnement et le banc d’essai se règlent dans **Réglages › Assistant**. Hors connexion, la recherche lit les tickets entiers, ne cite plus une clôture qui n’explique rien, demande de préciser une question qui recouvre plusieurs sujets et dit quand aucune solution n’est documentée. [Notes 5.4.0](RELEASE-5.4.0.md).

## 5.3.0 · Un modèle local qui reste chargé

Le modèle local reste en mémoire entre deux questions, et la partie constante des demandes, écrite par l’application, n’est lue qu’une fois : sur un runner Windows avec le 2B, le plan d’une nouvelle question passe de 7,6 s à 1,5 s. Le modèle est libéré après cinq minutes sans question, au verrouillage de la session Windows et au choix d’un autre modèle. **Interrompre** rend la main tout de suite et garde le modèle chargé. Le banc d’essai compare l’ancien et le nouveau moteur sur les mêmes questions. [Notes 5.3.0](RELEASE-5.3.0.md).

## 5.0.0 · Un agent pour interroger et piloter GLPI

Ouvrir **Agent GLPI** pour poser une question, appliquer des filtres dans la session native, lire les fiches et demander une intervention. Les étapes, les sources et les aperçus des modifications sont visibles dans la conversation. Le réglage de raisonnement et le choix du modèle se font dans le logiciel. L’application fonctionne aussi sans modèle de langue. Le pack rapide s’importe depuis le bouton **Importer le pack LLM…**. [Guide de la v5](RELEASE-5.0.0.md) · [Pack LLM facultatif](https://github.com/M4D135/GLPI-Pilot/releases/latest/download/GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip)

## 4.1.0 · Historique dans la recherche et assistant local

Dans **Données**, **Actualiser tout l’historique** ajoute tous les statuts à la recherche classique et au cache. **Exporter la recherche affichée** garde les filtres choisis dans GLPI. Le réglage **Grand volume** convient à une première collecte maître de plusieurs centaines de milliers de tickets. **Assistant Relais** exploite les solutions déjà enregistrées avec un modèle local facultatif. [Prise en main de la version d’essai](RELEASE-4.1.0.md).

## 4.0.20 · Collecter l’historique complet pour Relais

Dans **Données → Préparer la collecte pour Relais**, la prévisualisation efface les filtres de la session GLPI, sélectionne tous les statuts et affiche le nombre de tickets avant et après. Le journal indique si un plafond empêche de couvrir toute la liste. [Notes de version et procédure de collecte](RELEASE-4.0.20.md).

## 4.0.19 · Lecture des onglets vides

La version 4.0.19 corrige la lecture des onglets paginés vides de GLPI 9.5. Une fiche dont tous les autres onglets sont complets peut désormais passer la vérification finale. [Notes 4.0.19 et procédure de vérification](RELEASE-4.0.19.md).

## 4.0.18 : un fichier pour Relais

La version 4.0.18 ajoute **Bibliothèque → Exporter pour Relais**. Un seul fichier `.relais` regroupe les contenus admissibles déjà collectés, leurs références et un bilan des exclusions. Choisir ce fichier directement dans Relais 0.6.3 ; aucun script ni copie manuelle de SQLite n’est nécessaire. Les dates, confirmations et contenus existants restent conservés. Voir [les notes et le parcours](RELEASE-4.0.18.md).

## 4.0.17 : contrôler la collecte avant l’import de connaissances

Le précontrôle vérifie les dates de modification avant la lecture massive des fiches. Un index dont aucune date n’est interprétable arrête le passage avec une explication et un lien vers les réglages de bibliothèque ; une date ISO portant son décalage reste admise sans inventer de fuseau. Un index mêlant dates fiables et dates incertaines affiche un avertissement chiffré.

Un passage terminé n’est déclaré validé que si ses cibles, ses contenus et son périmètre final le sont effectivement. Les contenus non confirmés restent à reprendre même dans les anciens journaux qui annonçaient zéro reprise. Le bilan lit aussi les cinq critères du contrat SQL de connaissances : complétude, présence du contenu, confirmation, absence de confirmation en attente et absence de conflit. Les motifs restent visibles et aucune preuve n’est forcée. Voir les [notes et la procédure 4.0.17](RELEASE-4.0.17.md).

## 4.0.16 : consulter les contenus recueillis sans refaire la collecte

Le relevé restauré en cache ouvre désormais les descriptions, suivis et rubriques déjà conservés dans la bibliothèque locale, y compris les contenus partiels ou dont la date reste à confirmer. Les références gardent l’installation et l’interprétation du relevé d’origine lorsque le profil de prochaine collecte a changé. La consultation ne modifie ni les contenus, ni leurs dates, ni leurs preuves.

L’écran de collecte propose une vérification locale de la présence des contenus et leur lecture directe. Les totaux conservés, la complétude des rubriques et la fraîcheur GLPI sont séparés. Les commandes en ligne désactivées en cache sont expliquées ; une erreur de reprise est rendue visible près du parcours. Depuis une source GLPI active, un complément explicite peut se limiter aux fiches réellement sans contenu, en conservant ce choix après interruption. Aucune recollecte ni réinitialisation n’est nécessaire pour retrouver les fiches déjà enregistrées. Voir les [notes 4.0.16](RELEASE-4.0.16.md).

Les mises à jour live automatiques et les grosses collectes réutilisent les copies complètes et confirmées dont le repère correspond au relevé GLPI courant. La collecte globale ne relit plus un ticket au seul motif que sa copie dépasse sept jours. L’index reste comparé pour découvrir les modifications ; les détails inchangés et leur date de lecture sont conservés. Les relectures forcées restent explicites.

## 4.0.15 : pagination native et fin de collecte fiable

Avant la collecte ticket par ticket et le repli paginé, Pilot sélectionne l’option native de 1 000 tickets par page, ou la plus petite option supérieure proposée par GLPI. Une limite déjà supérieure est conservée ; si GLPI propose moins, la lecture utilise la meilleure limite vérifiable et le signale. Le réglage appliqué reste dans la session GLPI ; les filtres et le contexte sont contrôlés, et les fiches continuent d’être lues une par une.

La restauration des colonnes peut terminer une longue succession de retraits confirmés. Les collectes automatiques attendent la fin du cycle précédent et se suspendent tant qu’une restauration reste en attente. Un CSV vérifié garde sa validité lorsque l’avertissement concerne la vue GLPI ; réception, périmètre, couverture et restauration sont présentés séparément. Les formulaires propres suivent les nouveaux relevés, tandis que les modifications locales non enregistrées restent protégées. Voir les [notes 4.0.15](RELEASE-4.0.15.md).

## 4.0.14 : égalité native de l’identifiant dans la bibliothèque

La collecte des tickets sélectionnés reconnaît l’opérateur numérique que GLPI nomme `contains` tout en l’affichant « est » ou « is » pour l’identifiant. Elle utilise sa valeur native dans chaque critère et la conserve pour vérifier les formulaires de résultat, y compris les lots liés par OU. Une recherche textuelle « contient », un opérateur ambigu ou une modification de son sens restent refusés. La restauration du filtre précédent et la sélection bornée à 25 identifiants par requête sont conservées. Voir les [notes 4.0.14](RELEASE-4.0.14.md).

## 4.0.13 : adresse native de la fenêtre des colonnes

La préparation des colonnes reconnaît le paramètre natif `_in_modal=1` ajouté par GLPI à sa fenêtre de préférences. La 4.0.12 refusait cette adresse lors de sa sauvegarde avant restauration et interrompait la collecte avant tout ajout. L’adresse observée est désormais conservée telle quelle pour la restauration immédiate et la reprise après interruption. Les contrôles d’origine, de type Ticket et de paramètres restent stricts ; la relecture des préférences modernes utilise la même règle. Voir les [notes 4.0.13](RELEASE-4.0.13.md).

## 4.0.12 : colonnes utiles temporaires et ouverture des tickets

La collecte choisit par défaut **« Colonnes utiles à ma configuration »** : les champs opérationnels des vues et filtres, complétés par les champs explicitement utilisés dans la configuration. Les textes Description et Solution sont demandés lorsque la configuration les utilise. Le choix « Toutes les colonnes proposées par GLPI » reste disponible. L’ancien défaut local est migré une seule fois ; les recherches mémorisées et les choix explicitement importés ou restaurés restent conservés.

Avant toute modification, Pilot sauvegarde la vue personnelle et journalise ses propres ajouts. Il les retire après la collecte, y compris lors d’un échec ou d’une annulation. Une récupération inachevée reprend à la prochaine connexion, par les préférences natives, avant de charger la liste des tickets. Les préférences inconnues et les modifications faites ailleurs ne sont pas effacées. Le reçu indique si la vue a été restaurée ou si une intervention reste en attente. Le repli sans export natif lit les pages sans imposer un affichage intégral à GLPI.

L’ouverture d’une fiche reconnaît aussi la liste des tickets obtenue après une connexion à l’accueil GLPI, lorsque la collecte a vérifié la recherche et son contexte. La source du tableau est conservée avant le téléchargement natif, afin qu’une adresse de contrôleur d’export ne remplace pas celle de la recherche. Voir les [notes 4.0.12](RELEASE-4.0.12.md).

La collecte de la recherche active peut démarrer automatiquement à l’ouverture de Pilot lorsque la configuration est prête. L’option **« Collecter au démarrage »**, activée par défaut, se règle dans l’automatisation. Le dernier relevé reste disponible pendant la préparation et si la connexion échoue. Une seule tentative est effectuée par lancement, avec les filtres enregistrés, la progression et l’arrêt habituels.

Ouvrir Rechercher ou Tickets interrompt cette collecte automatique et laisse son nettoyage se terminer avant la consultation. Une fiche peut aussi ouvrir directement son onglet lorsque le navigateur était fermé, sans charger une liste lourde ni attendre une restauration de colonnes encore en suspens. Les colonnes explicitement utilisées dans les requêtes enregistrées, y compris celles des plugins, sont prises en compte par leur en-tête exact.

## 4.0.11 : toutes les colonnes et contrôles natifs revalidés

**Toutes les colonnes proposées par GLPI** devient le choix par défaut. L’ancien réglage courant « Colonnes de supervision » d’un profil local passe une fois à ce nouveau défaut ; les choix ultérieurs, les recherches mémorisées et les choix explicitement importés ou restaurés sont conservés. Les ajouts restent limités aux colonnes manquantes de la vue personnelle, dans le périmètre de la recherche filtrée.

La collecte garde les éléments DOM exacts reconnus par l’inspection native et les revalide avant d’agir. Une copie masquée ou un doublon dans un composant étranger ne détourne plus le contrôle retenu. Les véritables ambiguïtés actives restent bloquantes, avec un diagnostic précisant le contrôle et la phase. Au lancement d’une nouvelle tentative, seul l’ancien bandeau d’erreur de la carte de collecte est effacé ; les données précédentes et le journal restent disponibles. Voir les [notes 4.0.11](RELEASE-4.0.11.md) et leurs conditions de qualification.

## 4.0.10 : reprise de la collecte avec une ancienne table masquée

GLPI peut conserver une copie masquée du tableau pendant la préparation des colonnes. La fermeture des préférences suit maintenant la référence unique de la table active, relue par l’adaptateur natif, pour observer son renouvellement. Cela corrige un cas où l’ancien sélecteur retrouvait les deux copies et provoquait « Plusieurs éléments correspondent au contrôle natif des colonnes » malgré une seule table visible. Deux tables actives réellement ambiguës restent bloquantes. Voir les [notes 4.0.10](RELEASE-4.0.10.md).

## 4.0.9 : collecte ciblée et couverture du périmètre

Le menu de collecte prépare une sélection à partir du relevé GLPI déjà chargé. Une date de début d’historique, une date de fin, des numéros de ticket, le sujet, les groupes, les équipes configurées et les autres colonnes disponibles peuvent être combinés. L’aperçu indique le nombre de tickets retenus, les contenus complets disponibles et les fiches manquantes, modifiées, partielles ou à confirmer. La couverture est calculée sur cette sélection, avec la date et les limites du relevé de départ.

La collecte ciblée vérifie dans GLPI les seules références sélectionnées, par petits lots, avant et après les lectures. Elle évite ainsi les deux parcours de la liste globale. Les contenus complets et confirmés dont la version GLPI est inchangée sont réutilisés, même si leur lecture dépasse l’ancien délai de cache. Un changement de filtre nécessite un nouvel aperçu ; une pause ou un redémarrage conserve la liste exacte du passage. La programmation utilise le dernier périmètre ciblé enregistré. La collecte globale reste un choix explicite dans les options avancées.

Voir le [guide de collecte ciblée](Collecte-ciblee.md) et les [notes 4.0.9](RELEASE-4.0.9.md).

## 4.0.8 : collecte globale, journal durable et corpus SQL

La collecte globale attend l’activité réelle de l’index GLPI, y compris les critères et résultats chargés par AJAX. Les erreurs de session, de réseau, de réponse HTTP, de périmètre et d’absence de progression sont distinguées des erreurs de lecture de fiche. L’annulation reste disponible et la restauration du filtre ne masque pas l’échec initial.

Le journal de collecte est séparé des fiches à reprendre. Il affiche des événements datés pendant le passage et conserve en SQLite les erreurs survenues avant le premier ticket. Le journal général recense aussi la collecte globale. Une indisponibilité initiale du stockage garde une cause visible dans la session et le journal général.

Les contenus recueillis restent dans la bibliothèque existante. Douze vues SQL versionnées exposent leurs champs, sections, cellules, éléments, textes, limites et citations sur SQLite et PostgreSQL. Le [contrat pour une future intégration de chatbot](Bibliotheque-contrat-chatbot.md) fournit des requêtes et précise les états de confirmation, les versions, les droits et les limites des pièces jointes. Aucun service IA n’est connecté. Voir les [notes 4.0.8](RELEASE-4.0.8.md).

## 4.0.7 : activité native des colonnes et préparation des données

La préparation suit les requêtes natives GLPI et les changements de la vue personnelle. Une requête encore active reste en attente et peut être annulée ; les erreurs HTTP et réseau sont distinguées de l’absence de progression. Les contrôles remplacés sont relus sans attendre leurs anciens identifiants ni renvoyer un ajout.

Le formulaire des composants retrouve ses champs de fichier et d’empreinte, et le diagnostic reconnaît le pilote fourni avec le pack. L’ajout des lieux reste dans Données pour poursuivre la configuration GLPI. La collecte prend en charge la connexion ; le bouton séparé a été retiré de cet écran. Les nouveaux profils suivent le thème Windows par défaut. Voir les [notes 4.0.7](RELEASE-4.0.7.md).

## 4.0.6 : renouvellement des repères pendant la préparation des colonnes

Le chargement de la vue personnelle peut remplacer les contrôles et les identifiants HTML du tableau. La collecte revalide ces repères dans le même contexte GLPI avant de poursuivre. Une préparation devenue indisponible avant tout ajout permet de fermer la fenêtre native, puis de reprendre avec les colonnes relues et les mêmes critères de recherche.

Les situations ambiguës et les modifications de périmètre restent bloquantes. Voir les [notes 4.0.6](RELEASE-4.0.6.md).

## 4.0.5 : réception des exports après une réponse GLPI lente

Une commande native d’export peut démarrer depuis le choix du format, puis remplacer son menu. La collecte suit désormais la requête réellement émise et son téléchargement sans attendre l’ancien contrôle ni envoyer une seconde commande. Les réponses arrivant après les délais courts de navigation utilisent le délai d’export configuré, puis les contrôles habituels du fichier et du périmètre.

L’annulation d’une requête encore en attente isole l’onglet interrompu avant une nouvelle collecte. Le diagnostic distingue les étapes de sélection, de demande du fichier et de réception. Voir les [notes 4.0.5](RELEASE-4.0.5.md).

## 4.0.4 : reprise de la collecte après préparation des colonnes

La préparation des colonnes peut rencontrer des commandes que GLPI renouvelle pendant le chargement. La validation réobserve maintenant leur rôle dans la même vue personnelle au lieu de considérer leur identifiant HTML comme permanent. La valeur réellement sélectionnée est vérifiée avant l’ajout.

Lorsqu’une option devient indisponible avant une commande, la fenêtre est fermée puis la liste et ses critères sont relus. La collecte peut continuer sur les colonnes observées avec un avertissement explicite. Les vérifications de périmètre, d’identité et d’enregistrement restent appliquées. Voir les [notes 4.0.4](RELEASE-4.0.4.md).

## 4.0.3 : supervision adaptée aux colonnes et préparation de la vue GLPI

Les tableaux natifs masquent automatiquement les widgets sans données calculables, y compris les dispositions enregistrées par les anciennes versions. Les cartes sont conservées et reviennent quand les colonnes nécessaires sont présentes ; les valeurs calculées à zéro restent affichées. La personnalisation permet de voir les cartes indisponibles et de choisir explicitement leur affichage.

La collecte peut compléter les colonnes de la vue personnelle GLPI avant de récupérer le relevé : vue actuelle, colonnes de supervision ou toutes les colonnes proposées par GLPI. La préparation ajoute les colonnes manquantes par les commandes natives, puis vérifie à nouveau le périmètre et le tableau. Voir les [notes 4.0.3](RELEASE-4.0.3.md).

## 4.0.2 : indicateur vert après une lecture réussie

Le pictogramme de cache devient vert dès la première lecture complète réussie, y compris lorsque le ticket a été modifié peu avant ou que sa date de modification n’est pas exploitable. Le libellé « Cache récent · lecture réussie » décrit la copie obtenue ; l’infobulle conserve le diagnostic du repère de version et les dates.

Une modification détectée reste orange immédiatement. La réutilisation sans repère fiable reste limitée à cinq minutes ; une copie dont la version correspond au relevé conserve les règles existantes. Voir les [notes 4.0.2](RELEASE-4.0.2.md).

## 4.0.1 : supervision, tournées et cache des tickets

Reconnaissance des libellés courts des exports et récupération des correspondances dont seul le libellé connu a changé. Les choix personnalisés, les ambiguïtés et les règles de correction de valeurs restent respectés. Les dix plus anciens du périmètre ne dépendent plus de la présence d’une colonne Groupe. La note automatique « Équipes du relevé » sans contenu est retirée du tableau par défaut ; l’historique indique directement pourquoi une évolution ne peut pas encore être tracée. Voir les [corrections et vérifications de la 4.0.1](RELEASE-4.0.1.md).

La création d’une tournée depuis la recherche ouvre directement son planning avec les tickets concernés. Un second bouton distinct permet de préparer la tournée depuis la carte.

La lecture automatique d’une fiche n’est plus relancée par un événement de focus pendant l’affichage de son premier résultat réussi.

Un indicateur discret de cache accompagne les tickets dans la recherche et le détail. Il distingue absence de copie, copie récente, copie ancienne et version à vérifier. Le lecteur compare le repère de modification GLPI du relevé à celui de la copie locale pour réutiliser une version inchangée ; les dates connues restent visibles dans la fiche.

## 4.0.0 : interface, cartes et parcours tickets

Interface inspirée de Domenia v2, textes neutres sans slogans, thèmes clair/sombre et nuages des Réglages corrigés. La carte ouvre les rues détaillées par défaut et transmet les lieux choisis à une seule recherche centrale. Les descriptions, la sélection et le contexte sont conservés entre carte, recherche, fiche, planning et matériel. Navigation précédent/suivant dans les résultats, y compris entre les pages. Lecture GLPI après 500 ms, annulation des lectures inutiles, cache récent et indicateur K2000 discret. Les imports de configuration 3.15.1/4.0 sont pris en charge ; la simulation sur fichier reste distinguée des données de démonstration. Voir les [notes de version et limites de validation](RELEASE-4.0.0.md).

## 3.15.0 : recherche centrale et SSO — version historique qualifiée

La version historique 3.15.0 réunit recherche, carte, planning, tournées et matériel autour des mêmes tickets et filtres, ouvre les fiches en pleine page et automatise la préférence SSO reconnue. Elle a été qualifiée par le run 43861855164 (tentative 2, 15/15 jobs verts) et publiée par le run 43872397061 : `GLPI-Pilot_3.15.0_PROD-LIGHT_Windows-x64.zip`, 138 246 401 octets, SHA-256 `f074ecca1536c2fa7eaa5a228550bf97dd4d0ca26ca487fff0ba7e3f11fd1df5`. Voir le [périmètre et les vérifications](TECHNICIEN-RECHERCHE-2026-11-16.md).

## 3.14.7 : liens de documentation vérifiés

L’application est identique à la 3.14.5 et à la 3.14.6. Dans les documents du pack, les liens vers Domenia 2 visent désormais sa branche principale, et deux liens vers des commits effacés sont remplacés par un texte. Tous les liens relatifs et tous les liens GitHub de la documentation ont été vérifiés.

## 3.14.6 : rapport de vérification à jour dans le pack

L’application est identique à la 3.14.5. Le pack embarque désormais le rapport de vérification à jour (`wad/docs/Rapport-verification.txt`), qui s’arrêtait à la 3.10.2. Les liens vers des tags, commits et runs disparus des notes de version sont aussi corrigés. Seule la dernière version reste publiée dans les Releases.

## 3.14.5 : menu Réglages façon Domenia

**Réglages** reprend le menu de configuration de Domenia : un rail de dix sections à gauche (Apparence, Pilotage, Collecte, Tickets, Historique, Équipe et partage, Configuration à diffuser, Mises à jour et journal, Démonstration, À propos et aide), une seule section affichée à la fois, quatre tuiles d’état en tête et **Rechercher un réglage** (touche <kbd>/</kbd>). Les réglages de collecte, de lecture des tickets, d’historique et de configuration d’équipe s’affichent dans leur section au lieu d’un panneau. Une valeur saisie et non appliquée reste en place quand on change de section.

## 3.14.4 : carte des tickets à l’ouverture et fond de rues fiable

Dans **Interventions → Carte**, la carte des tickets s’ouvre directement dès qu’un relevé est chargé, avec le nombre de tickets sur chaque repère ; la carte des interventions prévues reste à un bouton. Le fond de rues se charge seul à l’ouverture, y compris sur un écran large et en vue très dézoomée, et une tuile manquante ne le retire plus. Une configuration complète qui change aussi de source applique son référentiel de sites au relevé importé déjà affiché. Voir les [notes de version 3.14.4](RELEASE-3.14.4.md).

## 3.14.3 : pilotage, disposition et actualisation

Actualiser GLPI conserve la page courante, y compris l’Accueil. Les widgets gardent leur taille et leur alignement après validation de la disposition ; les cartes par défaut sont rangées sur une grille régulière. Un filtre de widget devenu incalculable affiche son indisponibilité sans bloquer les autres cartes ni inventer un zéro. Voir les [notes 3.14.3](RELEASE-3.14.3.md).

## 3.14.2 : accès au Socle sans lien GitHub dans l’application

Les messages d’installation du runtime WebView2 du Socle orientent désormais vers l’administrateur ou le dossier de diffusion, y compris au démarrage et dans Réglages · Composants. Les contrôles d’intégrité et le choix du ZIP restent inchangés. La figure de mise à jour dans les sources du guide administrateur montre maintenant le dossier réseau et le ZIP local ; les documents Word/PDF de `DOC/` restent les instantanés 3.13.6. Voir les [notes 3.14.2](RELEASE-3.14.2.md).

## 3.14.1 : mises à jour sans GitHub

L’assistant de mise à jour ne contacte plus GitHub : un pack s’installe depuis le dossier réseau partagé ou depuis un ZIP local, avec les mêmes contrôles, la même sauvegarde et le même retour arrière. Une configuration complète exportée par une version antérieure reste importable. Voir les [notes 3.14.1](RELEASE-3.14.1.md).

## 3.14.0 : un seul pack publié, le runtime WebView2 dans le Socle

Seul le pack **PROD-LIGHT** est publié. Le runtime WebView2 fixe, identique pour Pesto, FILPRO, Domenia et GLPI Pilot, est publié une seule fois dans le [Socle Windows](https://github.com/M4D135/socle-windows/releases). Sur un poste sans WebView2 Evergreen, GLPI Pilot propose au démarrage de choisir ce ZIP ; il est vérifié par son empreinte et installé hors du dossier de l’application, donc conservé par les mises à jour. Un poste installé avec un ancien pack complet passe au pack allégé dès qu’Evergreen ou le runtime du Socle est présent. Voir les [notes 3.14.0](RELEASE-3.14.0.md).

## 3.13.8 : chaîne de publication fiabilisée

L’application se comporte comme en 3.13.7. Les deux packs PROD et PROD-LIGHT qualifiés sur le runner Windows sont relayés vers le runner de publication avec contrôle de leur empreinte, et la vérification de l’écran « Utiliser ce tableau » ne se fige plus. Voir les [notes 3.13.8](RELEASE-3.13.8.md).

## 3.13.7 : accueil disponible pendant le chargement

On peut ouvrir les réglages ou les autres pages dès que l’accueil s’affiche. Tant que le calendrier n’a pas répondu, son compteur affiche un tiret ; sa réponse ne peut pas rouvrir la page quittée. Les téléchargements Windows sont PROD et PROD-LIGHT ; les sources et les tests restent disponibles depuis le tag. Voir les [notes 3.13.7](RELEASE-3.13.7.md).

## 3.13.6 : pack allégé PROD-LIGHT et qualification en avance rapide

Le pack **PROD-LIGHT** reprend le pack PROD sans le runtime WebView2 embarqué (environ 300 Mo de moins) et démarre sur le runtime Evergreen installé sur Windows ; l’assistant de mise à jour propose l’édition du poste et ne mélange jamais pack complet et pack allégé. Les figures des guides affichent la version réelle et sont recadrées par un outil reproductible ; deux jeux d’essai datés en dur sont désormais relatifs au jour du test ; une branche de version qualifiée puis poussée en avance rapide sur main se publie sans seconde qualification. Correction : l’import d’une configuration complète exportée par une version 3.12 ou 3.13 était refusé depuis la 3.12.0. Voir les [notes 3.13.6](RELEASE-3.13.6.md).

## 3.13.5 : thème uniforme et démonstration dans Réglages

La barre du haut porte le même sélecteur de thème que Domenia, FILPRO et PESTO : quatre icônes pour « Thème clair », « Thème sombre », « Contraste élevé » et « Thème : suivre Windows », aussi proposées dans la palette Ctrl K et dans Réglages. Le contraste élevé (noir, blanc, cyan et jaune) reste propre à chaque poste. La démonstration s’ouvre, se réinitialise et se quitte uniquement depuis la carte **Démonstration** de **Réglages**, avec une confirmation. Voir les [notes 3.13.5](RELEASE-3.13.5.md).

## 3.13.4 : fiches ouvertes directement sur leur onglet Ticket

La collecte demande chaque fiche directement sur son onglet « Ticket » et le lit sans clic ; elle ne le réactive plus à la fin de chaque fiche. Au banc GLPI 9.5, une collecte de 30 tickets passe de 13 min 30 s à 11 min 24 s. Les fiches lues par la 3.13.2 ou la 3.13.3 restent conservées tant que GLPI ne modifie pas le ticket. Voir les [notes 3.13.4](RELEASE-3.13.4.md).

## 3.13.3 : collecte des tickets plus rapide

La lecture d'un ticket n'ouvre plus les onglets GLPI sans intérêt pour la bibliothèque (statistiques, coûts, projets, problèmes, changements, base de connaissances, vue « Tous ») ; suivis, tâches, solutions, validations, éléments, documents et historique restent lus. Au banc GLPI 9.5, une collecte de 30 tickets passe de 29 à 13 minutes. Une fiche que GLPI rouvre sur un onglet vide n'attend plus le délai maximal. Les fiches déjà conservées le restent tant que GLPI ne modifie pas le ticket ; passez d'abord le poste collecteur en 3.13.3 et synchronisez la bibliothèque partagée. Voir les [notes 3.13.3](RELEASE-3.13.3.md).

## 3.13.2 : collecte des tickets sur GLPI 9.5

La collecte des tickets lit désormais aussi les pages de GLPI 9.5 ; elle restait auparavant sur la liste puis s'arrêtait sans ticket. Quand une liste n'est pas reconnue, la fenêtre de collecte en donne la raison, et la lecture de l'index affiche sa progression. Le menu de gauche se replie comme dans Domenia, Pesto et FILPRO. Voir les [notes 3.13.2](RELEASE-3.13.2.md) et les guides dans `DOC/`.

## 3.13.1 : finition du partage et publication vérifiée

Le panneau de partage omet correctement la programmation désactivée et les messages facultatifs du bloc « Données communes », sans texte « null ». Les boutons restent utilisables pendant une actualisation. La qualification complète produit les packs sans les publier ; leur inspection précède désormais un déclenchement distinct qui vérifie le commit, le run réussi et les empreintes des deux originaux. Voir les [notes 3.13.1](RELEASE-3.13.1.md).

## 3.13.0 : ergonomie, tickets et collecte reprenable

Le look et les animations sont conservés. Widgets agrandissables, carte qui laisse défiler la page, matériel compact, filtres manager et commandes de tournée simplifient les parcours existants. Suivi, tâche et affectation gardent inspection, aperçu et confirmation unique ; statut, priorité et résolution ouvrent la fiche GLPI native.

**Données → Collecte et reprise** commande le vrai moteur : mise à jour différentielle des contenus, pause, arrêt et reprise du journal SQLite, y compris après plusieurs interruptions. L’index est revalidé ; les dates ambiguës, contenus partiels et copies trop anciennes imposent une nouvelle lecture. Programmation désactivée par défaut, cadence bornée et verrou partagé séparent collecte GLPI et synchronisation d’équipe.

Le paquet interne **`.glpilibrary.zip`** permet une fusion contrôlée sur un autre poste, avec aperçu, empreintes et conservation des conflits. Non chiffré et potentiellement privé, il doit rester sur un canal interne protégé. Il n’est jamais inclus dans les packs logiciels publics.

Sauvegarder les bases et réglages, puis aligner les clients utilisant ces nouveaux verrous et paquets en **3.13.0 ou version ultérieure**. La disponibilité des exécutables dépend de la réussite du workflow du commit livré. Voir le [guide de collecte](Collecte-des-tickets.md), les [notes 3.13.0](RELEASE-3.13.0.md) et le [bilan de finalisation](FINALISATION-3.13.0.md).

## 3.12.0 : préparer le matériel et les fiches terrain

**Interventions → Préparer le matériel** relie un catalogue personnalisable aux tickets, visites et tournées, sans gérer de stock. Les quantités prévues et préparées, les préparateurs et les consignes sont mémorisés dans la base locale et partagés lorsque la synchronisation d’équipe est activée. Les références se créent et s’archivent sans réécrire les anciennes fiches.

**Pilotage → Matériel prévu** propose des filtres de site, équipe, technicien, tournée, période et état. Les besoins sont rapprochés du planning connu du poste : une annulation ne reste pas artificiellement dans la liste de départ. Les fiches sans source vérifiable restent conservées et signalées, hors des totaux vérifiés. L’absence d’un ticket dans un relevé n’est jamais interprétée comme sa suppression.

Imprimer une sélection ou **la tournée entière**, y compris les visites sans matériel renseigné. Les préparations des tickets liés et les besoins complémentaires des visites restent distincts et comptés une fois. Des kits peuvent être proposés à partir des préparations locales antérieures, toujours avec confirmation. Les conflits se comparent et se résolvent explicitement, avec conservation des deux versions.

**Espace partagé : mettre à jour tous les postes participants vers 3.12.0 ou plus avant d’utiliser ces nouveaux documents.** Les anciens clients ne connaissent pas leur schéma. Les données opérationnelles ne sont pas intégrées au JSON de déploiement ni aux packs publics.

Voir le [guide de préparation](Preparation-terrain.md) et les [notes 3.12.0](RELEASE-3.12.0.md). Les exécutables publiés restent conditionnés aux contrôles du commit et de leurs packs Windows.

## 3.11.1 : restaurer le Live après consultation du cache

Le sélecteur permanent propose GLPI Live, cache local et CSV/Excel ; les écrans de collecte relancent GLPI à la demande et les autres vues gardent leur actualisation locale. La consultation de la copie datée n’efface ni les paramètres ni le dernier relevé en cas d’échec. Cette version conserve toutes les améliorations 3.11.0.

## 3.11.0 : placer les widgets et conserver sa configuration complète

Dans **Pilotage → Personnaliser la vue**, glisser la poignée **Déplacer** pour choisir une position, y compris dans une autre section. **Petit / Moyen / Grand** propose trois formats ; la poignée du coin ajuste largeur et hauteur. Chaque carte conserve sa propre hauteur : un grand graphique n’étire plus les petits indicateurs. Les flèches du clavier et Échap offrent les mêmes réglages et l’annulation du geste.

Les positions, tailles, sections, filtres, seuils et présentations préparées sont enregistrés et transférables. **Réglages → Définir comme configuration par défaut** écrit `wad/GLPI-Pilot.deployment.json`, avec les **communes, sites, bâtiments, alias et champs personnalisés** enregistrés. Les données de tickets et secrets restent exclus. Ce JSON et les catalogues de sites sont privés : ils ne sont pas publiés dans les packs GitHub.

Voir les [notes 3.11.0](RELEASE-3.11.0.md) et le [guide de configuration complète](Configuration-deploiement.txt). La publication des exécutables reste conditionnée à la validation Windows et PostgreSQL du commit livré.

## 3.10.2 : actualiser la vue affichée

Dans **Interventions**, le bouton **Actualiser** du bandeau recharge le planning, la carte ou les tournées affichés. Il conserve l’onglet, la date et les filtres courants. Sur la carte, la recherche, le lieu choisi, le cadrage et les tickets cochés sont conservés tant que le relevé et le périmètre restent compatibles. Un référentiel fermé ne se rouvre plus à l’actualisation ni après un aller-retour entre Carte et Planning.

L’actualisation utilise le relevé déjà chargé. Une nouvelle collecte GLPI ou un nouvel import de tickets reste une action explicite. Les référentiels propres à une organisation restent locaux : le dépôt et les nouvelles releases contiennent les outils d’import, sans pack de données Sites. Voir les [notes 3.10.2](RELEASE-3.10.2.md).

## 3.10.1 : GLPI en premier, collectes groupées et défaut dans wad

**Données → GLPI en direct** affiche d’abord la recherche GLPI, le navigateur et la collecte. **Lancer la collecte** utilise la recherche affichée. L’import CSV / Excel et le dernier relevé conservé restent disponibles dans les parcours secondaires, avec leur provenance réelle et leur date ; la démonstration s’ouvre depuis **Réglages**.

**Collecter plusieurs recherches** prépare une collecte groupée : choisir les recherches mémorisées, puis lancer leur collecte successive. Sans recherche enregistrée, le panneau explique comment en ajouter dans **Mes recherches**. Un bilan récapitule les réussites, les résultats à vérifier et les échecs de chaque recherche. Les tickets de plusieurs recherches ne sont pas fusionnés. Les archives détaillées dépendent du réglage d’historique.

**Définir comme configuration par défaut** écrit maintenant **`wad/GLPI-Pilot.deployment.json`**. Le démarrage privilégie cet emplacement et reconnaît encore l’ancien fichier placé à côté des EXE lorsque celui de `wad` est absent. L’assistant de mise à jour et de retour arrière de 3.10.1 préserve le défaut local. Voir les [notes 3.10.1](RELEASE-3.10.1.md) et le [guide de déploiement](Configuration-deploiement.txt).

## 3.10.0 : composer ses diapos, corriger les sites et alléger les animations

**Pilotage → Présenter** propose un éditeur de diapos 16:9 : plusieurs widgets sur une page, déplacement libre, poignées de redimensionnement, grille facultative, position et taille précises, duplication et ordre des pages. La composition est mémorisée avec le tableau et transférable avec sa configuration. Le PDF reprend les pages ; HTML, Excel et CSV conservent aussi les tableaux détaillés sélectionnés. Voir le [guide de présentation](Presentation.md).

Les animations se règlent uniquement dans **Réglages → Confort et présentation**. Les anneaux décoratifs des widgets laissent place à un reflet de bord discret et un léger relief au survol ; les scènes météo restent liées à leurs états.


Dans **Interventions → Carte**, **Corriger le site** permet de choisir le bon site depuis une ligne, notamment dans **Localisation ambiguë** ou **Lieu non reconnu**. Les cases du tableau permettent d'appliquer le même site à plusieurs tickets. La recherche accepte les noms et les alias du référentiel enregistré ; la commune suit automatiquement le site choisi. Une correction peut être modifiée ou retirée pour retrouver la détection automatique.

Les corrections sont mémorisées par source et identifiant de ticket. Elles sont utilisables depuis le dernier relevé en cache, sans le CSV d'origine, avec une actualisation immédiate de la vue de travail. Les cellules importées et les archives restent conservées. **Actualiser** recharge la vue ; pour appliquer de nouvelles règles automatiques à l'ensemble d'un relevé conservé, réimporter le CSV/Excel des **tickets** ou lancer une nouvelle collecte. Voir les [notes 3.10.0](RELEASE-3.10.0.md).

Le complément des sites renseigne désormais tous les codes postaux des 13 communes, y compris les communes qui en possèdent plusieurs, sans remplacer les champs personnalisés déjà renseignés.

## 3.9.0 : seuils par sélection, pourcentages et sites vérifiés

Dans chaque carte météo de **Pilotage**, **Seuils pour cette sélection** permet de créer, modifier ou supprimer les seuils du périmètre affiché. Choisir des valeurs absolues ou, pour un décompte de tickets compatible, des **pourcentages avec une base explicite**. Une règle en pourcentage peut suivre toutes les sélections de ce widget ; une exception enregistrée pour une sélection précise reste prioritaire. La sélection et ses réglages sont conservés dans la configuration, retrouvés au redémarrage et inclus dans l’export/import ainsi que la configuration par défaut. Sans règle correspondante, le comportement prudent du périmètre filtré reste en place.

Les bases conseillées utilisent les colonnes disponibles : tickets actifs, tous les tickets, priorités reconnues, dates d’ouverture ou de modification exploitables, échéances réellement présentes. La carte conserve son nombre de tickets et affiche le calcul du ratio. Une base nulle, absente ou incompatible ne produit aucune météo favorable artificielle. Voir le [guide des seuils et des bases de calcul](Seuils-meteo.txt) et les [notes 3.9.0](RELEASE-3.9.0.md).

L’import **Fusion=Completer** conserve les champs déjà renseignés et ajoute les alias manquants. Les noms, rattachements et données de provenance restent dans le référentiel local de l’utilisateur. Les fichiers propres à une organisation se diffusent séparément et ne sont plus fournis sur GitHub.

## 3.8.1 : enregistrer les sites pendant la consultation hors connexion

L'import du référentiel peut maintenant être enregistré lorsqu'un cache local ou une archive est affiché. Le logiciel enregistre les sites dans la configuration de travail ; le relevé conservé garde ses données et son interprétation. L'aperçu et le message final précisent cette distinction. Les sites enregistrés sont ensuite inclus dans **Définir comme configuration par défaut**. Voir les [notes 3.8.1](RELEASE-3.8.1.md).

## 3.8.0 : configuration complète à la diffusion

Configurer le logiciel dans le dossier PROD puis choisir **Définir comme configuration par défaut** dans Réglages : toutes les options sont écrites dans `wad/GLPI-Pilot.deployment.json` depuis la version 3.10.1, prêt à diffuser avec le dossier. Un profil neuf l’applique automatiquement ; un profil existant propose un aperçu avant remplacement, avec sauvegarde et choix mémorisé pour cette version et ce fichier. L’import manuel reste accessible. Les options publiques sont transférées, les données personnelles et secrets restent locaux. Voir le [guide de déploiement](Configuration-deploiement.txt) et les [notes 3.8.0](RELEASE-3.8.0.md).

## 3.7.0 : réunion, sélection et dernières données hors connexion

Dans **Pilotage → Présenter**, choisir les indicateurs, graphiques et tableaux, puis leur ordre. La vue de réunion conserve ce périmètre daté. Les exports de cette sélection reprennent les mêmes éléments, leurs filtres et leur provenance ; les données absentes restent inconnues. Quitter la présentation retrouve la composition de travail. Les exports de listes de tickets restent disponibles depuis **Tickets** avec les colonnes et filtres choisis.

Le dernier import réel CSV/Excel ou relevé GLPI réussi est conservé automatiquement sur ce poste. Le prochain démarrage le retrouve sans fichier original ni connexion GLPI, avec son interprétation et sa date d’observation. **Accueil** et **Données** affichent cette copie hors connexion ; une nouvelle collecte reste une action explicite. La démonstration possède son espace séparé. Voir les [notes 3.7.0](RELEASE-3.7.0.md).

## 3.6.0 : sources, administration et diffusion réseau

L’import devient une source de travail réelle avec un accès limité aux champs de la liste. La démonstration dispose de sa propre base fictive complète, avec des interventions et tournées déjà planifiées ou terminées. Voir le parcours ci-dessous et les [notes 3.6.0](RELEASE-3.6.0.md).

Le même lanceur sert aux profils Administrateur, Technicien et Utilisateur. Le profil Utilisateur ouvre la conversation et permet de préparer une demande pour GLPI. Les profils autorisés et leur déploiement Windows sont décrits dans le [guide de la v5](RELEASE-5.0.0.md).

## 3.5.1 : choisir son identité directement

Le bouton **Choisir mon identité**, dans le bandeau supérieur et sur l’**Accueil**, ouvre le panneau **Mon identité** depuis l’écran courant. Rechercher son nom ou son identifiant parmi les données chargées et les participants du planning, puis cliquer **C’est moi**. Le choix est mémorisé dans le profil local ; le bouton affiche ensuite le nom choisi.

Si le nom est absent, **Mon nom n’est pas dans la liste** propose un seul champ : **Nom tel qu’il apparaît dans les tickets**. Saisir le nom ou l’identifiant utilisé dans les affectations, puis **Enregistrer mon identité**. Une correspondance existante et non ambiguë est réutilisée ; les anciennes identités manuelles ne sont pas fusionnées automatiquement.

Changer ou retirer son identité conserve les interventions et les participants enregistrés. Le choix se fait sans quitter l’écran ni perdre la date du planning. Les valeurs non appliquées dans **Réglages** demandent une décision avant le changement ; annuler conserve la saisie. **Mes tickets** propose ce même choix si nécessaire, puis applique le filtre personnel. En simulation, le choix reste dans l’espace de test. Voir les [notes 3.5.1](RELEASE-3.5.1.md).

### Retrouver le mouvement de Domenia

Sur l’**Accueil**, le bouton **Animations actives** ou **Animations en pause** ouvre un aperçu en direct. **Activer les animations Domenia** applique immédiatement le mode **Expressives** et mémorise ce choix. Le panneau indique clairement si Windows ou le mode de contraste suspend les effets. **Suivre Windows** et **Réduire les animations** restent disponibles au même endroit.

Le véritable en-tête de l’Accueil reçoit les orbes colorées, l’anneau lumineux et la parallaxe. Les cartes apparaissent en cascade avec du déplacement ; les reflets et le halo suivent la souris ; les courbes d’historique et de Pareto se dessinent à leur arrivée. Les décors se rétablissent après un recalcul de leur conteneur. Les chiffres restent des valeurs exactes et les surfaces contenant tableaux, cartes ou contrôles de déplacement gardent leur géométrie.

Dans **Réglages → Confort et présentation**, l’aperçu montre l’état réellement appliqué. Le choix **Animations → Expressives → Appliquer** permet également d’activer ces effets lorsque Windows demande de réduire les mouvements. Les préférences existantes restent conservées.

## Historique des versions précédentes

Les descriptions ci-dessous documentent leur version d’origine. Les parcours actuels de **3.10.2** sont ceux présentés ci-dessus ; les [notes 3.5.0](RELEASE-3.5.0.md) détaillent l’introduction du calendrier commun et du partage entre postes. Les [notes 3.3.4](RELEASE-3.3.4.md) conservent le détail de la première carte intégrée.

## Nouveautés de la version 3.3.3

**Le mode simulation permet de travailler dans tous les écrans à partir d’un CSV.** Les effectifs des sites peuvent être saisis et datés dans cet espace ; les ratios sont recalculés sans modifier le profil habituel. Le référentiel du profil est repris au début de la simulation, avec ses communes, sites et adresses. Les valeurs absentes du CSV restent indiquées comme indisponibles.

**Le menu regroupe les rubriques dans des sections repliables.** Assistant et Lectures ciblées sont masqués par défaut, puis réactivables dans la personnalisation. Effectifs devient **Effectifs des sites**, accessible depuis les outils de Sites et masqué du menu par défaut. Les épingles, les préférences de classement, le clavier et les animations réduites sont conservés.

**Les sites peuvent recevoir leur commune, adresse et coordonnées depuis un fichier local `wad/sites.csv`.** Pour un profil déjà initialisé, une nouvelle version géographique du fichier complète les champs vides sans écraser les valeurs locales ni recréer les sites supprimés. Ce fichier reste propre à l’utilisateur ; aucun organisme ni référentiel particulier n’est intégré au moteur ou aux nouveaux packs publics.

La première intégration cartographique de 3.3.3 est remplacée en 3.3.4 par les cartes directement intégrées décrites ci-dessus.

**Les aperçus de lignes sont plus lisibles.** Les tableaux ouverts depuis les dashboards, requêtes et analyses utilisent une fenêtre large, des largeurs de colonne adaptées et des cellules alignées en haut. Les textes longs occupent au maximum trois lignes dans l’aperçu ; cliquer une valeur ouvre son contenu complet et son interprétation. Les exports conservent les données complètes.

**Sites distingue correctement une localisation reconnue d’un lieu à vérifier.** Un site unique est reconnu même sans commune ou coordonnées renseignées. Les titres absents, les lieux inconnus et les ambiguïtés restent dans le compteur à vérifier. Lorsque le repérage est disponible, ces deux compteurs couvrent ensemble le stock actif du périmètre. Une commune reconnue sans site précis reste dans la ligne des sites non renseignés du tableau de planification.

**Le filtre existant permet de cumuler plusieurs équipes et groupes.** Dans **Groupes**, **Plus anciens**, **Suivi agents**, **Agents actifs** et **Sites**, ouvrir **Équipes et groupes**, cocher les choix puis cliquer **Appliquer**. Les sélections sont réunies par **OU** : une même ligne commune à plusieurs choix est retenue une seule fois. Les cartes, répartitions, préconisations, listes de tickets et exports utilisent ce même périmètre. **Toutes** retire cette restriction ; chaque rubrique conserve sa sélection pendant la session, séparément dans l’espace habituel et la simulation.

Les règles de détection dans les titres sont conservées : noms et variantes configurés, mots entiers, normalisation des accents et de la ponctuation, ambiguïtés explicites. La correction porte sur les compteurs et le périmètre présenté. Voir les [notes 3.3.3](RELEASE-3.3.3.md) et le [rapport de vérification](Rapport-verification.txt) pour l’état de validation du commit livré.

## Nouveautés de la version 3.3.2

**Lieux et sites affiche tous les termes de détection d’un site : son nom et ses alias.** Le formulaire précise que le nom est reconnu automatiquement ; les variantes saisies le complètent. Après l’application d’un profil de classeur, un brouillon du référentiel qui n’a pas été modifié reprend automatiquement les nouveaux réglages. Un brouillon déjà modifié est conservé et son conflit reste signalé.

Un distributeur peut ajouter le fichier facultatif **`wad/sites.csv`**, au format UTF-8 **`Site;Termes de détection`**. Au premier lancement où ce fichier est présent et valide, GLPI Pilot reprend discrètement les sites dans `%LOCALAPPDATA%\GLPI-Pilot\settings.json`. Ils sont ensuite visibles dans **Lieux et sites** et modifiables comme ceux saisis manuellement. L’initialisation est assurée directement par l’application.

**L’import automatique ne se fait qu’une fois par profil utilisateur.** Les modifications et suppressions réalisées ensuite dans l’application sont conservées aux démarrages suivants. En l’absence de `wad/sites.csv`, le démarrage est normal et l’initialisation reste disponible si le fichier est fourni plus tard.

Le logiciel et le pack public restent génériques. Le tableau de sites est un fichier local séparé, ajouté à la distribution privée selon les besoins. L’import CSV du référentiel dans l’interface reste disponible ; cette version n’ajoute pas de sélection Excel à cet écran. Le format initial est décrit dans les [notes 3.3.2](RELEASE-3.3.2.md) et son enrichissement géographique dans les [notes 3.3.3](RELEASE-3.3.3.md).

## Nouveautés de la version 3.3.1

La rubrique de travail personnel s’intitule désormais **Mon espace**. Ce libellé est repris dans la navigation, les actions, les notifications et les guides. Les fonctions et les données existantes sont conservées. Voir les [notes 3.3.1](RELEASE-3.3.1.md).

## Nouveautés de la version 3.3.0

**Le pilotage inspiré des rapports Excel est intégré directement au menu.** Neuf rubriques sont disponibles dès l’ouverture, avec des modèles génériques et des calculs alimentés par le relevé courant. Les tableaux personnels existants restent accessibles dans **Mes tableaux**.

| Rubrique native | Informations et actions |
| --- | --- |
| **Météo** | Grand total, cartes par catégorie et par équipe, états soleil/nuage/pluie, seuils, fraîcheur et analyse en cours |
| **Pilotage** | Stock actif, attente, demandes/incidents, attribution, répartitions et matrices de statuts |
| **Groupes** | Volumes par groupe et statut, totaux, accès aux tickets et périmètres d’équipe |
| **Catégories** | Volumes, parts du stock et détail des catégories, avec filtres de branche explicites |
| **Plus anciens** | Dix plus anciens du périmètre et cinq par groupe, âges calendaires, dates indisponibles et fiches |
| **Suivi agents** | Comparaison des tickets rédigés et attribués, listes dynamiques ou participants configurés |
| **Agents actifs** | Suivis, tâches, intersection et union distincte par personne |
| **Sites** | Stock par site, identifiants, sites à vérifier et préparation des interventions |
| **Paramètres du pilotage** | Correspondances météo, ordre des équipes, seuils, visibilité, fraîcheur, notes et reprise d’un profil de classeur |

La météo de stock conserve les règles du rapport : dépassement **strict** des seuils, catégories et descendants délimités par `>`, première équipe correspondante dans l’ordre configuré, y compris lorsqu’une carte est masquée. Dans la vue Groupes, un ticket participe à chacun de ses groupes ; la météo d’équipe applique sa répartition exclusive. Le rappel de fraîcheur et le texte d’analyse restent distincts des couleurs de volume. Les valeurs inconnues ou une source insuffisamment fiable restent signalées.

### Deux sources réelles et une démonstration complète

**Importer CSV / Excel** charge une autre source de données dans l’espace habituel. Elle peut servir de solution de secours lorsque la collecte par navigateur est indisponible. Les listes, filtres, exports, indicateurs, cartes, tournées et interventions utilisent les lignes réellement présentes dans le fichier. Le planning créé dans ce mode reste du travail normal et se conserve après le changement de source.

CSV, TSV, TXT, XLSX et XLSM sont acceptés. Pour Excel, choisir la feuille et la ligne d’en-têtes ; un classeur compatible peut proposer **Tickets / ligne 4**. Le profil **Paramétrage** facultatif fournit météo, équipes et sites pour interpréter cette source, sans remplacer les réglages globaux. Seules les valeurs enregistrées sont lues : aucune formule, macro ou liaison externe n’est exécutée. Un ancien XLS demande une copie XLSX ou CSV.

**Un export de liste ne fournit pas les fiches détaillées.** Ouvrir une ligne affiche ses champs exportés. Les suivis, tâches, solutions, documents, actions GLPI et enrichissements de fiches sont indisponibles avec cette source, avec une explication dans l’interface et un refus également dans le moteur. La collecte GLPI par navigateur conserve ces fonctions. Une formule sans résultat, une lecture limitée ou un identifiant douteux reste signalé ; un fichier entièrement lu ne prouve pas l’exhaustivité de GLPI.

Le bandeau **Source CSV / Excel** distingue ce contexte. Dans **Données**, **Revenir à la source précédente** restaure le relevé qui précédait les imports ; à défaut, **Fermer cette source** revient à l’espace sans relevé. La récolte automatique est suspendue tant que le fichier est actif. Une sélection annulée ou un fichier changé avant validation conserve la source courante et la saisie en cours. Les sauvegardes explicitement engagées se terminent dans leur contexte avant la bascule.

Dans **Réglages**, la carte **Démonstration** propose **Ouvrir la démonstration**, qui crée un espace isolé avec une base entièrement fictive déjà remplie : 60 tickets complets, six techniciens, quatre sites, six interventions dont deux terminées et une série de quatre occurrences, une indisponibilité de formation, quatre tournées dont deux effectuées, une prête et une en préparation. Huit dossiers contiennent déjà notes, rappels, épingles et checklists. Les fiches, la bibliothèque, le calendrier et la carte sont immédiatement explorables.

Dans la démonstration, les actions, la connexion, la collecte, le partage et la mise à jour s’exercent avec des adaptateurs locaux. Les cartes peuvent charger le fond OpenStreetMap. **Quitter la démonstration** (même carte) ou **Quitter la simulation** (bandeau) restaure le profil et les données d’origine ; les essais restent isolés. **Réinitialiser les données fictives** recrée la base fictive. Choisir ensuite un CSV ou Excel quitte cet espace fictif et active une source réelle. Les exports explicitement enregistrés restent à l’emplacement choisi.

Voir les [notes 3.10.2](RELEASE-3.10.2.md). Les modèles publics et les tests n’embarquent aucune donnée personnelle de ticket.

## Apports de la version 3.2.2

**La météo peut suivre le volume réel de tickets d’un service, d’une équipe ou d’une catégorie.** La présentation « Météo du stock » conserve le nombre cliquable et applique deux seuils configurables avec un dépassement strict : la valeur égale au seuil orange reste maîtrisée, celle égale au seuil rouge reste à surveiller. Les états soleil, nuage et pluie suivent les thèmes clair/sombre et la préférence de réduction des animations. Une réception partielle, un périmètre non confirmé ou un problème d’identité ne produit pas un faux état vert ; une simple différence de représentation HTML/CSV ne neutralise pas le comptage. Les indices de risque existants restent disponibles.

**Le modèle « Météo et pilotage du service »** ajoute un point de départ modifiable : stock actif, demandes et incidents, attente, absence de groupe, affectations multiples, rédacteurs renseignés, groupes × statuts, types × statuts, catégories, ancienneté et inactivité. Les matrices conservent les quatre statuts actifs, y compris leurs zéros connus, avec un total par ligne. Un ticket multigroupe compte une fois dans chacun de ses groupes ; ses affectations multiples ne multiplient pas le stock global. Les lignes portant un identifiant répété restent des occurrences signalées, sans déduplication silencieuse. Un filtre d’équipe peut réunir plusieurs groupes par **OU**, sans compter deux fois la même ligne commune.

**Les plus anciens ont deux vues : cinq tickets par groupe ou les dix premiers du périmètre.** Dans la seconde, une même ligne affectée à plusieurs groupes n’apparaît qu’une fois. Le classement utilise l’ouverture, puis l’identifiant numérique ; son échelle de couleur décrit l’âge relatif, sans seuil SLA. Les tickets sans date, avec une date illisible ou future restent dans le stock et sont signalés séparément, sans recevoir un âge inventé. Le détail retrouve les lignes du périmètre.

**Les participations distinguent rédaction et attribution.** Un widget compte, par personne, les tickets avec suivi, avec tâche, les deux et leur union ; un autre compare cette union aux tickets attribués au technicien. La liste est dynamique, avec une liste de personnes et des alias explicites facultatifs. Les homonymes ou identités incompatibles ne sont pas rapprochés arbitrairement. Ces comptes ne mesurent ni les actions effectuées ni la productivité.

**Sites · stock et planification** conserve les sites du référentiel même à zéro, ainsi que les tickets sans site reconnu. Les cinq premiers identifiants ouvrent leurs lignes ; **Copier les ID** reprend la liste complète du site dans le périmètre courant. Un site connu propose une intervention à partir de quatre tickets par défaut, seuil réglable ; un site inconnu demande une vérification dès le premier ticket. Aucune intervention n’est créée automatiquement.

Les filtres de catégorie peuvent inclure les **sous-catégories délimitées par `>`**. Un rappel de fraîcheur se règle par tableau ; le modèle de service le fixe à **48 heures**. Ce rappel demande une actualisation sans modifier les volumes ni les couleurs météo. Le parcours des précédents résolus restitue également le focus au contrôle de départ lorsque son dialogue se ferme.

**Les colonnes d’un rapport métier sont mieux reprises.** Suivis et tâches ont chacun leur rôle de rédacteur ; description, TTR avec progression, délai de prise en compte et compteurs déclarés sont reconnus séparément. Les âges et nombres déclarés restent distincts des mesures recalculées. Aucun pourcentage TTR n’est transformé en échéance et aucune unité de durée n’est inventée. Les widgets sans données utilisables restent masqués automatiquement, selon le réglage du tableau.

**Importer une disposition propose « Ajouter à mes tableaux ».** L’aperçu présente le nombre de tableaux et les éventuels renommages, préserve les tableaux existants et permet l’annulation. Un fichier de configuration partiel propose seulement les sections qu’il contient et conserve les réglages absents. Les sites peuvent être reconnus par leurs noms et variantes **sans commune renseignée**, puis rattachés ultérieurement sans changer d’identité ; aucun emplacement cartographique n’est inventé.

Les [notes 3.2.2](RELEASE-3.2.2.md) précisent les règles de calcul et de reprise. Les configurations internes et les captures métier restent dans les fichiers d’import de leur propriétaire ; le dépôt contient uniquement le moteur, des modèles génériques et des jeux de vérification fictifs.

## Apports de la version 3.2.1

**Ctrl+K retrouve les tickets conservés**, en plus des écrans et actions. Les résultats précisent leur installation GLPI, leur état et la date de lecture. Un numéro exact est prioritaire ; le filtre d’installation distingue les tickets portant le même numéro. La lecture du contenu local garde la saisie, l’écran et le relevé en cours. Les flèches et Entrée permettent de choisir, Échap rend le focus au point de départ.

**Le lecteur recherche les précédents résolus du ticket.** Le moteur C# recherche dans la même installation, explique les termes et codes d’erreur communs et cite les passages exacts, avec priorité aux solutions recueillies. Les contenus partiels, périmés ou non confirmés sont exclus. Une catégorie identique seule ne suffit pas. La recherche peut être affinée manuellement et le retour garde la fiche de départ ainsi que le travail en cours. Jusqu’à huit résultats sont présentés avec les limites de la portion examinée ; aucun modèle distant n’est contacté.

**Les collectes conservent leur bilan sur le poste.** Après une annulation ou un redémarrage, **Dernière collecte → Détail de la collecte** retrouve les résultats par ticket, avec filtre et pagination. **Reprendre les tickets à relire** réactualise d’abord l’index et ne relit que les fiches encore accessibles dans le même contexte. Une lecture partielle reste comptée comme telle, même lorsqu’une copie complète antérieure est conservée.

La fraîcheur des nouveaux contenus reste à confirmer jusqu’au contrôle final de leur version GLPI et du périmètre. La confirmation est liée au contenu précis reçu, se synchronise avec les autres postes et ne lève pas un conflit historique. Un arrêt entre lecture et confirmation conserve les observations sans les présenter comme actuelles.

**Les conflits d’équipe se comparent champ par champ**, données structurées comprises : horaires, affectations, disponibilités ou configurations. Les paires archivées sont paginées. Les valeurs absentes, nulles et vides sont distinguées ; les textes conservent leur mise en ligne. L’aperçu annonce ses limites et **Exporter les deux versions** conserve les documents complets. Une contribution créée dans l’espace d’équipe est clairement indiquée comme partageable, même en brouillon ; les notes personnelles restent dans les fiches de l’écran Tickets.

Les [notes 3.2.1](RELEASE-3.2.1.md) détaillent les parcours et les vérifications de cette mise à jour.

### Bibliothèque et interface introduites en 3.2.0

**Le style reprend directement Domenia 2** : palette bleu, violet, turquoise et rose, surfaces translucides, fond animé et transitions de navigation. Les thèmes clair/sombre, le contraste renforcé et la réduction des animations restent disponibles. **Personnaliser la navigation** permet de masquer ou épingler les pages, déplacer les entrées et réordonner leurs groupes ; Accueil et Réglages restent visibles, et la palette ouvre aussi les pages dont le raccourci est masqué. Les groupes suivent les tâches : collecter, consulter et résoudre, piloter l’équipe, travailler sur le terrain, puis administrer le logiciel.

**Bibliothèque de tickets** ajoute un cache SQLite local persistant et quatre vues : bibliothèque, résolution, équipe et connexion. **Aspirer tous les tickets** parcourt tous les statuts accessibles, y compris résolus et clos, hors corbeille et dans les entités actives de la session GLPI. Les descriptions, suivis, tâches, solutions, historiques et autres onglets consultables sont conservés avec leurs preuves de lecture ; les pièces jointes restent des références et métadonnées. Les limites du portail et les lectures partielles sont indiquées dans le bilan.

Les mises à jour réutilisent les contenus complets et confirmés lorsque la date de modification GLPI, sa précision et la signature du lecteur correspondent. Depuis la 4.0.16, l’âge du cache ne provoque plus de relecture si cette version reste inchangée. Renseigner le **fuseau d’affichage des dates GLPI** dans Bibliothèque → Connexion pour interpréter une date sans décalage explicite. Une date absente ou ambiguë entraîne une relecture ; elle ne permet pas de déclarer une version plus récente qu’une autre. **Relire tous les contenus** force une nouvelle lecture. Les versions divergentes sont conservées.

La vue **Résolution** recherche dans les tickets résolus ou clos dont le contenu est complet et encore actuel selon les observations conservées. Chaque résultat renvoie au ticket, à la section lue et à un extrait exact. **Exporter le corpus RAG** produit des documents complets et des fragments de texte sourcés en JSONL pour une indexation ultérieure. Cette recherche utilise l’index local de texte ; elle n’envoie pas les tickets à un modèle externe.

L’**espace d’équipe** conserve commentaires, articles de connaissance, notes, propositions d’affectation, configurations de pilotage et statistiques. La synchronisation PostgreSQL est bidirectionnelle : chaque client garde sa copie SQLite, envoie ses mutations et reprend le journal central. Les tickets sont ordonnés par leur version GLPI ; les contributions utilisent une révision centrale. Les conflits et les retraits circulent vers les autres postes. La file d’attente survit aux interruptions. La synchronisation peut être manuelle ou périodique tant que l’application est ouverte.

Les outils existants sont reliés à cet espace : **Enregistrer et partager la note** dans le lecteur, publication des **tournées**, des **répartitions** et des **compétences et capacités** des techniciens. **Examiner et reprendre** présente la comparaison avant application sur un autre poste. Les notes s’ajoutent au texte personnel, les tournées deviennent de nouveaux brouillons, et le scénario ou les capacités remplacés disposent d’une sauvegarde locale. Les favoris et notes privées des techniciens restent conservés. Ces échanges ne déclenchent pas d’affectation ou d’autre écriture GLPI.

**Utiliser le cache comme relevé** alimente les écrans de statistiques et de travail avec les métadonnées conservées. Le lecteur ouvre les détails déjà présents dans la bibliothèque, sans relancer automatiquement GLPI, en gardant l’installation d’origine et la date d’observation.

Le dossier du cache local est configurable ; un changement vers un dossier neuf utilise une copie cohérente et garde l’ancienne base. Un cache SQLite actif n’est pas partagé sur Samba. Les exports peuvent y être enregistrés ; la base commune est PostgreSQL. Le [guide bibliothèque et partage](Bibliotheque-et-partage.md) décrit l’installation, les limites, le protocole de données et l’accès des autres outils. Les réglages personnels existants restent locaux tant qu’ils ne sont pas publiés explicitement dans l’espace d’équipe.

### Diagnostic et présentation introduits en 3.1.1

Le dashboard masque automatiquement les widgets sans données calculables, tout en conservant leur disposition. Le mode édition les réaffiche ; **Afficher les widgets indisponibles** mémorise le choix par tableau. Le widget Qualité devient un résumé compact et ses libellés sont en français. Les observations de présentation du CSV restent consultables dans **Détails des contrôles** et **Qualité du relevé**, sans bandeau permanent. Une réception réellement partielle, un problème d’identifiants ou de contexte reste signalé.

Les nouvelles collectes enregistrent les cellules divergentes dans un **diagnostic local dédié** : valeurs GLPI et CSV, ticket, colonnes, premier écart et codes Unicode. **Qualité du relevé → Voir les cellules divergentes / Exporter le diagnostic des écarts** permet de l’examiner ou de l’enregistrer en JSON. Ce fichier contient des données métier ; le journal général reste sans contenu de cellule. Les limites de capture et les contrôles conservés sont décrits dans les [notes 3.1.1](RELEASE-3.1.1.md).

### Interface et sections introduites en 3.1.0

La version **3.1.0** réorganise l’interface suivant les principes de Domenia 2 : navigation dépliable ou réduite en rail, thèmes clair/sombre, surfaces mieux hiérarchisées, tableaux lisibles et animations désactivables. Les tickets n’affichent plus de `null` parasite et leurs identifiants restent entiers sur une ligne. Le dashboard dispose de **sections persistantes**, même vides, avec titre, description, couleur et visibilité ; widgets et sections se déplacent à la souris ou au clavier, avec redimensionnement visuel et annulation.

Les états de **réception**, d’**identité de l’échantillon** et de **concordance des valeurs** sont désormais séparés : toutes les lignes peuvent avoir été reçues alors que des valeurs restent à vérifier. Les équivalences HTML/CSV de texte riche exigent une version explicitement reconnue et une preuve issue de la cellule GLPI qui les explique exactement. Les données d’origine, les contrôles C1 et les réserves restantes sont conservés. Voir les [notes 3.1.0](RELEASE-3.1.0.md) pour les conditions et la validation du commit livré.

### Migration et corrections précédentes

La version **3.0.2** corrige une régression d’usage par rapport à la version 2.0 : un CSV déjà téléchargé et lu correctement pouvait rester inutilisable dans l’application parce que certaines valeurs différaient de leur affichage HTML. Lorsque les identifiants de l’échantillon correspondent, les lignes sont désormais disponibles pour le relevé, Excel, les dashboards et les villes, avec l’état **À vérifier** si des écarts subsistent. Les contrôles de périmètre restent actifs et le CSV natif reste intact. La lecture des demandeurs multiples et des textes GLPI abrégés par `(...)` est également corrigée. Les [notes 3.0.2](RELEASE-3.0.2.md) précisent les conditions et les vérifications restantes.

Les corrections de profils hérités de la version 2.0, de fermeture après panne WebView2 et de reconstruction depuis les sources DEV restent décrites dans les [notes historiques 3.0.1](RELEASE-3.0.1.md).

- Interface locale dans WebView2 : navigation, thèmes, densité, zoom, formulaires, tableaux paginés et dialogues utilisent les modules web du dépôt. Les opérations autorisées sont exposées par un pont C# fermé, avec annulation et événements d’état.
- Paquet autonome avec runtime fixe Microsoft, contrôlé par une empreinte du CAB et les 257 empreintes de ses fichiers. La compilation peut utiliser exclusivement le SDK et les paquets NuGet déjà présents dans la VM hors ligne.
- Tests séparés pour les moteurs C#, leurs opérations exposées aux pages, les interactions web et le vrai hôte Windows. Après une mise à jour, le démarrage de l’application n’est confirmé qu’après l’initialisation et le premier affichage de l’interface.

Les fonctions métier de la version précédente sont raccordées aux nouvelles pages ; leur couverture et leurs limites sont détaillées dans le suivi des 200 points :

- Profils complets par installation GLPI, collectes groupées avec bilan autonome par recherche, délais séparés, contrôle d’espace libre et reprise de pagination après vérification des pages conservées. La reconnexion SSO ou réseau est bornée et refuse un périmètre différent.
- Assistant de correspondance avec aperçu brut/interprété, conventions de nombres et de dates, fuseau, séparateurs multiples et dictionnaires propres à la source. Changements de colonnes détectés, propositions de renommage soumises à validation, panier persistant et lecture universelle des cellules par F2.
- Analyses longitudinales : périodes sans observation, mouvements, transferts, cohortes, incertitude des durées par statut, scénarios de stock et anomalies. Cartes locales reliées aux widgets, taux par effectifs datés et mini-historiques. Exports PNG/PDF avec cartouche et rapport HTML complet autonome.
- Tâches, attentes, validations, relations et documents structurés à partir des seules informations lues. Lecture restaurée par ticket, briefing de session, enrichissement ciblé et brouillons de suivis. Les affectations, suivis et tâches peuvent être préparés puis confirmés individuellement dans les formulaires GLPI reconnus, avec reçu et relecture.
- Calendriers de présence et capacités par demi-journée, estimations par catégorie, hiérarchie jusqu’au bâtiment, horaires des sites, états des tournées et répartition sur plusieurs jours. Adaptateurs facultatifs OSRM et Open-Meteo, avec choix du service et consentement explicite à l’envoi des coordonnées.
- Horaires fixes multiples, recettes conditionnelles, alertes de variation et de fraîcheur, résolution motivée, import avec différences détaillées et arbitrage des conflits. Assistant de requêtes et de synthèse local ou raccordé à un fournisseur choisi, avec aperçu et références contrôlées.
- Concentration F11, navigation personnalisable, palettes de couleurs adaptées, placement sur un moniteur disponible, diagnostic relisible et mise à jour vérifiée avec sauvegarde et retour arrière.

Le [suivi des 200 points](Suivi-200-ameliorations.md) indique le code livré et les prérequis restants. La validation du portail/SSO et du matériel de l’entreprise nécessite cet environnement ; la signature de confiance de l’EXE nécessite un certificat de l’éditeur. Aucun de ces deux prérequis n’est présenté comme accompli par les tests synthétiques.

## Notes de version détaillées des versions 3.x

- [Notes de version 3.5.0](RELEASE-3.5.0.md)
- [Notes de version 3.4.1](RELEASE-3.4.1.md)
- [Notes de version 3.4.0](RELEASE-3.4.0.md)
- [Notes de version 3.3.4](RELEASE-3.3.4.md)
- [Notes de version 3.3.3](RELEASE-3.3.3.md)
- [Notes de version 3.3.2](RELEASE-3.3.2.md)
- [Notes de version 3.3.1](RELEASE-3.3.1.md)
- [Notes de version 3.3.0](RELEASE-3.3.0.md)
- [Notes de version 3.2.2](RELEASE-3.2.2.md)
- [Notes de version 3.2.1](RELEASE-3.2.1.md)
- [Notes de version 3.2.0](RELEASE-3.2.0.md)
- [Notes de version 3.1.1](RELEASE-3.1.1.md)
- [Notes de version 3.1.0](RELEASE-3.1.0.md)
- [Historique — version 3.0.2](RELEASE-3.0.2.md)
- [Historique — version 3.0.1](RELEASE-3.0.1.md)
- [Migration initiale vers WebView2 — version 3.0.0](RELEASE-3.0.0.md)
