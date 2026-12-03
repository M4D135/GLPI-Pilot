# GLPI-AIPilot 5.4.0 · Un assistant qui cherche

La 5.4.0 fait de l’assistant une page à part entière, range ses réglages dans **Réglages › Assistant** et refait la recherche dans les fiches conservées : elle lit les tickets entiers et ne cite plus une clôture qui n’explique rien. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache et les modèles installés sont conservés.

## La page Assistant

- **Assistant** est un espace du menu principal, sous **Supervision**, pour les profils Technicien et Administrateur. Le bouton **Assistant** de la barre du haut y mène, comme les anciens liens vers le panneau de **Données**. Le profil Utilisateur garde sa page d’assistance, construite de la même façon.
- La conversation est un fil. **Entrée** envoie, **Maj+Entrée** passe à la ligne. Pendant une réponse, le bouton d’envoi devient **Arrêter**. Une relance tient compte des questions précédentes, sans case à cocher. **Nouvelle conversation** repart de zéro.
- Le fil reste en place quand on change de page puis qu’on revient. Une réponse encore en cours au départ de la page est arrêtée, et le fil le dit.
- Pendant la recherche, la réponse en cours montre l’étape, par exemple « Lecture de 14 tickets », et le temps écoulé.
- Une réponse donne d’abord le texte, puis ses sources : numéro et titre du ticket, date, provenance, passage cité surligné, **Lire la fiche** et **Ouvrir dans GLPI**. **Ce que j’ai fait** se déplie pour montrer les recherches menées et pourquoi elles se sont arrêtées.
- Une erreur s’affiche dans le fil avec **Réessayer**. À l’ouverture, des exemples adaptés au profil se posent d’un clic ; après une réponse, des pistes de relance aussi.
- L’en-tête montre seulement la source et son état, le modèle utilisé, qui mène à son réglage, et **Nouvelle conversation**.
- Le brouillon de ticket du profil Utilisateur et les aperçus de modification de GLPI en direct s’affichent dans le fil. Leurs règles ne changent pas : rien ne part sans aperçu GLPI puis confirmation, et une confirmation n’envoie qu’une fois. Pendant la création du ticket, **Nouvelle conversation** et l’envoi attendent son reçu.
- Thème clair ou sombre, zoom, fenêtre étroite et clavier sont pris en charge. Le fil est une zone annoncée par les lecteurs d’écran.

## Réglages › Assistant

La page Assistant ne règle plus rien. Ses réglages forment une section de **Réglages**, pour les profils Technicien et Administrateur :

- **Modèle local** : catalogue des modèles, téléchargement depuis la ligne de chaque modèle, choix du modèle utilisé, **Importer le pack LLM…**.
- **Source des réponses** : source d’une nouvelle conversation (**Automatique**, **GLPI en direct** ou **Fiches conservées hors connexion**), installation GLPI des fiches conservées, rédaction des réponses hors connexion avec le modèle local.
- **Raisonnement et calcul** : **Rapide**, **Équilibré** ou **Approfondi**, calcul du routeur d’intentions, matériel et moteur local détectés.
- **Banc d’essai de l’assistant**, décrit dans la [notice du banc d’essai](Banc-Relais.md).

Ces préférences restent sur le poste, comme le raisonnement et le routeur auparavant. Le profil Utilisateur n’a pas accès à cette section et sa page appelle les mêmes opérations qu’en 5.3.0.

## Une recherche qui lit les tickets

Hors connexion, la 5.3.0 retenait les tickets dont un passage contenait les mots de la question et citait leur solution, même quand cette solution se résumait à « Problème résolu ». La 5.4.0 :

- lit chaque ticket candidat en entier : titre, catégorie, description, suivis, tâches et solution ;
- apprend des tickets de l’installation les textes de clôture qui ne documentent rien : un même texte répété sur des sujets sans rapport, ou une solution faite de mots de clôture ou du titre, n’est jamais citée. Un même correctif répété dans une famille de tickets reste une solution ; s’il tient en deux mots, il doit nommer le sujet de ces tickets, comme « Toner remplacé » sur des tickets de toner. Un texte d’un seul mot répété reste une clôture ;
- classe les solutions par pertinence, puis qualité de la preuve, puis fraîcheur. Les tickets qui portent la même solution forment un seul point, cité une fois ;
- répond par une question quand la demande recouvre plusieurs sujets : les sujets, tirés des catégories GLPI ou des titres, se choisissent d’un clic, ou **Toutes les solutions** ;
- dit quand aucun ticket n’explique la résolution : « Aucune solution documentée : 6 tickets en parlent sans expliquer la résolution. » Ces tickets sont listés à part, jamais cités, et une recherche plus large est proposée ;
- avec le modèle local, ouvre la réponse par une phrase dont la citation est vérifiée mot pour mot dans le ticket. Une citation introuvable est écartée et les solutions restent citées telles quelles.

En direct, l’outil de recherche de solutions de l’agent utilise la même recherche : une source par solution documentée, trois au plus, chacune relue dans GLPI avant d’être citée. Si le premier ticket d’une solution n’est plus lisible, un autre ticket qui porte la même solution est relu, dans la limite de six lectures.

Le banc d’essai ne tire plus de questions des tickets sans solution documentée et compte à part les réponses sans solution documentée.

## Contrôles

- Bibliothèque synthétique de tickets inventés : « problème de vpn » cite les deux solutions réelles et aucune clôture ; « VPN lent » répond qu’aucune solution n’est documentée ; « connexion impossible » propose VPN, Wi-Fi et Messagerie ; une relance garde le sujet précédent ; une citation inventée par le modèle est écartée ; les clôtures sont apprises des données.
- Interface : la page, le fil, l’arrêt, les sources, les suggestions, l’aperçu et sa confirmation unique, la section **Réglages › Assistant**, les droits du profil Utilisateur et la navigation sont rejoués dans un navigateur avec des données fictives.

## Ce qui n’est pas mesuré

- La pertinence sur un historique réel : vocabulaire, clôtures et catégories propres à chaque équipe. **Générer depuis l’historique** dans le banc d’essai permet de la mesurer sur le poste.
- La boucle de l’agent en direct ne change pas : la page l’affiche autrement, et seul son outil de recherche de solutions profite de la nouvelle recherche.
- Les lecteurs d’écran réels (Narrateur, NVDA) n’ont pas été essayés : seuls les rôles et annonces du fil sont contrôlés.
