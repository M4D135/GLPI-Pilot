# GLPI-Pilot 5.9.17 pour Windows x64

## Où en est la préparation de l’historique ?

Ouvrez **GLPI Live** avec un profil **Technicien** ou **Administrateur**. Dans **Accueil › Historique de l’Assistant**, laissez la synchronisation active. Elle parcourt tous les statuts accessibles dans les entités autorisées, hors corbeille. Le tableau conserve ses filtres et son propre compteur de lignes.

| Pour savoir… | Regardez… |
| --- | --- |
| Combien de tickets le portail annonce | **Total GLPI** et la date du relevé |
| Combien de fiches ont été récupérées et confirmées | **Fiches à jour** |
| Combien de fiches sont entièrement utilisables par la recherche BGE | **BGE · Titres et contenu des fiches › Fiches entièrement indexées** |
| Ce qui reste à faire | Fiches en attente de confirmation, de découpage ou de calcul, fiches à revérifier ou écartées |
| Quelle part des passages de résolution déjà préparés a son vecteur | **Dont passages de résolution** |

Le dénominateur des passages augmente au fil des lectures. Pour suivre l’ensemble du périmètre, comparez les fiches entièrement indexées au total de la synchronisation. Une collecte de titres à 100 % peut encore avoir des milliers de fiches à lire.

Le débit et le dernier changement visible sont calculés pendant l’affichage. Une estimation apparaît quand le rythme et le nombre d’éléments à traiter se stabilisent. Elle porte uniquement sur l’étape concernée. Une pause ou une mise en veille peut interrompre cette mesure. Les lots déjà enregistrés restent sur disque.

## Ce qui change sur un grand historique

- Les fiches confirmées passent par petits lots. La préparation des résumés BGE cible les fiches modifiées. La première ouverture après la mise à jour peut nécessiter un rattrapage local. Les calculs compatibles restent utilisables.
- Les titres et les passages des descriptions, suivis, tâches et solutions avancent à tour de rôle. Les passages de résolution ont la priorité dans la file des passages préparés. Une clôture administrative seule ne prouve aucune réparation.
- Une fiche illisible peut être écartée sans perdre les autres fiches du lot. Si un ticket change pendant le calcul, seules les données de la bonne révision peuvent être enregistrées.
- La collecte protège ses points de reprise. Si le total augmente pendant la première lecture, un rattrapage permet de récupérer les arrivées après contrôle de la liste. Une rupture d’ordre ou un changement d’entités impose une nouvelle vérification.
- Le passage suivant recherche les changements quand le portail accepte le filtre de date. Un contrôle périodique de la liste complète reste nécessaire pour repérer les disparitions et les changements de visibilité.

## Poursuivre un dépannage

Quand une piste échoue, utilisez **Ça n’a pas suffi** dans le même échange. La recherche de passages par le sens réserve les places disponibles à d’autres tickets. Une longue discussion ou un ticket présent dans plusieurs relevés ne peut occuper plusieurs places dans cette sélection. Le chat peut aussi utiliser la recherche textuelle et interroger GLPI en direct.

Le bilan du chat indique la sélection et les fiches relues pour cette demande. Un résultat proche sert de piste. Vérifiez le passage cité et son contexte avant d’appliquer la procédure.

## Mettre à jour et diffuser

Depuis une version 5.9.11 à 5.9.16, fermez GLPI-Pilot et extrayez le correctif cumulatif sur une copie de votre dossier actuel, en acceptant le remplacement des fichiers. Conservez `wad` et `models`. Pour une première installation, placez les trois parties et `Assembler.cmd` dans le même dossier puis lancez le script. Extrayez le ZIP assemblé dans un dossier neuf.

Pour un MasterPack interne, contrôlez la couverture des fiches et des passages avant de choisir d’inclure le cache. Celui-ci est en clair et peut contenir des données personnelles. Réservez-le aux collègues autorisés à consulter l’intégralité du périmètre. Les téléchargements publics sont fournis sans les tickets de votre organisation.

Version d’évaluation. La qualification fonctionnelle sous Windows et les mesures sur un portail réel restent à effectuer.
