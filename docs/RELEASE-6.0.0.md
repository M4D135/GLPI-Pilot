# GLPI-Pilot 6.0.0 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 5.9.22, préversion comprise, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v6.0.0/GLPI-Pilot_5.9.11-vers-6.0.0_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés, les réglages et l’historique restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste : pour revenir en arrière, fermez la 6.0 et rouvrez-le, l’historique y reste lisible. Une ancienne note `wad/docs/RELEASE-*.md` peut rester dans la copie ; c’est normal, le correctif ne supprime pas les fichiers.

Le moteur de mémoire change. Dès que le nouveau a répondu une première fois sans erreur, l’application efface elle-même l’ancien : 1,3 Go dans le dossier, et autant dans vos données locales.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v6.0.0).

## Un nouvel Assistant

Décrivez la panne en une phrase, avec ou sans numéro de ticket : « Ticket 4512 : l’imprimante est muette ». L’Assistant montre où il en est : « Je cherche », « Je lis », « Je compare », « J’écris ». Les premières pistes s’affichent avant la fin, et sa réflexion se lit ou se replie.

La réponse est une suite de gestes à essayer. Chacun donne le ticket ou l’article d’où il vient, avec le passage exact. Une phrase que rien n’appuie est retirée avant l’affichage. Ce qui ne vient pas de vos tickets est rangé à part, sous « Conseil général, à vérifier ».

Un mot seul, comme « imprimante », ne dit pas ce qui ne va pas : l’Assistant montre les problèmes déjà réglés sur ce sujet, à choisir d’un clic.

Il écrit aussi des textes : « Rédige un message… », « Traduis… », « Corrige ce texte : … », ou « C’est quoi un VLAN ? » pour une explication. Le modèle les écrit seul, sans chercher dans les tickets : relisez avant d’envoyer. Dans un message qu’il rédige, une phrase, une date, une heure ou un nombre ajoutés de lui-même sont signalés sous le texte ; dans un texte qu’il corrige ou reformule, seulement une date, une heure ou un nombre. Les traductions, les explications et les procédures n’ont pas ce contrôle. « Plus court » ou « En anglais » reprend le dernier texte, et la panne en cours reste affichée au-dessous.

Il résume un ticket : « Résume le ticket 42 », « Où en est le ticket 42 ? », ou le bouton « Résumer ce ticket ». Le titre, l’état et les dates viennent de GLPI, relu à ce moment-là. Le modèle écrit trois lignes : le problème, ce qui a été fait, puis la solution ou la suite. « Quel est le dernier message du ticket 42 ? » le recopie sans le réécrire, jusqu’à 600 caractères. Les échanges privés n’y figurent pas, et leur nombre est indiqué.

Le nom d’un serveur ou d’un outil de votre service n’est pas expliqué au hasard. L’Assistant cherche ce nom dans vos notes, l’aide et les tickets, et montre la phrase où il apparaît. S’il ne trouve rien, il le dit. « Expliquer quand même » demande une explication générale au modèle.

Notez « A réglé » ou « Sans effet » : la question suivante en tient compte. Après « Ça ne marche pas », le même geste ne revient pas par un autre ticket. Aucune limite de temps ne coupe une réponse, et « Arrêter » garde ce qui est déjà trouvé.

## Il cherche dans GLPI et dans les tickets déjà réglés

L’Assistant lit les tickets résolus gardés sur le poste, puis GLPI et sa base de connaissances quand la session est ouverte. Il cherche par les mots, par le sens, et malgré les fautes de frappe courantes. Un suivi peut servir de preuve, pas seulement la solution.

Quand aucun ticket ne décrit la panne, l’Assistant le dit, et montre le cas le plus proche pour que vous compariez. S’il connaît une fiche générale sur le sujet, il la donne mot pour mot, avec toutes ses étapes.

Les tickets encore ouverts qui parlent du même problème sont montrés à part, avec leur état et le jour où GLPI l’a montré. Ils ne disent pas comment régler la panne, mais ils peuvent révéler qu’elle est en cours.

Sur GLPI 11 et 12, un filtre imposé par l’administrateur peut cacher des tickets. L’Assistant le dit au lieu de faire croire qu’il a tout lu.

## Technicien ou Demandeur

Le choix se fait en haut de la page. Le mode Demandeur s’adresse à une personne qui n’est pas informaticienne : un geste à la fois, puis « Ça marche » ou « Ça ne marche pas ». Si rien ne suffit, sa demande est déjà remplie, et elle la relit avant de l’envoyer.

Ce mode n’utilise que l’aide publiée et les fiches de l’application. Aucun ticket, aucun suivi et aucun document interne n’y apparaît. Un compte utilisateur arrive directement sur cet écran.

Avec le nouveau formulaire des demandeurs de GLPI 11 et 12, l’application ne peut pas encore envoyer la demande : la personne copie le texte préparé.

## L’Atelier

L’ancienne page de conversation s’appelle maintenant « Atelier ». Elle garde OpenCode, les fichiers, le web et les actions dans GLPI. Une demande qui vise GLPI lui-même y arrive depuis l’Assistant, déjà écrite.

Une liste ou un compte de tickets s’affiche dès que GLPI répond, sans attendre un modèle. « Mes tickets » utilise le nom choisi avec « Choisir l’identité », en haut de l’écran.

L’Atelier ne coupe plus une rédaction lente. Sur un poste sans carte graphique, laissez-la finir, ou cliquez sur « Arrêter ». Il écrit aussi un message ou une traduction, au lieu de répondre qu’il manque une source.

## Savoir : l’Assistant étudie, vous relisez

Dans le menu « … » de l’Assistant, « Savoir » lui fait étudier un sujet, le vôtre ou celui qu’il propose. Il lit les tickets résolus et écrit une fiche faite de phrases recopiées. Il s’interroge ensuite sur de vrais tickets dont il se cache la solution.

Une fiche ne sert aux réponses qu’après votre relecture. Elle est retirée si l’un de ses tickets change. « Travailler quand le poste est libre » est éteint au départ.

## Mettre l’Assistant à l’épreuve

« Tester l’assistant », dans le même menu, pose des questions tirées de vos tickets résolus en cachant leur solution. La « Courte » en prend huit, la « Complète » trente. S’y ajoutent des problèmes sur des produits qui n’existent pas, où la bonne réponse est de ne connaître aucun cas, et sept situations écrites d’avance.

Le rapport dit ce qui a marché, ce qui a manqué et pourquoi. Il ne contient aucun texte, aucun nom et aucun numéro de ticket : vous pouvez le transmettre. Rien n’est écrit dans GLPI.

## Une mémoire plus rapide et plus légère

Le moteur de mémoire reste prêt entre deux questions, au lieu de redémarrer à chaque fois. Sur une machine Windows de GitHub, son premier appel passe de 9,1 à 0,4 seconde, et une recherche de 0,8 à 0,1 seconde. Le pack complet passe de 6 à 5,2 Go. La réponse s’affiche d’abord ; l’échange est conservé ensuite. Ce moteur est livré vide, sans aucun souvenir.

## Travailler pendant qu’il répond

Vous pouvez ouvrir un ticket, lire la bibliothèque, écrire une note ou changer de page pendant une réponse. Une question n’attend plus la fin d’une collecte. Changer de profil ou de source, verrouiller Windows ou fermer l’application arrête la question.

## Tickets

- Ouvrez un ticket par son numéro depuis la recherche ou avec Ctrl+K, même s’il n’est pas dans la liste.
- La recherche ignore les accents et l’ordre des mots.
- Notes et brouillons s’enregistrent seuls.
- Avant un envoi, l’aperçu dit si le demandeur verra le message et ce que GLPI peut faire ensuite. Un seul bouton confirme.
- « Échéance dépassée » ne compte plus les tickets en attente, qui ont leur propre chiffre.
- « Vérifier GLPI maintenant » lance une collecte ; « Actualiser » ne fait que relire l’écran.
- Une collecte ne part plus sans ses colonnes parce que GLPI finissait d’afficher leur fenêtre.
- L’avertissement « Le profil ou le périmètre GLPI a changé » n’apparaît plus à tort quand GLPI finit d’afficher sa page.

## Planning, tournées et partage

- Les interventions sans ticket restent visibles pendant une recherche.
- Les jours fériés de France métropolitaine sont connus, et un jour où vous êtes déjà sur place est proposé en premier.
- Les rappels passent même pendant un travail en cours.
- « Sauvegardes de ce poste », dans la bibliothèque, permet de reprendre interventions, notes et réglages après aperçu.
- Dans le dossier commun, un poste garde les données qu’il ne connaît pas au lieu d’arrêter l’échange. Mettez tous les postes à jour avant de dépasser cent tournées : une version 5 ne sait pas en lire davantage.
- Un MasterPack peut emporter lieux, tableaux, requêtes et réglages de partage, chacun à cocher.

## Confidentialité et sécurité

- Un suivi privé, ou dont la visibilité n’est pas sûre, n’est jamais cité. Le journal d’un ticket et la comparaison de deux tickets le signalent : « Privé » ou « Visibilité à vérifier ».
- Une mise à jour dont l’origine n’est pas prouvée demande une confirmation à part, avec son empreinte.
- Les caractères invisibles et les ordres adressés à la machine, glissés dans un ticket, sont écartés avant la lecture par le modèle.
- Pendant la lecture d’un ticket, les images et les cadres d’un autre site ne sont pas chargés.

## Modèles

Six modèles s’ajoutent au catalogue, marqués « À l’essai ». L’application ne les conseille pas et ne les choisit jamais seule. Les modèles conseillés ne changent pas. Si la puce graphique n’est pas utilisée, les réglages disent pourquoi. [Détail par machine](MODELES-6.0.md).

## Ce qui est mesuré, et ce qui ne l’est pas

Sur 60 questions inventées, avec le petit modèle du pack et une machine de GitHub sans carte graphique, la même note sur 100 donne de 65 à 68 au nouvel Assistant selon les essais, et 26 à l’ancien parcours par OpenCode. Une bibliothèque inventée est plus facile qu’un vrai historique : votre propre épreuve dira ce qu’il vaut chez vous.

La lecture de GLPI est essayée sur les versions 9.5.13, 10.0.18, 11.0.14 et 12.0.3, installées pour l’essai avec des tickets inventés. Avec 180 000 tickets, une réponse sans modèle prend de 21 à 35 secondes sur cette même machine.

Ne sont pas encore mesurés : la vitesse et la qualité sur un portable réel, les six modèles à l’essai, une carte NVIDIA et votre propre GLPI.
