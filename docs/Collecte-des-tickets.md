# Collecte des tickets et bibliothèque transférable

## Le parcours quotidien

Dans **Données**, ouvrir **Préparer la collecte pour Relais**. Vérifier que **Source des tickets** indique **Historique complet GLPI**, puis cliquer sur **Prévisualiser le périmètre**. La commande **Exporter la recherche affichée** conserve les filtres du tableau GLPI et peut donc omettre les anciens tickets.

**Mettre à jour** lit l'index des tickets autorisés de l'installation courante, tous statuts lorsque ce périmètre est effectivement confirmé. Le premier passage récupère les contenus manquants ; les passages suivants conservent les contenus complets et confirmés dont la date de modification fiable est inchangée. Une date absente, ambiguë, un contenu incomplet ou un changement de lecteur peuvent nécessiter une relecture. L'index peut être relu : « différentiel » concerne les contenus, pas une absence de requêtes pour découvrir les changements.

Après une actualisation réussie de l’historique, GLPI Pilot conserve sur le poste les lignes, les colonnes et le périmètre constatés. Au redémarrage, la recherche retrouve aussi les tickets clos. Les grands relevés sont enregistrés par blocs compressés. Un changement d’entité ou de liste de tickets remplace le périmètre consultable dans ce cache.

Configurer le fuseau et le format des dates source dans les réglages de bibliothèque. Un horodatage inexploitable ne permet pas de certifier qu'un ticket n'a pas changé. La confirmation finale contrôle à nouveau les dates et le périmètre ; un résultat partiel n'efface pas une ancienne copie complète et une absence ne devient jamais une suppression automatique.

Une copie complète et confirmée dont le jeton GLPI reste identique est réutilisée sans limite d’âge, en lecture live automatique comme pendant une collecte globale ou ciblée. L’ancien seuil de sept jours ne déclenche plus de relecture. La collecte lit toujours l’index pour repérer les changements, puis conserve les détails inchangés et leurs dates de lecture ; les fiches absentes, modifiées, incomplètes ou sans version comparable restent à lire. Une relecture forcée demeure une action explicite distincte.

Cette règle s’appuie sur le repère de modification effectivement fourni par GLPI. Une modification que le portail ne répercute pas dans ce repère ne peut pas être déduite de la seule comparaison de dates ; **Relire tous les contenus** reste disponible pour une vérification volontaire.

Dans les réglages de la collecte, activer **Tous les onglets des tickets** puis enregistrer le réglage avant un passage global. Le lecteur ajoute les onglets accessibles de coûts, statistiques, projets, problèmes, changements, articles de la base de connaissances et la vue **Tous** lorsque le profil GLPI les affiche. Le rapport indique la couverture obtenue. La reprise conserve le choix du passage initial.

Lorsque la version GLPI reste identique, la première lecture complète de ces onglets enrichit la fiche si elle retrouve aussi le contenu précédemment enregistré. Une lecture ultérieure peut réutiliser cette fiche pour une recherche de solutions ou un nouveau passage. Des contenus contradictoires restent visibles dans les conflits de la bibliothèque.

## Pause, arrêt et reprise

**Pause** ou **Arrêter** annulent les nouvelles lectures et conservent les contenus déjà validés dans SQLite, ainsi que le journal de reprise. Une demande cible la session de collecte affichée : un ancien bouton ne peut pas arrêter une session différente.

**Reprendre** réutilise le même journal, vérifie le contexte et revalide l'index. Une fiche déjà enregistrée mais non encore confirmée peut être confirmée à partir de sa preuve exacte, sans télécharger son contenu à nouveau. Les tickets nouveaux ou modifiés rejoignent le travail nécessaire. Les erreurs peuvent être reprises de manière ciblée, sans élargir une sélection à toute la base.

Une pause ou un arrêt manuel suspend également le planificateur jusqu'à une reprise explicite. Après un arrêt inattendu du logiciel, le point de reprise devient interrompu et demande une décision manuelle. Fermer le panneau ou naviguer pendant sa requête peut interrompre la collecte : la progression enregistrée reste récupérable, mais ce fonctionnement n'est pas un service Windows autonome.

Ne pas copier le fichier SQLite ouvert pour transférer une bibliothèque. Utiliser le transfert dédié ci-dessous.

## Fréquence et charge

La programmation est désactivée par défaut. Pour l'activer, confirmer que ce poste est le collecteur désigné. GLPI Pilot doit rester ouvert, disponible et hors d'une édition bloquante. Un poste hors ligne, verrouillé, en simulation, sur un import ou un relevé historique ne déclenche pas cette collecte automatique.

Les réglages sont locaux et liés à la source, séparés de la synchronisation entre postes :

- Intervalle entre passages : 5 à 10 080 minutes ; valeur initiale 120 minutes.
- Délai entre navigations : 1 000 à 60 000 ms ; valeur initiale 3 000 ms, une lecture à la fois.
- Lots de 1 à 500 navigations, pause de 0 à 3 600 secondes ; valeurs initiales 25 et 30 secondes.
- Budget par passage de 1 à 1 440 minutes ; valeur initiale 60 minutes.
- Créneau automatique dans un fuseau explicite, y compris un créneau qui traverse minuit. 00:00 à 00:00 signifie toute la journée.
- Arrêt après 1 à 10 erreurs consécutives ; valeur initiale 3.

Le rythme s'applique aux navigations de liste, fiches, onglets et pagination détaillée. Il ne compte pas chaque sous-requête HTTP interne du navigateur. Ces limites réduisent la charge ; elles ne garantissent pas un niveau universel adapté à tout serveur et ne visent pas à dissimuler une activité. Respecter les droits, les règles d'accès et les limites du portail.

Quand le budget est atteint, une programmation déjà autorisée peut reprendre ultérieurement le même travail. Une pause manuelle, un arrêt, une interruption ou une erreur demandant attention restent prioritaires sur cette programmation. Une défaillance de stockage bloque la poursuite : le logiciel ne continue pas à lire des données qu'il ne peut conserver.

## Un collecteur et plusieurs lecteurs

Désigner un seul poste collecteur par périmètre. Les autres postes peuvent recevoir la bibliothèque initiale, puis utiliser la synchronisation facultative par dossier partagé ou PostgreSQL.

Pour une même installation GLPI dans un même espace partagé, un verrou exclut les collecteurs simultanés. La perte de ce verrou bloque la navigation suivante ; aucun repli silencieux vers une collecte locale non coordonnée n'est autorisé. Le mode purement local ne coordonne pas des postes indépendants. Ce mécanisme ne remplace pas la désignation d'un collecteur, et un ancien client ne connaît pas ces nouveaux verrous.

Avant de l'utiliser collectivement, sauvegarder les bases et harmoniser tous les clients collecteurs et échangeant les nouveaux paquets en **3.13.0 ou version ultérieure**. Les autorisations du dossier ou de PostgreSQL restent celles définies par l'organisation.

## Transférer une bibliothèque de départ

Dans **Transférer une bibliothèque préparée**, exporter un paquet **`.glpilibrary.zip`**. Il contient un manifeste versionné et les documents de tickets de l'installation sélectionnée, avec leurs contenus disponibles, dates, provenance et empreintes. Ce n'est pas une copie complète du profil : cookies, mots de passe, identité de synchronisation, programmation, notes personnelles, catalogue matériel et paramètres de connexion ne sont pas exportés par ce transfert.

Sur le poste destinataire, sélectionner l'installation correspondante puis importer le paquet. L'aperçu vérifie l'identité, le format, les chemins et les empreintes. L'application utilise une copie locale de préparation et un jeton à durée limitée. La confirmation effectue une fusion transactionnelle ; une corruption détectée tardivement ne laisse pas de premières lignes partiellement importées. Une réimportation identique est idempotente ; les versions concurrentes restent conservées.

Les contenus non confirmés ne deviennent pas confirmés du seul fait du transfert. Les données importées ne sont pas automatiquement publiées vers l'espace partagé. Aucune collecte ne se déclenche à l'import ; une mise à jour explicite peut ensuite récupérer les différences.

**Le paquet n'est pas chiffré et peut contenir des informations privées accessibles au collecteur.** Le diffuser exclusivement par un canal interne protégé à des destinataires habilités au même périmètre. Il ne doit jamais être joint à une issue, une PR, une release GitHub ou un pack PROD/DEV public. Les empreintes détectent une altération ; elles ne remplacent ni le chiffrement ni le contrôle des destinataires.

## Poser une question à Relais

Dans **Assistant**, choisir **Hors connexion** puis décrire le symptôme comme à un collègue, fautes comprises. Avec un modèle local, la réponse s’écrit à partir des tickets résolus et des fiches intégrées ; chaque pastille mène au passage exact de sa source. Quand le poste conserve les fiches de plusieurs installations, celle à interroger se choisit dans **Réglages › Assistant**. Un code d’erreur, le logiciel ou le matériel concerné aident à retrouver des cas précis. **Lire la fiche** ouvre le ticket cité, même hors connexion. Une suite (« c’est une HP », « ça n’a pas suffi », « j’ai pas compris ») reste sur le même problème ; **Nouvelle conversation** repart de zéro.

Le rafraîchissement ordinaire rend les références recherchables. Pour répondre à une question de dépannage, Relais utilise des fiches détaillées résolues ou closes portant une solution GLPI confirmée, lues en entier. Une solution qui n’est qu’un texte de clôture n’est jamais citée. **Mettre à jour** dans la collecte des tickets complète les fiches manquantes. La recherche lit directement l’index SQLite du poste et respecte l’installation choisie. Une synchronisation ou une modification de la bibliothèque peut changer les résultats.

La version 5 fonctionne aussi avec la recherche et les consultations intégrées seules. Pour ajouter un modèle, choisir **Importer le pack LLM…** avec le ZIP de la release, ou ouvrir **Modèle local** dans **Réglages › Assistant**. Chaque modèle du catalogue y a sa ligne, avec sa taille, la mémoire vive qu’il demande et un avis pour le poste : **Conseillé pour ce poste**, **Mémoire juste** ou **Trop lourd pour ce poste**. **Télécharger** lance la réception en arrière-plan, avec progression et interruption. Le modèle reçu et vérifié devient le modèle utilisé. L’import conserve le ZIP. Les poids vérifiés sont placés dans `%LOCALAPPDATA%/GLPI-Pilot/Relais/models`. Une interruption du téléchargement permet une reprise. La sélection reconnaît également les anciens poids présents dans `wad/relais/models`.

| Modèle local | Poids à télécharger | Mémoire vive pour une génération | Usage sur un portable |
| --- | ---: | ---: | --- |
| [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B) Q4_K_M | 1,28 Go | 1,9 Gio mesurés | Pack rapide pour les recherches et les réponses courtes. |
| [Qwen3-4B-Instruct-2507](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507) Q4_K_M | 2,50 Go | 3,7 Gio estimés | Réutilise les poids de l’ancien pack Relais. |
| [Qwen3.5-4B](https://huggingface.co/Qwen/Qwen3.5-4B) Q4_K_M | 2,74 Go | 4,1 Gio estimés | Conseillé en dessous de 24 Go de mémoire : suit mieux une conversation que le précédent. |
| [Qwen3.8-4B distillé](https://huggingface.co/empero-ai/Qwen3.8-4B-Distill) Q4_K_M | 2,78 Go | 4,1 Gio estimés | Simple option : français plus fluide, invente plus souvent un détail. Qwen3.5-4B réentraîné par un tiers ; il n’existe pas de petit Qwen 3.8 officiel. |
| [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B) Q4_K_M | 5,68 Go | 8,2 Gio mesurés | Choix équilibré, conseillé à partir de 24 Go de mémoire. |
| [Ternary-Bonsai-2.5-27B](https://huggingface.co/prism-ml/Ternary-Bonsai-2.5-27B-GGUF) Q2_0, dérivé de [Qwen3.8-27B](https://huggingface.co/Qwen/Qwen3.8-27B) | 7,67 Go | 7,4 Gio mesurés sur le runner Windows de la CI | À titre d’essai et jamais conseillé : trop lent pour converser, plusieurs minutes par réponse sur un processeur. Qwen 3.8 pour un poste de 16 Go, réflexion coupée. |
| [Qwen3.8-27B](https://huggingface.co/Qwen/Qwen3.8-27B) UD-IQ3_XXS | 10,93 Go | 11,7 Gio estimés | Choix expert pour un poste de 32 Go, jamais conseillé d’office : plusieurs minutes par réponse sur un processeur de portable. |

L’avis du panneau compare cette mémoire à celle du poste. Au-delà de 70 % de la mémoire installée, le modèle est signalé trop lourd. Au-delà de 40 %, la mémoire est juste : le modèle n’est conseillé que si la mémoire libre du moment le couvre avec 1 Gio de marge. Un téléchargement interrompu reprend où il s’est arrêté. Une connexion qui ne reçoit plus rien pendant 90 secondes s’arrête et reste reprenable.

La **recherche par le sens** ([bge-m3](https://huggingface.co/BAAI/bge-m3) Q4_K_M, 0,44 Go) se télécharge avec le modèle ou depuis sa carte **BGE · Recherche par le sens**. Elle retrouve les tickets qui parlent de la même chose avec d’autres mots. L’application lit alors chaque ticket résolu en arrière-plan, à basse priorité, et affiche l’avancement ; elle s’interrompt dès qu’une question arrive, reprend au lancement suivant et après une collecte. La recherche se sert de ce qui est prêt. Ces vecteurs restent dans la base du poste et n’entrent dans aucun export.

Depuis la 5.7.0, BGE et OpenCode apparaissent auprès du modèle dans la conversation. L’état des composants sur le poste est distinct de leur utilisation pour une réponse : BGE n’est indiqué comme utilisé qu’après comparaison avec des tickets, fiches ou souvenirs, et une recherche qui revient aux mots le signale. L’index affiche les sources prêtes, la préparation, la pause ou une indisponibilité. Quand OpenCode est activé avec un modèle compatible, ses outils de recherche utilisent aussi BGE et leur activité est visible en Rapide, Équilibré comme Approfondi. Une question n’attend pas l’indexation de tout l’historique.

Sur un poste sans accès à Hugging Face, préparer un ZIP qui ne contient que le fichier de poids, à sa racine et sous le nom publié : `Qwen3.5-4B-Q4_K_M.gguf`, `Qwen3.5-9B-Q4_K_M.gguf` ou `bge-m3-Q4_K_M.gguf`, pris à la révision du catalogue. **Importer le pack LLM…** vérifie le nom, la taille et l’empreinte avant de l’installer.

Le quantificateur Unsloth publie le Qwen3.8-27B en plusieurs tailles. Les poids Q4_K_M occupent déjà 16,56 Go. La variante proposée à 10,93 Go laisse davantage de mémoire au moteur. PrismML publie Ternary-Bonsai-2.5-27B, des poids ternaires tirés de Qwen3.8-27B (licence Apache 2.0) ; son fichier Q2_0 s’exécute sur le llama.cpp standard depuis la version b11556, qui applique la transformation de Hadamard que ces poids demandent. Le moteur livré est en b12921. [Fiche du modèle](https://huggingface.co/prism-ml/Ternary-Bonsai-2.5-27B-GGUF) La latence des modèles 9B et 27B, et leur mémoire, doivent encore être mesurées sur le PC cible. [Fichiers GGUF publiés par Unsloth](https://huggingface.co/unsloth/Qwen3.8-27B-GGUF/tree/main)

Une réponse rédigée enchaîne deux générations sous grammaire : la lecture du message, puis la réponse, dont la première ligne, jamais montrée, choisit les pièces utiles. Les trois modes de raisonnement règlent les demandes menées étape par étape dans GLPI. Le mode **Rapide** produit alors chaque décision ou synthèse en une génération JSON. Pour les modèles Qwen3.5 et Qwen3.8, **Équilibré** accorde une préparation privée de 80 tokens au maximum et **Approfondi** en accorde 256, avant une réponse JSON limitée au schéma demandé. Le Qwen3-4B-Instruct-2507, le Qwen3.8-4B distillé et le Ternary-Bonsai-2.5-27B, dont la réflexion reste coupée, utilisent une réponse directe en mode équilibré et une seconde validation de la proposition en mode approfondi. Une génération des deux modèles 27B peut durer 12 minutes, celle des autres 4 minutes. Le contexte est fixé à 4 096 tokens. Le modèle reste chargé entre deux questions. Il se libère après cinq minutes sans question, ou trente quand l’ordinateur garde au moins 6 Gio de mémoire libre ; les préparations privées restent en mémoire. [Moteur llama.cpp b12921](https://github.com/ggml-org/llama.cpp/releases/tag/b12921)

## Vérifications et limites

La livraison exige les tests de persistance/reprise/transfert sur SQLite, les parcours du contrôleur et du lecteur de production sur portail fictif, le menu sous la CSP de production, les régressions ergonomiques Standard/Admin, les contrôles PostgreSQL et les parcours des véritables EXE. Le menu et la sauvegarde de son rythme sont exercés dans les hôtes Windows empaquetés sans déclencher de collecte privée.

La qualification ne teste pas le GLPI ou le SSO de l'organisation, ses autorisations SMB ou ses imprimantes. Vérifier le périmètre et la compatibilité du portail lors du premier passage réel. Le résultat complet de la chaîne CI et la concordance du commit dans les manifestes, tags et archives restent nécessaires avant d'annoncer une livraison.

## Modules GLPI et documents

Dans **Données → Objets GLPI**, **Lire le menu GLPI** repère les listes natives reconnues pour le profil connecté, par exemple les ordinateurs, les imprimantes, les logiciels, les contrats ou les problèmes. Sélectionner un module ou **Tous les modules**, puis **Archiver ou reprendre**. Le lecteur conserve les colonnes affichées avec les filtres de la session. L’option **Inclure les champs visibles du formulaire principal** ajoute une lecture par objet. Les onglets supplémentaires, listes de plugins et configurations non reconnues se consultent dans GLPI. **Ouvrir dans GLPI** ouvre la fiche avec les actions offertes par le profil.

L’archive SQLite enregistre chaque page en une transaction. Une reprise vérifie le contexte, le total et l’identité des pages de contrôle. **Recommencer le module** lance un nouveau relevé du module sélectionné. Les commandes de recherche et d’export JSON Lines sont disponibles sur le cache local. L’export précise le nombre d’objets enregistrés et le total annoncé par module.

**Enregistrer les pièces jointes** parcourt les liens de documents conservés dans les fiches de tickets de l’installation. Choisir un dossier privé. GLPI contrôle l’accès à chaque téléchargement et le lecteur accepte les fichiers jusqu’à 50 Mio. Un nouveau passage dans le même dossier vérifie l’empreinte des copies avant de reprendre. Les références en échec sont comptées dans le bilan. Les binaires restent dans le dossier choisi.
