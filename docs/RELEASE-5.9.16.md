# GLPI-Pilot 5.9.16 pour Windows x64

## Retrouver la solution dans un suivi

Un ticket intitulé « Incident utilisateur » peut décrire une panne de connexion dans sa description et donner la manipulation efficace dans une tâche. Le chat technique peut désormais retrouver ces deux passages par leur sens. Les mots exacts, les titres et les synthèses déjà disponibles restent utilisables.

Le calcul BGE couvre les fiches complètes confirmées de la synchronisation automatique, tous statuts confondus dans les entités autorisées, hors corbeille. Chaque événement long est découpé en passages qui se chevauchent. Le texte en fin de suivi peut ainsi ressortir. Les fichiers joints référencés ne sont pas téléchargés par cette opération.

## Suivre la première préparation

1. Ouvrez **GLPI Live** avec un profil **Technicien** ou **Administrateur**. Laissez l’application ouverte et la session déverrouillée. Si la synchronisation est en pause, reprenez-la dans **Accueil › Historique de l’Assistant**.
2. Repérez le bloc **BGE · Titres et contenu des fiches**. Le nombre de lignes du tableau dépend toujours de vos filtres.
3. Suivez **Fiches entièrement indexées** pour connaître la couverture du contenu par rapport au total GLPI connu. Un dénominateur absent indique que le total reste à établir.
4. Dans le bilan du chat technique, distinguez les passages comparés, les candidats et les fiches relues. Un rapprochement par le sens sert à choisir des pistes. Pour citer une solution en direct, l’Assistant doit en vérifier la source dans le périmètre de la session.

| Compteur | Lecture |
| --- | --- |
| Titres vectorisés | Titres traités parmi les lignes enregistrées |
| Fiches préparées pour BGE | Fiches découpées parmi les fiches à jour |
| Fiches entièrement indexées | Fiches dont chaque passage a son vecteur, sur le total GLPI connu |
| Passages vectorisés | Passages déjà utilisables parmi ceux préparés jusqu’ici |
| Dont passages de résolution | Part des passages de résolution déjà utilisables |

Le total des passages augmente pendant la collecte. Une fiche peut fournir plusieurs passages. Un ticket actif peut décrire une piste utile. Une clôture sans réponse ne suffit pas à prouver une résolution. Le chat utilisateurs conserve ses restrictions de visibilité.

## Calcul local et reprise

Le premier passage sur un grand historique peut prendre longtemps sur CPU. Les titres et les contenus avancent par petits lots. La collecte des fiches peut continuer pendant les calculs. La recherche par mots reste disponible. Une question ou une pause peut interrompre le travail au dernier lot validé. Après fermeture, il reprend lorsque la session technique en direct est de nouveau disponible.

La mise à niveau reprend les fiches confirmées du cache automatique. Une nouvelle version de fiche retire les anciens passages des résultats en attendant sa vérification. Les passages identiques peuvent réutiliser leurs vecteurs. Le stockage des vecteurs seuls représente 1 024 octets par passage, auxquels s’ajoutent les fiches, les index et les métadonnées.

## Préparer un MasterPack

Dans **Réglages › Diffuser cette version**, activez le cache uniquement pour une diffusion interne autorisée. Le reçu indique combien de passages sont inclus. Les postes destinataires réutilisent les vecteurs compatibles et complètent les passages manquants. Les anciens packs restent importables. Le cache contient des données privées en clair. Gardez-le hors de GitHub.

## Installer le correctif

Depuis une version 5.9.11 à 5.9.15, fermez GLPI-Pilot, copiez le dossier actuel puis extrayez le ZIP du correctif dans cette copie, à côté de `GLPI-Pilot.exe`. Acceptez les remplacements en conservant les dossiers `wad` et `models`. Pour une installation plus ancienne, utilisez le pack complet.

Version d’évaluation. La qualification fonctionnelle sous Windows reste manuelle.
