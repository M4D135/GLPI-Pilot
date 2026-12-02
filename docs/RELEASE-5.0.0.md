# GLPI-AIPilot 5.0.0 · Agent local pour GLPI

L’application Windows x64 réunit la recherche historique, la collecte maître et le pilotage des tickets. L’agent utilise la session SSO de la personne connectée et cite ses observations. Le profil Utilisateur consulte le portail d’assistance avec les droits du demandeur. Le modèle de langue s’installe séparément.

## Installer et choisir son moteur

1. Extraire intégralement le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier. Ouvrir `GLPI-Pilot.exe`. Le profil et le cache des versions précédentes restent au même emplacement.
2. Cliquer sur **Agent GLPI**, disponible dans la barre du haut. Depuis un relevé hors connexion, **Passer en direct sur GLPI** ouvre la session configurée. Cette opération conserve le relevé sur disque.
3. Pour ajouter la génération de texte, télécharger le **pack LLM Qwen3.5-2B** de la même release, puis choisir **Importer le pack LLM…** dans l’interface et sélectionner le ZIP entier. L’import vérifie l’empreinte des poids et les installe dans les données locales. L’application classique fonctionne aussi seule.
4. Dans le sélecteur de modèles, choisir un modèle déjà présent ou lancer un téléchargement. Le 2B privilégie les réponses courtes. Le 9B offre une autre option pour un portable avec environ 16 Gio libres. Le Qwen3.8-27B quantifié UD-IQ3_XXS occupe environ 10,2 Gio sur disque. Le moteur et le contexte utilisent aussi de la mémoire. Les performances dépendent du processeur, de la mémoire disponible et du réglage sélectionné. [Catalogue Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B) · [Qwen3.8-27B](https://huggingface.co/Qwen/Qwen3.8-27B) · [Quantification du 27B](https://huggingface.co/unsloth/Qwen3.8-27B-GGUF)

Sur un Ryzen 5 7535U avec 11 Gio disponibles et six threads CPU, un essai sur données fictives a mesuré un plan de recherche suivi d’une réponse avec citation exacte. En mode **Rapide**, le 2B a pris **11 s** avec un pic de **1,90 Gio** pour un processus. Le 9B a pris **43 s** avec un pic de **8,18 Gio**. Sur un MacBook Air M5 de 24 Go, le **27B sur CPU** a réalisé ces deux opérations en **13 min 08 s**. Ces temps incluent le chargement du modèle pour chaque opération. Le volume du contexte et le matériel influencent la durée.

## Un programme, trois profils

Ouvrir `GLPI-Pilot.exe`. Le profil **Technicien** donne accès aux recherches en direct, à la bibliothèque, à la collecte et aux interventions. Le profil **Administrateur** ajoute les opérations de maintenance. Dans le sélecteur de profil, un administrateur peut également prévisualiser les vues Technicien et Utilisateur. Le profil **Utilisateur** ouvre directement la conversation d’assistance. Une sélection reste mémorisée pour le compte Windows, dans les limites du profil attribué.

Un administrateur Windows peut lancer l’application avec élévation et utiliser **Profil du poste** pour attribuer le profil souhaité. Pour un déploiement administré, la valeur chaîne `Profile` dans `HKLM\SOFTWARE\GLPI-AIPilot` accepte `user`, `tech` ou `admin`. Une valeur chaîne portant le SID du compte dans la sous-clé `Profiles` est prioritaire pour ce compte. Relancer l’application après un changement externe de stratégie. Les droits du compte connecté dans GLPI s’appliquent aux lectures et aux actions du portail.

Décrire un incident, par exemple « Mon imprimante ne fonctionne plus ». Le bouton **Se connecter à GLPI** ouvre le portail d’assistance de l’utilisateur et attend son retour du SSO. L’agent consulte d’abord les articles publiés de la FAQ native, puis les solutions de tickets explicitement publiques dont le contenu peut être revérifié en direct. Le technicien peut consulter les précédents internes autorisés. En l’absence de solution corroborée, la conversation propose un **brouillon** fondé sur la description donnée. Relire le titre et la description, les modifier au besoin, puis demander l’aperçu GLPI. Le bouton de confirmation envoie une fois le formulaire natif. Quand GLPI permet de relire la fiche, l’application indique son numéro. Une demande explicite comme « Crée un ticket » peut aussi reprendre le problème du tour précédent.

## Retrouver les anciens tickets et collecter tout l’historique

Dans **Données**, choisir **Actualiser tout l’historique** pour charger le relevé de tous les statuts visibles dans les entités actives, hors corbeille. Dans **Tickets → Périmètre des tickets**, choisir **Tous les tickets**, **Actifs**, **Résolus ou clos** ou **Statut non reconnu**. **Rechercher dans les tickets du cache** recharge la bibliothèque après un export filtré. **Chercher dans les fiches** étend la recherche aux contenus déjà collectés, notamment aux solutions.

Pour collecter les fiches, ouvrir **Données → Choisir les tickets à collecter**, sélectionner **Historique complet GLPI**, puis **Grand volume** dans **Rythme et programmation**. Prévisualiser le total et lancer un **nouveau passage**. La reprise d’un passage conserve son périmètre d’origine, y compris si ce passage avait été limité à 8 000 tickets. Le bilan distingue les identifiants recensés, les fiches examinées et les contenus confirmés. [Guide de collecte](https://github.com/M4D135/GLPI-Pilot/blob/v5.0.0/docs/Collecte-des-tickets.md)

## Demander, vérifier, poursuivre

| Demande | Ce que fait l’agent |
| --- | --- |
| « Recherche les tickets clos dont le titre contient Imprimante. » | Applique les critères dans la recherche native, vérifie le formulaire retourné, rapporte le total et cite la page. |
| « La suite » | Lit la page suivante de la recherche précédente. |
| « Lis le ticket #42 » | Vérifie l’identité de la fiche en direct et extrait les rubriques lisibles. |
| « Cherche une solution pour Aster » | Interroge les solutions indexées, recherche des preuves visibles dans GLPI et peut lire les fiches trouvées en direct. |
| « Quels modules sont disponibles ? » | Lit le menu GLPI du profil. L’agent peut ensuite consulter les pages du module. |
| « Commente le ticket #42 : diagnostic terminé » | Prépare le suivi dans le formulaire GLPI. Le technicien voit le texte, la cible et les changements proposés avant de confirmer l’envoi. |
| « Trouve le ticket dont le titre contient Aster P14, puis ferme-le » | Cherche la cible et propose la modification si la demande désigne une seule fiche vérifiée. Plusieurs résultats demandent une précision. |

L’agent sait également préparer tâches, solutions, changements de priorité, de statut et d’affectation. Les menus et droits du compte ainsi que les champs exposés par la version de GLPI déterminent les possibilités. Une commande ou un filtre invérifiable est signalé à l’écran. Chaque modification confirmée utilise le mécanisme de relecture de GLPI-Pilot. Les pièces jointes, le parcours de tous les objets et l’aspiration de l’historique restent disponibles dans les menus.

**Rapide**, **Équilibré** et **Approfondi** règlent le budget de calcul et d’exploration. La conversation montre les outils utilisés, leurs filtres et les tickets source. Un bouton interrompt la tâche en cours. **Fiches conservées hors connexion** permet de consulter les solutions archivées pendant une coupure réseau.

## Intel AI Boost et mémoire partagée

Le petit modèle décisionnel inclus reconnaît sept intentions en français. Avec un NPU Intel pris en charge, le moteur OpenVINO le compile pour le périphérique NPU et y exécute la classification. Un calcul CPU local prend le relais quand le pilote ou le matériel ne permet pas cette exécution. Le panneau **Matériel et moteur local** distingue les périphériques détectés du moteur ayant réellement répondu. La génération de texte des modèles GGUF fournis utilise llama.cpp sur CPU. Le plafond de mémoire partagée affiché par Windows correspond à de la mémoire système utilisable par le périphérique. [Configuration NPU Intel sous Windows](https://docs.openvino.ai/2026/get-started/install-openvino/configurations/configurations-intel-npu.html)

Le modèle ne reçoit aucun accès direct au navigateur ni à la base de production. L’hôte exécute les outils de lecture sous la session GLPI, vérifie les identités et limite les pages lues par tour. La bibliothèque est locale au compte Windows et peut conserver des éléments téléchargés auparavant. Le mode en direct revérifie les citations de solutions archivées avant de les utiliser. Les questions et les tickets traités par le modèle restent sur le poste.
