# GLPI-Pilot 5.9.19 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 5.9.18, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.19/GLPI-Pilot_5.9.11-vers-5.9.19_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.19). Les essais fonctionnels sur le portail et la mesure des temps sur le poste restent manuels.

## Retrouver l’Assistant

Le bouton **Assistant** tient sur une ligne. Pendant une recherche, l’icône indique l’activité. Si vous changez de page, une coche signale une réponse prête et une cloche signale un résultat à vérifier. Survolez le bouton ou placez le focus dessus avec Tab pour lire l’état. Le bouton reste utilisable pendant la recherche. Dans une fenêtre étroite, seule l’icône reste visible.

Une nouvelle conversation s’ouvre sans exemples de questions. Saisissez directement le produit, le symptôme et le message observé.

## Distinguer une intervention d’une clôture

Lorsqu’une erreur précise est reconnue, l’Assistant technique la recherche en priorité dans les titres et les descriptions GLPI. Il peut aussi la retrouver dans un suivi public du même ticket à partir de la fiche relue ou de l’historique local. Un échec de connexion générique ou un problème d’identifiants ne suffit pas à documenter une erreur de conformité.

Le symptôme sert à rapprocher les cas. La résolution doit encore s’appuyer sur une intervention documentée. Le tri écarte notamment les clôtures sans réponse, les simples accords de clôture et les interventions à distance sans geste technique décrit. La bibliothèque réévalue progressivement les anciens passages. **Accueil › Historique de l’Assistant** distingue les titres enregistrés des fiches à jour. Le total du portail ne mesure pas la couverture du cache.

Pour un dépannage simple dont les lectures suffisent, OpenCode peut rédiger directement à partir des passages retenus. Si seul le nom d’une application est connu, l’Assistant peut demander à quelle étape le problème survient en s’appuyant sur les cas relus. Les demandes complexes gardent leurs outils de recherche.

Si le modèle annonce une opération non vérifiée, une phrase isolée peut être retirée quand les autres phrases sont indépendantes et citées. Le contrôle distingue également les références inconnues, les valeurs absentes des sources, les adresses et les balises. OpenCode peut corriger ces défauts une seule fois dans la même session, sans relancer la collecte. Le contrôle s’applique aussi à la nouvelle rédaction. Une demande d’accès refusée reste bloquée.

Si aucune synthèse ne passe les contrôles, ouvrez individuellement les pistes encore consultables avec **Lire l’extrait**. Une piste n’établit pas la solution du cas en cours. **Réessayer avec OpenCode** relance la demande.

## Préparer une demande

Le brouillon distingue une connexion impossible d’une coupure. Vérifiez le titre et la description puis choisissez **Préparer l’aperçu GLPI**. Les champs multiples de pièces jointes vides sont pris en charge. La création depuis cet écran ne joint pas de fichier.

Si la préparation échoue, le brouillon reste modifiable. Suivez le diagnostic affiché. Pour un modèle qui exige une catégorie ou un acteur, complétez le formulaire dans GLPI. Utilisez les commandes de copie du titre et de la description, ou la sélection suivie de Ctrl+C selon le profil.

L’aperçu ne crée aucun ticket. L’envoi depuis l’application demande une confirmation distincte. Après une modification, préparez un nouvel aperçu. En cas d’incertitude **après** confirmation, vérifiez la liste des tickets dans GLPI avant tout nouvel envoi.
