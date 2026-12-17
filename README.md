# GLPI-AIPilot · Windows x64

![Logo GLPI Pilot](web/brand/glpi-pilot-logo.png)

GLPI-AIPilot est une application Windows x64 pour les équipes qui travaillent dans un portail GLPI accessible par navigateur et SSO. Elle réunit la recherche dans l’historique des tickets, la collecte des fiches, le pilotage (tableaux de bord, calendrier, cartes, tournées) et un agent local qui interroge GLPI en direct avec la session de la personne connectée, cite ses sources et prépare les modifications avec aperçu et confirmation.

Un seul programme, `GLPI-Pilot.exe`, propose trois profils : Utilisateur, Technicien et Administrateur. Aucun accès API ni accès direct à la base de GLPI n’est nécessaire. Le modèle de langue s’installe à part et les traitements restent sur le poste.

## Télécharger le pack

[Guide des changements et essais manuels](docs/RELEASE-5.9.7.md) · [État des 120 demandes](docs/Etat-5.9.5.md)

**5.9.7 privée pour essai manuel.** Le ZIP contient le composant privé KBZA. Utiliser un dossier neuf sur un poste d’essai, hors production. La qualification Windows de cet assemblage reste à faire. Ne pas redistribuer.

**[Télécharger GLPI Pilot pour Windows x64 (.zip)](https://github.com/M4D135/GLPI-Pilot/releases/latest/download/GLPI-Pilot_PROD-LIGHT_Windows-x64.zip)**

Ce lien télécharge le pack PROD-LIGHT de la dernière version publiée. Pour vérifier le téléchargement, comparez son SHA-256 à celui indiqué dans le fichier d’empreintes. [Empreinte SHA-256](https://github.com/M4D135/GLPI-Pilot/releases/latest/download/SHA256SUMS.txt) · [Version et notes de publication](https://github.com/M4D135/GLPI-Pilot/releases/latest).

| Pack | Pour qui | Contenu à la racine |
| --- | --- | --- |
| **PROD-LIGHT — Windows x64** | Utiliser le logiciel | `GLPI-Pilot.exe` + `wad/` sans `wad/runtime/` |
| **WebView2 du Socle** (dépôt [socle-windows](https://github.com/M4D135/socle-windows/releases), commun aux outils) | Seulement sur un poste sans WebView2 Evergreen | Runtime Microsoft fixe 156.0.4314.42 x64 ; GLPI Pilot propose de le choisir au démarrage, ou l’installe dans Réglages · Composants |

Extraire la v5 dans un nouveau dossier pour une première installation manuelle. Le profil et les données de travail du compte Windows sont conservés.

Extraire **tout le ZIP** dans un dossier local puis ouvrir **GLPI-Pilot.exe**. Garder `wad` à côté. Aucun Python, Node.js, .NET ou installateur à ajouter. Le pack utilise le runtime WebView2 Evergreen installé sur Windows ; s’il manque, GLPI Pilot propose au démarrage de choisir le ZIP WebView2 du [Socle Windows](https://github.com/M4D135/socle-windows/releases), vérifié par son empreinte puis installé hors du dossier de l’application, donc conservé par les mises à jour. Un poste installé avec un ancien pack complet (antérieur à 3.14.0) passe au pack allégé par l’assistant de mise à jour dès qu’Evergreen ou ce runtime est présent. **Edge ou Chrome reste nécessaire pour la connexion au portail GLPI et son SSO.** Pour les sources et les tests, télécharger **Source code (zip)** sur la page de la release ou cloner le dépôt au tag de la version pour reconstruire les exécutables.

| Emplacement dans le pack | Rôle |
| --- | --- |
| `GLPI-Pilot.exe` | Application C# autonome, bibliothèques .NET et chargeur natif WebView2 intégrés |
| **Profil Administrateur** | Maintenance SQLite, préparation PostgreSQL et aperçu des vues Technicien et Utilisateur dans le même programme |
| `wad/web/` | Pages locales, styles, modules JavaScript et ressources visuelles |
| `wad/.playwright/` | Pilote Windows de la connexion au navigateur GLPI |
| `wad/docs/`, `wad/support/`, `wad/licenses/` | Guides, diagnostics et licences des composants |
| `wad/version.json`, `wad/SHA256SUMS.txt` | Version, provenance, dépendances et inventaire d’intégrité |

Le ZIP inclut BGE-M3 et OpenCode. Les modèles de conversation se téléchargent séparément. L’application fonctionne aussi sans modèle de langue.

## Démarrer en cinq minutes

1. Extraire intégralement le ZIP **PROD-LIGHT** dans un nouveau dossier local. Garder `wad` à côté de `GLPI-Pilot.exe`. Le profil et le cache des versions précédentes restent au même emplacement.
2. Ouvrir `GLPI-Pilot.exe`. Si le runtime WebView2 Evergreen manque, l’application propose de choisir le ZIP WebView2 du [Socle Windows](https://github.com/M4D135/socle-windows/releases). Le profil **Utilisateur** ouvre directement la conversation d’assistance. Le profil **Technicien** donne accès aux recherches en direct, à la bibliothèque, à la collecte et aux interventions ; le profil **Administrateur** y ajoute les opérations de maintenance.
3. Se connecter à GLPI. En profil Technicien, renseigner dans **Données** l’adresse complète de la recherche GLPI, filtres compris, et choisir Edge ou Chrome. Dans **Assistant**, espace du menu principal, **GLPI en direct** puis **Se connecter à GLPI** ouvrent la session configurée. En profil Utilisateur, le bouton **Se connecter à GLPI** ouvre le portail d’assistance et attend le retour du SSO. La personne actionne elle-même les formulaires et le bouton de connexion.
4. Ajouter un modèle de langue. Dans **Réglages › Assistant**, le modèle marqué **Conseillé pour ce poste** se télécharge en un clic, avec la recherche par le sens. Sans accès à Hugging Face, **Importer le pack LLM…** prend le [pack LLM Qwen3.5-2B](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.7.0/GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip) de la 5.7.0, ou un ZIP qui ne contient que les poids d’un modèle du catalogue. Chaque import vérifie l’empreinte des poids et les installe dans les données locales (voir [Modèles locaux](#modèles-locaux)).
5. Poser une question dans **Assistant**, comme à un collègue : « jarrive pu a me connecté au vpn ». La réponse s’écrit à partir des tickets résolus et chaque pastille mène au passage exact de sa source. « Recherche les tickets clos dont le titre contient Imprimante. » reste une demande à GLPI. **Ce que j’ai fait** montre les étapes et leurs filtres.

Le [guide de la v5](docs/RELEASE-5.0.0.md) détaille ces étapes. La collecte des fiches et la configuration d’équipe sont décrites plus bas dans [Premier réglage, puis un clic](#premier-réglage-puis-un-clic).

La **5.7.0** intègre **BGE-M3 et OpenCode** dans le parcours de l’assistant local : leur disponibilité est visible dans la conversation et les réglages, puis chaque réponse indique leur utilisation réelle. OpenCode activé intervient sur les questions compatibles avec le modèle en mode Rapide, Équilibré comme Approfondi. [Notes 5.7.0](docs/RELEASE-5.7.0.md). Le correctif de recherche filtrée au démarrage de la [5.6.2](docs/RELEASE-5.6.2.md) est conservé.

Elle ajoute aussi une **bibliothèque documentaire locale** : import de **DOCX, PDF, MD, TXT et XLSX**, analyse par le modèle, embeddings BGE et réponses reliées aux passages d’origine. Les documents peuvent servir sans collecte GLPI préalable ; OpenCode peut les rechercher et les lire. Préparation progressive, arrêt et reprise, exclusion et retrait sont disponibles dans l’assistant. [Utiliser les documents](docs/Documents-assistant.md).

## Ce que fait l’application

Le profil est choisi pour le compte Windows, dans les limites du profil attribué au poste. Les droits du compte connecté dans GLPI s’appliquent aux lectures et aux actions du portail.

### Utilisateur

- Ouvre directement la conversation d’assistance. La personne décrit un incident, par exemple « Mon imprimante ne fonctionne plus ».
- L’agent consulte d’abord les articles publiés de la FAQ native, puis les solutions de tickets explicitement publiques dont le contenu peut être revérifié en direct.
- En l’absence de solution corroborée, la conversation propose un brouillon de ticket fondé sur la description. La personne relit le titre et la description, demande l’aperçu GLPI, puis confirme : le formulaire natif est envoyé une fois. Quand GLPI permet de relire la fiche, l’application indique son numéro.
- Le portail est consulté avec les droits du demandeur.

### Technicien

- **Assistant** : une question écrite comme elle vient, une réponse rédigée à partir des tickets résolus et des fiches intégrées, avec ses sources, en direct comme hors connexion ; recherches en direct, lecture des fiches, préparation de suivis, tâches, solutions et changements de priorité, de statut ou d’affectation. Sans modèle de langue, les solutions documentées des fiches conservées sont citées mot pour mot. Les précédents internes autorisés sont consultables.
- **Actualisation** · GLPI Live collecte la recherche courante avec ses filtres. Pour lire tous les statuts, choisissez explicitement **Données → Actualiser tout l’historique**. Le journal indique les pages et le nombre de tickets lus.
- **Recherche dans l’historique** : **Données → Actualiser tout l’historique** charge tous les statuts visibles dans les entités actives, hors corbeille. **Chercher dans les fiches** étend la recherche aux contenus déjà collectés, notamment aux solutions.
- **Collecte des fiches** : collecte maître de l’historique complet, réglage **Grand volume**, reprise d’un passage avec son périmètre d’origine et bilan des fiches examinées et confirmées.
- **Bibliothèque** : cache SQLite local des tickets, recherche des précédents résolus avec citations exactes, **Ctrl+K** pour retrouver tickets, écrans et actions.
- **Tickets et travail personnel** : file ordonnée, notes, checklists, rappels locaux, jusqu’à 12 onglets de tickets, identité personnelle avec **C’est moi**.
- **Interventions** : calendrier jour, semaine, ressources, mois ou agenda, récurrences, contrôle des conflits, exports ICS et fiches imprimables.
- **Carte et tournées** : carte intégrée des tickets, sites et visites prévues, tournées datées et répartition sur plusieurs jours et techniciens.
- **Pilotage** : météo du stock, tableaux de bord composables, indicateurs, atelier de requêtes (80 modèles, sans SQL ni script arbitraire), alertes et qualité du relevé.
- **Sources** : import CSV, TSV, TXT, XLSX et XLSM, simulation isolée et démonstration fictive complète.
- **Partage facultatif** entre postes par dossier réseau ou serveur PostgreSQL.

### Administrateur

- Toutes les fonctions du profil Technicien.
- Maintenance SQLite et préparation PostgreSQL.
- Aperçu des vues Technicien et Utilisateur dans le sélecteur de profil.
- **Profil du poste**, avec l’application lancée avec élévation, pour attribuer le profil. Pour un déploiement administré, la valeur chaîne `Profile` dans `HKLM\SOFTWARE\GLPI-AIPilot` accepte `user`, `tech` ou `admin`. Une valeur chaîne portant le SID du compte dans la sous-clé `Profiles` est prioritaire pour ce compte. Relancer l’application après un changement externe de stratégie.
- **Mise à jour et retour arrière** : vérification du pack, sauvegarde complète et restauration après un échec. Diffusion par dossier réseau possible.

## L’agent GLPI

**Depuis la 5.9.3**, en chat technique et en direct, si OpenCode termine un diagnostic sans consulter les tickets et sans autre preuve qu’une conversation, l’application recherche elle-même le sujet dans GLPI. Ouvrez **Ce que j’ai fait** pour voir les recherches par titre et les fiches lues. Le reclassement de souvenirs ne prouve pas qu’un ticket a été lu.

**Depuis la 5.9.2**, vous pouvez changer de rubrique pendant une recherche puis revenir dans **Assistant**. Le fil conserve la question et la réponse, en direct et hors connexion. **Arrêter** interrompt la question. Un changement de contexte ou le verrouillage de Windows peut aussi l’interrompre. Certaines opérations attendent que le moteur ait fini.

Le reclasseur peut trier les sources pendant qu’OpenCode garde son modèle chargé. S’il est activé, la réponse indique **Non sollicité** quand aucune source n’a nécessité ce tri, **Utilisé** quand il a rendu des scores ou **Repli** si la recherche a dû conserver son ordre initial.

Depuis la version 5.4.0, l’agent répond dans **Assistant**, un espace du menu principal : une conversation en fil, que l’on poursuit sans rien cocher, que **Arrêter** interrompt et que **Nouvelle conversation** remet à zéro. Chaque réponse cite ses sources sous le texte, avec le passage surligné, **Lire la fiche** et **Ouvrir dans GLPI**. Les réglages sont dans **Réglages › Assistant**. Voir les [notes 5.4.0](docs/RELEASE-5.4.0.md). Depuis la version 5.4.1, une salutation ou un remerciement reçoit une réponse sans recherche et aucun ticket sans rapport avec la question n’est montré. Voir les [notes 5.4.1](docs/RELEASE-5.4.1.md).

Depuis la version 5.5.0, un problème à résoudre reçoit une réponse rédigée. Le modèle local comprend la demande, même mal écrite ; l’application cherche dans les tickets résolus par les mots et par le sens ; le modèle écrit les étapes utiles, chacune reliée au passage de son ticket. 213 fiches générales complètent les tickets. Une suite comme « c’est une HP » ou « ça n’a pas suffi » reste sur le même problème. Quand aucun ticket n’en parle, l’assistant le dit avant de donner un conseil général. Voir les [notes 5.5.0](docs/RELEASE-5.5.0.md).

Depuis la version 5.6.0, l’assistant dispose d’une **mémoire locale** (consignes, corrections, vocabulaire et retours sur les solutions) : rien n’est retenu sans un clic, tout reste dans un fichier SQLite séparé chiffré par le compte Windows, un filtre refuse les secrets et l’oubli vérifie qu’aucun fragment chiffré ne reste dans le fichier. Voir les [notes 5.6.0](docs/RELEASE-5.6.0.md).

Depuis la **5.7.0**, **BGE-M3** retrouve et classe les sources par proximité de sens, **OpenCode** organise les recherches et les lectures avec le modèle, et le **modèle local** rédige à partir des sources retenues. Ces trois rôles sont visibles dans la conversation et dans **Réglages › Assistant**. La disponibilité sur le poste est distincte du bilan de chaque réponse : BGE n’est indiqué comme utilisé qu’après une comparaison effective, OpenCode après une réponse acceptée. Une indisponibilité, un repli ou une interruption restent visibles. OpenCode 2.4.2 reste un téléchargement vérifié à activer ; une fois activé avec un modèle compatible, il intervient dans les trois modes de raisonnement sur les demandes prises en charge, en direct et sur les fiches conservées. Voir les [notes 5.7.0](docs/RELEASE-5.7.0.md).

L’agent utilise la session SSO de la personne connectée. L’hôte exécute les outils de lecture sous cette session, vérifie les identités des fiches et limite les pages lues par tour. Exemples de demandes :

| Demande | Ce que fait l’agent |
| --- | --- |
| « Recherche les tickets clos dont le titre contient Imprimante. » | Applique les critères dans la recherche native, vérifie le formulaire retourné, rapporte le total et cite la page. |
| « La suite » | Lit la page suivante de la recherche précédente. |
| « Lis le ticket #42 » | Vérifie l’identité de la fiche en direct et extrait les rubriques lisibles. |
| « Cherche une solution pour Aster » | Interroge les solutions indexées, recherche des preuves visibles dans GLPI et peut lire les fiches trouvées en direct. |
| « Quels modules sont disponibles ? » | Lit le menu GLPI du profil. L’agent peut ensuite consulter les pages du module. |
| « Commente le ticket #42 : diagnostic terminé » | Prépare le suivi dans le formulaire GLPI. Le technicien voit le texte, la cible et les changements proposés avant de confirmer l’envoi. |
| « Trouve le ticket dont le titre contient Aster P14, puis ferme-le » | Cherche la cible et propose la modification si la demande désigne une seule fiche vérifiée. Plusieurs résultats demandent une précision. |

L’agent sait également préparer tâches, solutions, changements de priorité, de statut et d’affectation. Les menus et droits du compte ainsi que les champs exposés par la version de GLPI déterminent les possibilités. Une commande ou un filtre invérifiable est signalé à l’écran.

**Rapide**, **Équilibré** et **Approfondi** règlent le budget de calcul et d’exploration des demandes menées étape par étape : une liste, un objet, une vue. Pour résoudre un problème avec OpenCode activé et un modèle compatible, le modèle choisit ses recherches et lectures dans les trois modes. Les gardes propres à OpenCode bornent chaque tour à deux appels d’outil et 60 secondes en Rapide, quatre appels et 90 secondes en Équilibré ou Approfondi, une fois ses processus démarrés. Les listes et commandes natives conservent leurs limites : une opération en Rapide, trois au plus en Équilibré, six en Approfondi. Un plan invalide ou une citation introuvable est redemandé une fois au modèle. Quand la recherche s’arrête sur une limite, la conversation le dit. Un bouton interrompt la tâche en cours. **Hors connexion** interroge les fiches conservées sans appeler GLPI. Avec le modèle local, la réponse est rédigée comme en direct. Sans modèle, la recherche lit les tickets entiers, cite les solutions, demande de préciser une question qui recouvre plusieurs sujets et dit quand aucun ticket ne documente la résolution. Une clôture qui n’explique rien n’est jamais citée.

### Modèles locaux

Dans **Réglages › Assistant › Assistant local › Choisir ou gérer les modèles**, choisissez un seul modèle. Le choix enregistré reste prioritaire tant que ses fichiers sont disponibles.

| Modèle | Téléchargement | RAM estimée | Fichiers |
| --- | ---: | ---: | --- |
| Qwen3.8-4B distillé · Q4_K_M | 2,8 Go | 4,1 Gio | Un GGUF |
| Qwen3.8-9B distillé · Q4_K_M | 5,8 Go | 8,2 Gio | Un GGUF |
| Qwen4-35B-A3B · IQ2_XXS | 21,2 Go | 11,1 Gio | Un GGUF, compression maximale parmi les trois Qwen4 |
| Qwen4-35B-A3B · IQ3_XXS | 25,4 Go | 15 Gio | Un GGUF, compression intermédiaire |
| Qwen4-35B-A3B · GSQ-RCO IQ3_XXS | 37,3 Go | 16,5 Gio | Deux GGUF téléchargés ensemble |

Les trois Qwen4 utilisent le même modèle de base avec des compressions différentes. Les deux nouveaux formats restent à évaluer sur Windows. Les mesures du GSQ-RCO ne permettent pas de prédire leur précision. Prévoyez un SSD. Le conseil automatique reste limité au 4B, au 9B et au GSQ-RCO, selon la mémoire du poste. [Détails du catalogue](docs/Assistant-Modeles-Generation.md).

Chaque modèle se télécharge depuis sa ligne. Les poids viennent de Hugging Face, à une révision fixée dans le catalogue, et leur empreinte SHA-256 est vérifiée avant usage. Le téléchargement se poursuit en arrière-plan pendant que l’on travaille, avec progression, bouton **Interrompre** et reprise à l’endroit où il s’est arrêté. Une connexion sans nouvelles données pendant 90 s s’arrête et reste reprenable. À la fin, le modèle est sélectionné pour les demandes suivantes. On peut donc commencer avec le 2B et passer ensuite à un modèle plus gros.

Depuis la 5.6.1, **Vérifier / réparer** reste disponible même pour le modèle utilisé : il contrôle toute son empreinte et ne retélécharge les poids que si nécessaire. Un fichier incomplet ou dont l’en-tête GGUF est invalide est signalé avec **Réparer**. La nouvelle copie doit être intégralement vérifiée avant le remplacement ; l’ancienne copie utilisateur est conservée à côté sous un nom terminé par `.invalid.<identifiant>`. Le contrôle rapide de l’inventaire porte sur la taille et l’en-tête ; **Vérifier / réparer** permet de vérifier tout le contenu. Les boutons suivent le dernier événement reçu, y compris si un téléchargement s’arrête pendant l’ouverture des réglages. [Notes 5.6.1](docs/RELEASE-5.6.1.md).

La **recherche par le sens** (BGE-M3) prépare les tickets résolus, les fiches et les autres contenus en arrière-plan. Le compteur concerne les tickets résolus. Pendant une mise à jour des modèles, l’indexation se met en pause puis reprend automatiquement, y compris si le téléchargement est interrompu. Les vecteurs déjà calculés restent conservés.

Correctif par rapport à la 5.0.0 : dès qu’un modèle était installé, le bouton de téléchargement n’apparaissait pas pour un autre modèle.

Code : [`web/js/pages/assistant-settings.js`](web/js/pages/assistant-settings.js), [`src/GlpiPilot/Core/RelaisModelCatalog.cs`](src/GlpiPilot/Core/RelaisModelCatalog.cs).

### Banc d’essai

Le **Banc d’essai de l’assistant**, dans **Réglages › Assistant** pour les profils Technicien et Administrateur, rejoue un fichier de questions avec le modèle choisi, dans GLPI en direct (il faut alors une session GLPI ouverte) ou dans la bibliothèque locale, sans appeler GLPI. Il chronomètre chaque étape et juge chaque réponse selon les critères écrits avec la question. Il lit seulement : aucune modification n’est préparée.

Chaque passage produit deux sorties dans les données locales du poste :

- `rapport-a-transmettre.json` et `rapport-a-transmettre.md` : verdicts, durées, outils choisis et compteurs. Ce rapport ne contient aucun texte lu dans GLPI, sauf si l’option **Inclure le texte des réponses et des sources dans le rapport à transmettre** est cochée ; adresses, liens et numéros de téléphone y sont alors masqués. Il reprend le texte des questions qui ne sont pas marquées confidentielles.
- `journal-complet-PRIVE.jsonl` : réponses, sources et textes lus dans GLPI. Ce journal reste sur le poste.

Depuis la version 5.2.0, le banc génère aussi ses questions depuis les tickets résolus de la bibliothèque, mesure les temps réels du moteur (chargement, lecture du prompt, génération) et permet d’essayer un réglage du moteur le temps d’un passage.

Le format des questions et la procédure sont décrits dans la [notice du banc d’essai](docs/Banc-Relais.md). Code : [`src/GlpiPilot/Core/RelaisBench.cs`](src/GlpiPilot/Core/RelaisBench.cs), [`web/js/pages/relais-bench.js`](web/js/pages/relais-bench.js).

## Confidentialité et sécurité

- **Traitement local.** Les questions et les tickets traités par le modèle restent sur le poste. Le modèle ne reçoit aucun accès direct au navigateur ni à la base de production. La recherche de précédents utilise l’index local et ne contacte aucun modèle distant.
- **Services externes désactivés par défaut.** Les services de routage, météo et génération externe restent désactivés tant qu’aucun fournisseur n’est configuré et autorisé. Le téléchargement d’un modèle contacte Hugging Face ; celui du composant facultatif de l’assistant approfondi contacte GitHub, uniquement à la demande, et vérifie taille et empreinte SHA-256 ; aucun n’envoie de ticket. Aucun contrôle de release n’est lancé automatiquement au démarrage.
- **Écritures confirmées.** Seule une action GLPI préparée puis confirmée explicitement peut écrire dans le portail, selon les droits du compte. Le texte, la cible et les changements proposés sont visibles avant la confirmation, qui envoie le formulaire une seule fois. Un résultat d’envoi ambigu est signalé et n’est jamais relancé automatiquement.
- **Sources vérifiables.** En direct, l’agent vérifie l’identité des fiches et relit dans GLPI les solutions conservées avant de s’en servir. Dans une réponse rédigée, chaque renvoi montre le passage de sa source ; un chemin, une commande, un code ou une valeur que les sources ne contiennent pas est signalé. Le texte reste celui d’un modèle : à vérifier avant d’agir.
- **Données locales.** Les données de travail résident par défaut dans `%LOCALAPPDATA%\GLPI-Pilot`. Même avec le partage entre postes activé, les mots de passe, profils de connexion GLPI/SSO, identité personnelle, notes privées et mémoire de l’assistant (dans un fichier séparé chiffré par le compte Windows) restent locaux. Le diagnostic technique n’inclut ni cellules, ni cookies, ni jetons de la session.

## Matériel

La génération de texte des modèles GGUF utilise llama.cpp sur CPU. Les performances dépendent du processeur, de la mémoire disponible et du réglage sélectionné. Mesures publiées avec la 5.0.0, sur données fictives, pour un plan de recherche suivi d’une réponse avec citation exacte, chargement du modèle compris :

| Poste | Modèle | Réglage | Durée | Pic de mémoire d’un processus |
| --- | --- | --- | --- | --- |
| Ryzen 5 7535U, 11 Gio disponibles, six threads CPU | Qwen3.5-2B | Rapide | 11 s | 1,90 Gio |
| Ryzen 5 7535U, 11 Gio disponibles, six threads CPU | Qwen3.5-9B | Rapide | 43 s | 8,18 Gio |
| MacBook Air M5, 24 Go | Qwen3.8-27B sur CPU | non précisé | 13 min 08 s | non publié |

Le volume du contexte et le matériel influencent la durée. Le petit modèle décisionnel inclus, qui reconnaît sept intentions en français, s’exécute sur le NPU Intel quand le pilote et le matériel le permettent, sinon sur CPU. Dans **Réglages › Assistant**, **Matériel et moteur local** distingue les périphériques détectés du moteur ayant réellement répondu. Voir [Intel AI Boost et mémoire partagée](docs/RELEASE-5.0.0.md#intel-ai-boost-et-mémoire-partagée).

## Fonctions en détail

### Fonctions disponibles dans la version actuelle

#### Interface et relevé

- Thèmes clair, sombre et contraste élevé complets, sélecteur à quatre icônes dans la barre du haut (soleil, lune, contraste, écran « suivre Windows ») et choix « Thème » de Réglages : Suivre Windows, Clair, Sombre ou Contraste élevé. Cinq couleurs d’accent, contraste renforcé et réduction des animations.
- Zoom **75–150 %**, boutons − / 100 % / + et raccourcis ; densité compacte, équilibrée ou confortable, colonnes figées et mémorisation de la fenêtre.
- Navigation par groupes repliables ou réduite en rail, tiroir sur fenêtre étroite, journal repliable, palette **Ctrl+K**, éditeurs de colonnes et de configuration intégrés à la fenêtre. Les commandes restent accessibles au clavier et respectent la réduction des animations de l’application ou du système.
- Recherche, filtres par colonne et tri multiple calculés en C# sur **toutes les lignes chargées**, avec pages d’affichage bornées. Vues nommées mémorisant filtres, recherche, tri et présentation pour la structure du relevé.
- Export complet ou export explicite de la vue filtrée ; import local CSV, TSV, TXT, XLSX et XLSM en simulation complète. Le fichier natif reçu reste intact.

#### Dashboard global et espace personnel

- Dispositions indépendantes, modèles de départ, widgets déplaçables, redimensionnables, duplicables, masquables et verrouillables ; sections persistantes et repliables avec titre, description, couleur et visibilité, y compris lorsqu’elles sont vides.
- Poignées de déplacement et de redimensionnement à la souris ou au clavier, dimensions précises dans le formulaire, édition groupée et annulation/rétablissement. Les dispositions existantes au format 1 sont reprises sans supprimer leurs widgets ni leurs sections repliées.
- Catalogue avec favoris persistants, disponibilité réelle des sondes, filtres communs et par widget, filtres croisés, contextes nommés et comparaison A/B.
- Volumes, actifs, attentes, priorités, échéances, affectations, ancienneté, dates, lieux et couverture des données ; méthodes et effectifs accessibles.
- Cinq plus anciens par groupe ou dix du périmètre, participations des rédacteurs et comparaison avec les attributions ; listes dynamiques ou regroupements par alias explicites.
- Anneaux, jauges, histogrammes, matrices colorées, barres empilées, Pareto, boîtes statistiques, médiane/P90 et nuage âge × échéance.
- Météos de santé du relevé configurables : synthèse, échéances, qualité, localisation. Elles ne représentent pas la météo climatique.
- Courbes et mini-historiques sur archives comparables : identité personnelle, filtres communs et filtres de widget rejoués sur chaque archive, avec ruptures explicites. Export PNG/PDF avec date, filtres et complétude ; bilan CSV/Excel et rapport HTML autonome complet.

#### Techniciens et travail personnel

- Identité personnelle mémorisée, tableaux de bord par technicien, gestion de l’équipe, favoris et objectifs locaux.
- Compétences, territoires, relais, absences, capacité déclarée et estimations de durée. Scénarios de répartition avec explications et comparaison avant/après.
- **Accueil et Tickets** : file ordonnée, sélection depuis le relevé, notes, checklists, modèles, rappels locaux, report et passation, dans des espaces intégrés.
- Jusqu’à 12 onglets de tickets, épingles et sections préférées ; chronologie du traitement, filtres et recherche, changements observés entre deux lectures.
- Cache de lecture facultatif, explicitement daté ; rapprochements locaux entre tickets et solutions réellement lues, avec leurs références.

#### Villes, sites et tournées

- Plusieurs termes pour une ville : `NV ; Nord ; Nordville = Nordville`. Reconnaissance des mots entiers, accents et noms composés ; une ambiguïté reste visible.
- Régions, départements, secteurs, hiérarchie libre, sites et bâtiments ; adresses et coordonnées facultatives, priorités des sources, conditions et exclusions des règles, simulateur avec termes surlignés et preuves.
- File des lieux à vérifier, corrections locales par installation et identifiant unique ; import CSV du référentiel avec comparatif avant application.
- Colonnes enrichies, indicateurs de couverture et répartitions par ville/site/territoire.
- Initialisation facultative par `wad/sites.csv`, avec termes de détection, communes, adresses et coordonnées. Enrichissement des champs manquants sans écraser les corrections locales.
- **Terrain** : carte intégrée Leaflet des tickets, sites et visites prévues, sélection de tickets et création explicite de tournées. Rues OpenStreetMap par défaut, y compris en simulation ; repli local hors ligne, sans navigateur externe.
- Tableau des sites avec stock actif, zéros, inconnus, préconisations configurables et copie de tous les identifiants du périmètre.
- Tournées datées à partir d’un panier explicite, états et historique motivé, départ/retour, durées, calendriers de sites et étapes verrouillées. Répartition sur plusieurs jours et techniciens selon compétences, absences, plages de présence et budgets du matin et de l’après-midi ; les capacités inconnues restent exclues de la proposition.
- Rapprochement avec un nouveau relevé, reconstruction explicite des étapes, briefing HTML imprimable et calendrier ICS. Les trajets sont saisis ou indicatifs par défaut. Un service OSRM compatible peut fournir distances et durées routières après configuration et consentement ; sa provenance et sa date restent visibles.

#### Atelier de requêtes

**80 modèles** disponibles, jusqu’à 128 définitions mémorisées. Les modèles manquants peuvent être ajoutés au brouillon sans remplacer les requêtes existantes.

Le constructeur propose expressions imbriquées **ET / OU / NON**, comparaison entre champs, listes et intervalles, paramètres typés, champs calculés d’un catalogue borné, trois niveaux de regroupement, périodes, sommes/moyennes/médianes/percentiles et explication du résultat par ticket. Les résultats alimentent les widgets. Aucune requête SQL ni aucun script arbitraire n’est exécuté.

#### Historique, qualité, alertes et automatisation

- Relevés locaux datés avec provenance, contrôle d’intégrité, règles d’interprétation conservées, protection et rétention paramétrable.
- Comparaison de relevés compatibles : apparitions, absences, champs modifiés, résolutions observées, réouvertures et réaffectations. **Une absence ne signifie pas une résolution.**
- Diagnostic de qualité par colonne : couverture, valeurs illisibles, identifiants répétés, dates incohérentes et accès aux lignes à examiner.
- Alertes locales sur indicateurs et requêtes : seuil, effectif minimal, exigence de complétude, prise en compte et report. Une donnée devenue indisponible ne résout pas une alerte.
- Plusieurs recherches mémorisées et collectes groupées successives. Programmation facultative **pendant que l’application reste ouverte**, plages silencieuses et suspension lorsque la session Windows est verrouillée.
- Journal d’opérations, détection des opérations interrompues, sauvegardes versionnées des réglages et restauration avec aperçu.
- Import de configuration par sections, comparatif et fusion facultative. Identité, SSO, dossiers, zoom, notes personnelles et planification locale restent sur le poste.

### Premier réglage, puis un clic

1. Dans **Données**, renseigner l’adresse complète de la recherche GLPI, filtres compris, puis choisir Edge ou Chrome. Les profils de sources et leurs réglages sont accessibles dans le même espace.
2. Cliquer **Lancer la collecte**. Le navigateur dédié reste réduit ; il s’affiche temporairement lorsqu’une validation SSO visible demande une intervention, puis la collecte reprend discrètement.
3. Vérifier les contrôles de données, puis ouvrir **Tickets**, **Interventions** ou **Pilotage**. Les chiffres utilisent le même relevé.
4. Cliquer **Choisir mon identité** dans le bandeau supérieur ou sur **Accueil**, rechercher son nom et choisir **C’est moi**. Si nécessaire, utiliser **Mon nom n’est pas dans la liste** et recopier le nom présent dans les affectations des tickets. Le référentiel de sites se gère dans **Interventions → Carte → Carte des tickets → Gérer le référentiel**.
5. Réutiliser les sources et réglages enregistrés aux ouvertures suivantes. **Réglages → Seuils, équipes et règles météo** permet d’adapter le pilotage au service.

**Afficher le navigateur** redonne la main à tout moment ; cet affichage manuel reste visible après connexion. L’utilisateur actionne les formulaires, la case « Se souvenir de moi » et le bouton de connexion. Une interface GLPI personnalisée peut demander l’apprentissage initial du tableau ou des sections.

### Tester tout le logiciel avec un fichier local

Choisir **Importer en simulation** sur Accueil, **Importer CSV / Excel** dans Données, ou utiliser **Ctrl+K**. CSV, TSV, TXT, XLSX et XLSM sont acceptés. Pour Excel, choisir la feuille et la ligne d’en-têtes ; un profil compatible peut reprendre la météo, les équipes et les sites du classeur. Les valeurs enregistrées sont lues sans exécuter les macros ni les formules. L’ancien XLS doit être enregistré en XLSX ou CSV.

Tous les espaces et leurs outils utilisent l’extrait importé dans un contexte isolé : fiches, actions simulées, météo, bibliothèque, requêtes, sites, calendrier, tournées, partage simulé et mise à jour virtuelle. Les données absentes du fichier restent signalées comme absentes. Annuler le choix du fichier conserve le travail courant. **Quitter la simulation** retrouve le relevé et le profil habituels. Les rues demandent Internet ; le fond local conserve les repères hors ligne.

Les seuils météo initiaux sont **100/200** pour le stock, **50/100** pour incidents ou demandes et **10/20** par équipe ou catégorie. Le dépassement est strict. Les règles personnalisées, les cartes masquées et leur ordre de priorité restent conservés.

### Calendrier commun et partage entre postes

**Il n’y a pas de séparation Technicien / Chef d’équipe.** Le choix **C’est moi** filtre les tickets et interventions d’une identité déclarée ; il ne crée ni compte, ni mot de passe, ni permission GLPI Pilot.

Le menu propose quatre espaces principaux, avec les deux accès utilitaires en bas :

| Espace | Travail proposé |
| --- | --- |
| **Accueil** | Priorités du périmètre ou de sa file personnelle, alertes et interventions des sept prochains jours |
| **Tickets** | Liste et dossier réunis, filtres cumulables d’équipes et de techniciens, notes, rappels et planification d’une sélection |
| **Interventions** | Calendrier jour, semaine, ressources, mois ou agenda ; carte des rendez-vous et tickets ; tournées conservées |
| **Pilotage** | Météo, stock, attention, équipes, demandes, contribution et notes dans une seule composition |
| **Données** | Collecte GLPI, recherches mémorisées, import CSV/Excel, relevés partagés, qualité, bibliothèque et contributions |
| **Réglages** | Présentation, météo, automatismes, stockage, partage entre postes, mises à jour et diagnostic |

#### Planifier les interventions

Créer une intervention libre ou la préparer depuis un ou plusieurs tickets. Les rendez-vous conservent leurs participants, dates, horaires, site ou adresse, consignes, matériel et rappels. Le calendrier fonctionne même sans relevé chargé. Les absences, réunions et maintenances peuvent y être ajoutées.

Les vues jour, semaine, ressources, mois et agenda lisent les mêmes événements. Déplacement, redimensionnement, annulation et décalage d’un ensemble de rendez-vous utilisent les révisions du moteur. Une récurrence se modifie sur une occurrence, à partir d’une occurrence ou sur la série. Les rendez-vous restent liés à leurs références même lorsqu’un ticket sort du relevé courant.

Les contrôles croisent les rendez-vous, les étapes de tournées, les trajets déclarés, les disponibilités, capacités et ouvertures des sites. Les informations absentes restent inconnues. Une décision de passer outre un conflit est explicite et garde les avertissements visibles. Les créneaux proposés tiennent compte du périmètre de contrôle annoncé ; ils ne constituent pas une réservation GLPI.

Une intervention à plusieurs participants compte une fois ; les heures-technicien comptent la durée de chaque participant. Terminer une intervention ne clôture pas automatiquement ses tickets dans GLPI. Les exports ICS et fiches HTML imprimables permettent de réutiliser le planning. Voir le [guide du calendrier](docs/Calendrier-et-interventions.md).

#### Partager entre sessions et machines — facultatif

Dans **Réglages → Partage entre postes**, choisir :

- **Sur ce poste uniquement** pour conserver le fonctionnement autonome ;
- **Dossier réseau partagé** pour utiliser le même dossier accessible depuis les comptes Windows concernés ;
- **Serveur PostgreSQL** pour une base centrale administrée séparément.

Le dossier réseau contient un registre d’échanges. **Les bases SQLite et les index de lecture restent locaux à chaque poste.** Les droits du dossier sont ceux de Windows ; aucune gestion de comptes applicatifs supplémentaires n’est imposée.

Le partage transmet le calendrier, les ressources, les tournées avec leur identité conservée, les compétences et capacités, la répartition préparée, les sites et termes de détection, les corrections de localisation, les règles météo, tableaux de bord et requêtes. Les relevés recueillis conservent toutes leurs colonnes source ; ils sont disponibles dans **Données → Relevés partagés**. La bibliothèque conserve séparément les fiches et contenus effectivement recueillis.

Chaque poste garde une copie utilisable hors connexion. Les échanges automatiques ont lieu pendant que l’application est ouverte, toutes les cinq minutes par défaut. **Intervalle de synchronisation (minutes)** règle la fréquence de 1 à 1 440 minutes ; décocher **Synchroniser automatiquement** désactive les échanges périodiques. Une édition en cours peut les différer. **Synchroniser** reste disponible pour un passage manuel immédiat. L’état indique la dernière réussite, les éléments en attente et les erreurs. Un conflit conserve les deux versions pour comparaison et décision. Les opérations groupées du calendrier sont transmises comme un ensemble indivisible.

Les mots de passe, profils de connexion GLPI/SSO, identité personnelle, notes privées, rappels personnels et préférences d’affichage restent locaux. Le dossier partagé ne reproduit pas les droits de GLPI : les personnes autorisées à ce dossier peuvent lire ses données communes. Tous les clients d’un même espace doivent utiliser une version compatible **3.5.0 ou ultérieure**. Le [guide de partage](docs/Bibliotheque-et-partage.md) précise la mise en place, les sauvegardes et les limites.

#### Carte, météo et lecture des tickets

**Pilotage partage un même périmètre** entre ses sept sections. Cumuler plusieurs équipes ne compte pas deux fois un ticket commun. Chaque mesure ouvre ses lignes exactes. **Personnaliser la vue** règle les cartes, leurs dimensions et leur ordre ; les compositions existantes sont conservées.

La carte intégrée affiche les tickets localisés et les visites prévues. Les rues OpenStreetMap se chargent par défaut, y compris en simulation ; le fond vectoriel local prend le relais hors connexion. Les lieux inconnus ou sans coordonnées restent visibles dans les listes. Une position de commune est explicitement approximative. Les affectations et visites prévues ne constituent pas une position GPS de la personne.

Les filtres d’équipes dédupliqués et la météo du périmètre introduits en [3.4.1](docs/RELEASE-3.4.1.md) restent en place. Le design inspiré de Domenia v2 renforce les scènes météo : soleil et rayons mobiles, nuages sur deux plans, pluie et ondulations visibles dans les petites cartes. Les widgets et le calendrier reçoivent des médaillons animés, des halos et des reflets, avec des entrées en cascade. Les chiffres et la longueur des barres restent fixes. Les réglages **Expressives / Suivre Windows / Réduites** et la pause hors écran restent disponibles. Assistant, Lectures ciblées et Effectifs des sites restent masqués par défaut.

La pagination réutilise un cache borné des index de lignes, les anciennes lectures de liste sont annulées lorsque le filtre change, et les vues mémorisent leur position. Les chiffres sont calculés depuis le relevé effectivement chargé ; aucune échéance, présence ou donnée absente n’est inventée.

Voir les [notes 3.5.0](docs/RELEASE-3.5.0.md), le [guide actuel](docs/Guide-GLPI-Pilot.html) et le [rapport de vérification](docs/Rapport-verification.txt).

### Fiabilité de l’extraction

Le mode automatique privilégie le CSV **toutes les pages** proposé par GLPI. S’il est indisponible, il peut utiliser une option d’affichage complet existante puis, si autorisé, parcourir la pagination depuis la première page. **Un fichier corrompu ou un export ambigu n’entraîne pas de repli silencieux.**

Le moteur vérifie la recherche, le contexte observable, les totaux, les colonnes et les doublons de pages. Un échantillon de 25 identifiants au maximum et les valeurs des colonnes comparables sont rapprochés du CSV. Un identifiant attendu absent lors du rapprochement initial fait refuser l’import. Lorsque les identifiants correspondent mais que des valeurs diffèrent, le CSV valide est chargé avec `Complete=false` ; les réserves de concordance restent consultables dans **Qualité du relevé**, sans empêcher d’utiliser les données, les exports et les analyses. Aucun écart ni caractère de contrôle C1 n’est effacé pour obtenir une concordance.

Les textes complets présents dans les popups GLPI sont lus seulement lorsque leur structure et leur association au texte visible sont prouvées. Les abréviations non développées ne sont exclues du contrôle de valeur que dans les cas reconnus au préfixe compatible. Le contrôle final du contexte, du total et de l’échantillon reste actif ; une variation ou une vérification devenue indisponible empêche de certifier un relevé complet. Le classeur automatique d’un résultat à contrôler porte `a-verifier` dans son nom ; le CSV natif conserve son nom et ses octets. Un fichier local importé n’est pas certifié comme extraction exhaustive du portail.

La **réception complète** décrit la récupération du fichier au total annoncé, lorsque cette observation existe. Elle ne certifie ni toutes les valeurs ni l’ensemble de la recherche. Les rapprochements d’identifiants et de valeurs portent sur un échantillon. Les anciennes archives dépourvues de ces observations ne reçoivent pas de nouvelle preuve par interprétation de leurs avertissements.

La limite de lignes de l’application peut réduire le volume chargé ; elle ne tronque pas le CSV natif téléchargé. Une annulation ne déclenche pas d’annonce de réussite. Le diagnostic technique distingue les étapes sans inclure les cellules, cookies ou jetons de la session.

### Données et partage

Les données de travail résident par défaut dans `%LOCALAPPDATA%\GLPI-Pilot`, indépendamment du dossier de l’EXE : profil du navigateur, préférences, archives, notes et tournées. La bibliothèque SQLite réside dans le sous-dossier `Library`, ou dans le dossier local choisi dans **Réglages → Partage entre postes**. Les exports vont dans le dossier choisi. Le partage facultatif transmet les données communes par dossier réseau ou PostgreSQL ; les bases et index SQLite restent locaux. La configuration partageable contient les définitions d’équipe et les adresses autorisées, pas la session SSO. La connexion PostgreSQL et son mot de passe restent propres au poste ; leur mémorisation facultative utilise la protection du compte Windows.

Une base centrale est réservée à une équipe autorisée à consulter l’ensemble du corpus qu’elle reçoit. Elle ne reproduit pas automatiquement les permissions GLPI de chaque utilisateur. L’espace d’équipe partage ses propres commentaires et affectations ; publier une contribution ne modifie pas le ticket dans GLPI.

Dans **Mise à jour et retour arrière**, examiner la release officielle, sélectionner un dossier de diffusion réseau contenant le ZIP PROD et `SHA256SUMS.txt`, ou choisir un ZIP local, vérifier le pack puis confirmer son installation. L’assistant contrôle l’archive, son commit et chaque fichier, conserve une sauvegarde complète et exige un démarrage confirmé de l’interface. Après un échec, il restaure l’ancien pack ; si un fichier reste verrouillé, il conserve la sauvegarde et signale la récupération nécessaire. Aucun contrôle de release n’est lancé automatiquement au démarrage.

Le remplacement manuel reste possible : fermer l’application et extraire le nouveau ZIP dans un nouveau dossier. Ne pas mélanger ses fichiers avec un ancien `wad`. Une sauvegarde des préférences existantes précède la première ouverture d’une nouvelle version. Un second lancement rappelle la fenêtre déjà ouverte. Si aucune fenêtre n’apparaît, utiliser `wad/support/DIAGNOSTIC_DEMARRAGE.cmd` ; le dernier journal est `Logs/demarrage-dernier.log` dans les données locales.

## Documentation

- [Guide de la v5 : installation, profils et agent](docs/RELEASE-5.0.0.md)
- [Guide de collecte](docs/Collecte-des-tickets.md)
- [Notice du banc d’essai de l’assistant](docs/Banc-Relais.md)
- [Journal d’essai de l’assistant et protocole d’analyse](docs/JOURNAL-ASSISTANT.md)
- [Mise en service de l’assistant sur le portable Intel](docs/chantier-5.9/MISE-EN-SERVICE-PORTABLE.md)
- [Assistant · Lot qualité du 15 décembre 2026](docs/chantier-5.9/LOT-QUALITE-20261215.md)
- [Guide technicien 3.13.6 (PDF)](DOC/GLPI-Pilot-3.13.6-Guide-technicien.pdf) · [Word](DOC/GLPI-Pilot-3.13.6-Guide-technicien.docx) : suivre ses tickets et préparer ses interventions au quotidien.
- [Guide administrateur 3.13.6 (PDF)](DOC/GLPI-Pilot-3.13.6-Guide-administrateur.pdf) · [Word](DOC/GLPI-Pilot-3.13.6-Guide-administrateur.docx) : installation, configuration d’équipe, collecte, partage, sécurité, mises à jour et diagnostic. Sources et méthode dans `guides/`.
- [Guide utilisateur](docs/Guide-GLPI-Pilot.html)
- [Diffusion réseau, patchs de sites et administration](docs/Diffusion-et-administration.txt)
- [Calendrier et interventions](docs/Calendrier-et-interventions.md)
- [Bibliothèque, résolution, base locale et partage central](docs/Bibliotheque-et-partage.md)
- [Architecture et contrat des opérations WebView](docs/WebView-contract.md)
- [Compilation, caches hors ligne et chaîne Windows](docs/GitHub-et-compilation.txt)
- [Dashboards, indicateurs et extraction](docs/Dashboards-et-extraction.md)
- [Travail personnel, tickets et techniciens](docs/Travail-personnel-et-techniciens.md)
- [Requêtes, villes, sites et tournées](docs/Requetes-villes-tournees.md)
- [Historique, qualité et automatisation](docs/Historique-qualite-automatisation.md)
- [Protocole et résultats de vérification](docs/Rapport-verification.txt)
- [Suivi des 200 améliorations : couverture et reste à réaliser](docs/Suivi-200-ameliorations.md)
- [Historique des versions](docs/Historique-des-versions.md)

## Développer et vérifier

Projet **C# .NET 10, WinForms et WebView2**. L’hôte C# assure les calculs, la pagination, les validations, la persistance et les accès au navigateur. L’interface locale HTML/CSS/JavaScript se trouve dans `web/` ; elle n’a besoin d’aucun site hébergé et aucune chaîne npm n’est nécessaire pour construire le produit. Le SDK WebView2 est épinglé à `1.0.4258.31`, le runtime fixe à `154.0.4258.62` et Playwright à `1.63.0`. Le modèle de migration est documenté dans le [contrat WebView](docs/WebView-contract.md).

### Construction hors ligne

Dans une VM Windows, avec PowerShell 7.2 ou ultérieur, depuis la racine des sources, avec les chemins du laboratoire décrits dans [REPRISE.md de Domenia 2](https://github.com/M4D135/domenia-d120/blob/master/v2/REPRISE.md) :

```powershell
$env:DOTNET_CLI_HOME = 'C:\DomeniaDev\dotnet-home'
$env:NUGET_PACKAGES = 'C:\DomeniaDev\nuget-packages'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

.\build.ps1 `
  -DotNetPath 'C:\DomeniaDev\dotnet\dotnet.exe' `
  -NuGetOfflineSource 'C:\DomeniaDev\cache\nuget' `
  -RuntimePath 'C:\DomeniaDev\cache\webview2\runtime' `
  -OutputDirectory 'C:\DomeniaDev\builds\glpi-pilot-3.3.2'
```

Le runtime doit être déjà extrait et tous les paquets nécessaires présents dans le cache NuGet. Une dépendance absente arrête la compilation ; aucun téléchargement de secours n’est tenté. Le script refuse d’écraser une distribution existante. La VM de référence dispose de Windows 11, 4 vCPU et 8 Go.

### Préparation connectée

Sur une machine Windows autorisée à télécharger les dépendances :

```powershell
$runtime = .\build-tools\Get-WebView2Runtime.ps1 `
  -CacheDirectory 'C:\GLPI-BuildCache\webview2'

.\build.ps1 -RuntimePath $runtime -AllowOnlineRestore `
  -OutputDirectory '.\artifacts\release-3.3.2'
```

`Get-WebView2Runtime.ps1` utilise uniquement l’URL Microsoft épinglée et vérifie le CAB et chaque fichier extrait. `build.ps1` ne télécharge jamais le runtime. L’accès NuGet en ligne nécessite `-AllowOnlineRestore` ; il est incompatible avec `-NuGetOfflineSource`.

### Contrôles et CI

Le [workflow Windows et PostgreSQL](.github/workflows/windows.yml) vérifie les moteurs C#, les pages branchées aux vrais services, les parcours navigateur synthétiques, puis les packs et le vrai hôte WinForms/WebView2. Un job distinct vérifie la synchronisation contre un vrai serveur PostgreSQL 17 temporaire. La promotion en Release n’utilise que les archives d’un run dont tous les jobs requis ont réussi. Les suites de contrôle sont décrites dans [tests/README.md](tests/README.md) ; les commandes, caches et prérequis dans [GitHub et compilation](docs/GitHub-et-compilation.txt).

Une compilation croisée ne prouve pas le fonctionnement de l’EXE sous Windows. Les résultats définitifs sont les journaux du [workflow associé au commit livré](https://github.com/M4D135/GLPI-Pilot/actions/workflows/windows.yml). Le portail d’entreprise et son SSO réel restent à confirmer dans cet environnement.

## Limites explicites

Les données absentes restent indisponibles. Les dates sont calendaires ; un stock ou une estimation ne mesure pas la productivité d’un technicien. Les analyses historiques décrivent des observations et leurs incertitudes : une disparition n’est pas une résolution, une projection n’est pas un engagement de résultat.

Les notes personnelles, tournées, corrections et scénarios existants restent locaux. Les contributions créées dans l’espace d’équipe et les configurations ou statistiques qui y sont publiées se synchronisent lorsque le central est activé. Seule une action GLPI préparée dans l’assistant dédié puis confirmée explicitement peut écrire dans le portail, selon les droits du compte. Un résultat d’envoi ambigu est signalé et n’est jamais relancé automatiquement.

Les services de routage, météo et génération externe sont désactivés tant qu’aucun fournisseur n’est configuré et autorisé. Le mode local de l’assistant de synthèse d’origine repose sur des règles explicites et une synthèse extractive ; il n’est pas un modèle généraliste exécuté hors ligne. L’agent GLPI est distinct : il utilise un modèle de langue local, décrit dans [Modèles locaux](#modèles-locaux). Une réponse externe doit respecter le schéma borné et citer des références présentes dans le contexte ; sa pertinence doit être relue avant usage.

Les packs conservent commit et empreintes. La chaîne Authenticode est prête, mais aucun certificat de confiance n’a été fourni pour cette livraison : les empreintes ne constituent pas une signature d’éditeur. Le comportement du portail privé, de son SSO et des configurations physiques de plusieurs écrans reste à vérifier sur les postes concernés. Outil indépendant, sans affiliation au projet GLPI.

## Historique des versions

Les notes de toutes les versions précédentes, de la 5.0.0 aux 3.x, sont regroupées dans [Historique des versions](docs/Historique-des-versions.md).
