# GLPI-Pilot 5.9.21 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 5.9.20, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.21/GLPI-Pilot_5.9.11-vers-5.9.21_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste. Une ancienne note `wad/docs/RELEASE-*.md` peut rester dans la copie ; c’est normal, le correctif ne supprime pas les fichiers.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.21).

## Lire la FAQ sans attendre la rédaction

Dans le profil Utilisateur, si l’Assistant ne parvient pas à rédiger sa réponse, il affiche jusqu’à quatre articles de FAQ publiés et vérifiés pendant la recherche. Les tickets et les documents internes ne sont pas montrés à ce profil.

## Obtenir une liste de tickets entière

Une demande comme « Recherche les tickets clos dont le titre contient Imprimante » affiche toute la page de résultats, chaque ticket avec sa source. Si d’autres tickets existent, demandez la suite.

## Retrouver un incident par son titre

Le mot « bourrage » est reconnu comme une panne. Un titre qui reprend au moins deux mots précis de la demande, comme la marque et le problème, est retenu même s’il ne nomme pas l’appareil. La recherche peut donc s’arrêter plus tôt sur un titre proche : vérifiez la source citée.

## Autres corrections

- Une question sur la marche à suivre d’un ticket nommé n’est plus traitée comme une simple demande d’état.
- Une solution réduite à « Résolu » ou « Clos » est traitée comme une clôture administrative, pas comme une procédure.
- Si aucune fiche n’a été relue, l’Assistant ne parle plus de « fiches relues ».
- Après une mise en veille, une collecte interrompue reprend avant toute autre lecture automatique de GLPI.
- La création d’un MasterPack n’est plus refusée à tort à cause d’un transfert inexistant.
- Dans le banc de mesure, un réglage refusé est signalé à côté du formulaire.

Les contrôles portent sur des tickets fictifs et un portail simulé. Ils ne mesurent ni la couverture réelle de votre cache ni la durée d’une demande sur votre poste.
