# GLPI-Pilot 4.1.0 · Version d’essai Windows x64

## Retrouver un ancien ticket

1. Si une collecte tourne dans l’ancienne version, la mettre en pause. Fermer Pilot, extraire le pack complet dans un nouveau dossier et ouvrir `GLPI-Pilot.exe` avec le même compte Windows.
2. Dans **Données**, ouvrir sa session GLPI puis choisir **Actualiser tout l’historique**. Le relevé comprend les tickets de tous les statuts visibles dans les entités actives, hors corbeille. Pour travailler sur une recherche GLPI particulière, choisir **Exporter la recherche affichée**.
3. Dans **Tickets**, utiliser le sélecteur de périmètre et saisir un numéro ou des mots du relevé. **Chercher dans les fiches** étend la recherche aux contenus enregistrés par la collecte maître. **Rechercher dans les tickets du cache** recharge la bibliothèque de l’installation dans la recherche classique, même après un export filtré. Le relevé mis en cache et les fiches conservées restent disponibles hors connexion.

## Collecter les descriptions, les suivis et les solutions

Dans **Données → Choisir les tickets à collecter**, sélectionner **Historique complet GLPI** ou un périmètre ciblé. Ouvrir **Rythme et programmation**, cocher **Grand volume** pour utiliser le rythme proposé, puis enregistrer le réglage. **Tous les onglets des tickets** ajoute les onglets reconnus, dont les coûts, statistiques et relations. Prévisualiser le périmètre puis lancer le passage.

Pour une première aspiration complète, lancer un nouveau passage sur le périmètre souhaité. **Reprendre** conserve le périmètre et les options du passage interrompu. Les copies complètes déjà confirmées sont réutilisées lorsque la date et la couverture correspondent. Si la pagination s’interrompt avant le total GLPI, consulter le journal de collecte. Le bilan conserve les compteurs d’identifiants, de lectures de fiches et de contenus confirmés. Un ticket ajouté pendant la lecture pourra être repris à la mise à jour suivante.

## Travailler dans GLPI

Depuis une fiche en ligne, utiliser le panneau de pilotage pour ajouter un suivi, saisir une tâche ou une solution, modifier l’affectation, la priorité ou le statut, y compris la clôture si GLPI la propose. Vérifier l’aperçu puis confirmer. Les formulaires et les droits du profil GLPI déterminent les commandes disponibles. **Données → Ouvrir GLPI complet** donne accès au reste de la session native.

Sur un poste partagé, la bibliothèque du compte Windows conserve les tickets déjà enregistrés, y compris si le périmètre GLPI de la session change. Les actions en ligne utilisent les droits de la session actuelle.

**Données → Objets GLPI** propose les modules reconnus du menu de la session, la collecte de leurs listes, la lecture facultative des champs des fiches et un export JSON Lines. L’enregistrement des pièces jointes connues est une opération séparée. Choisir le dossier de destination pour lancer le téléchargement, dans la limite de 50 Mio par fichier. [Guide de collecte](Collecte-des-tickets.md).

## Poser une question à Relais

Ouvrir **Données → Assistant Relais**, choisir l’installation et poser une question. Les résultats renvoient aux passages de tickets résolus ou clos dont la solution a été collectée et confirmée. Pour activer la génération, extraire le pack optionnel **Relais-Qwen3-4B-Windows-x64.zip** dans le même dossier que `GLPI-Pilot.exe` afin d’ajouter `wad/relais/`. Rouvrir le panneau et cocher **Utiliser le modèle local**. Le modèle Qwen3-4B quantifié est chargé à la demande. Les tickets restent sur le poste pendant la réponse.
