# GLPI-Pilot 5.9.18 pour Windows x64

## Retrouver une intervention dans un ticket

Une application peut être nommée dans le titre et le code d’erreur figurer dans une tâche. L’Assistant technique en mode GLPI Live peut maintenant rapprocher ces mots à l’intérieur d’une même fiche. Il privilégie les mots présents ensemble, puis cherche ceux qui se répartissent entre les rubriques du ticket. La recherche par le sens de BGE apporte d’autres pistes.

Sans filtre de statut, la recherche de pistes dans le contenu confirmé du cache inclut les tickets ouverts, en cours, en attente, résolus et clos. Une demande ciblant uniquement les tickets actifs garde sa portée. L’Assistant vérifie les candidats retenus dans GLPI avec la session en cours. Les droits, les entités et les autres critères de recherche s’appliquent toujours. La recherche hors connexion reste limitée aux données disponibles sur le poste.

Le bilan de la question distingue les pistes trouvées par les mots, celles proposées par BGE, les pistes communes et les fiches relues dans GLPI. Un même ticket peut apparaître dans les deux recherches. Additionner leurs compteurs compterait les doublons deux fois. Les candidats sont classés avant lecture. Une réponse ne signifie donc pas que chaque fiche de tout le portail a été ouverte.

## Vérifier la résolution

Dans la synthèse technique, sélectionnez un renvoi vers une source. Vérifiez la rubrique d’origine et, quand elle existe, la confirmation du résultat. Une intervention peut se trouver dans un suivi ou une tâche. L’Assistant cherche un résultat compatible avec cette intervention et tient compte des échecs signalés ensuite. La fermeture pour absence de réponse ou pour doublon ne suffit pas à démontrer une réparation.

Ces contrôles reposent sur le texte disponible. Relisez le passage original pour vérifier que le matériel, le symptôme et le contexte correspondent à votre cas.

## Suivre le cache

Ouvrez **GLPI Live** avec un profil **Technicien** ou **Administrateur**. Dans **Accueil › Historique de l’Assistant**, gardez la synchronisation active.

- **Total GLPI** donne le nombre de tickets annoncés par le portail dans le périmètre autorisé, hors corbeille. Le tableau de travail conserve son propre filtre.
- **Fiches à jour** indique combien de fiches ont été récupérées et confirmées.
- **BGE · Titres et contenu des fiches › Fiches entièrement indexées** mesure la couverture en contenu par rapport au total connu. Les titres seuls ne suffisent pas. Les passages regroupent descriptions, suivis, tâches et solutions accessibles.
- Après une mise à jour depuis la 5.9.16 ou la 5.9.17, le **réexamen des résolutions** indique combien de fiches le traitement local a examinées. Il avance par lots et reprend après interruption. Les calculs BGE compatibles sont réutilisés. Ce compteur disparaît à la fin de la reprise.

La première ouverture prépare aussi le suivi des changements de l’index textuel. Aux ouvertures suivantes, l’application cible les fiches signalées pour vérification. La synchronisation avec le portail reste distincte. Si la date de modification est insuffisante, une nouvelle vérification peut nécessiter la relecture des onglets. Les contrôles périodiques de la liste complète restent nécessaires pour repérer les disparitions et changements de visibilité.

## Installer le correctif

Depuis une version 5.9.11 à 5.9.17, fermez GLPI-Pilot et extrayez le correctif cumulatif sur une copie de votre dossier en acceptant de remplacer les fichiers. Conservez `wad` et `models`. Pour une première installation, utilisez les trois parties et `Assembler.cmd` de la publication.

Le cache GLPI de votre organisation reste local. Un MasterPack interne qui inclut ce cache contient des données en clair. Réservez-le aux personnes autorisées à consulter tout le périmètre exporté.

Version d’évaluation. La qualification fonctionnelle sous Windows reste manuelle.
