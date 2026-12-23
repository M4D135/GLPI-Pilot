# GLPI-Pilot 5.9.22 pour Windows x64

## Mettre à jour

Depuis une version 5.9.11 à 5.9.21, préversion comprise, fermez GLPI-Pilot. Extrayez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.22/GLPI-Pilot_5.9.11-vers-5.9.22_Windows-x64.zip) sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe. Acceptez le remplacement des fichiers. Les modèles déjà installés restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste. Une ancienne note `wad/docs/RELEASE-*.md` peut rester dans la copie ; c’est normal, le correctif ne supprime pas les fichiers.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v5.9.22).

Cette version contient aussi [les nouveautés de la 5.9.21](RELEASE-5.9.21.md), restée en préversion.

## Dépanner à partir des échanges d’un ticket

Pour un dépannage, l’Assistant cherche d’abord des tickets GLPI comparables et lit leurs suivis, pas seulement la rubrique Solution. Un suivi peut donc servir de preuve quand la Solution est vide ou réduite à « Résolu ». Un cas qui correspond mieux passe avant un cas plus récent. Les droits sont revérifiés avant toute citation.

## Préciser une demande vague

Une demande comme « Problème de VPN » reçoit d’abord une question. Votre réponse complète la demande, puis la recherche commence.

## Corriger une réponse

Écrivez « C’est pas bon » pour corriger la réponse et relancer la recherche. Rien n’est retenu sans votre accord. Une correction retenue reste sur ce poste, ne s’applique qu’à un cas comparable et peut être oubliée.

## Quand la rédaction échoue

Le temps de rédaction est limité, sans compter le démarrage du modèle. En cas d’échec, l’Assistant montre les passages vérifiés comme des pistes, sans lancer un autre modèle. Le détail de la réponse indique le temps passé à chaque étape.

## Autres corrections

- Sur un ordinateur équipé d’un processeur Intel Xeon récent (calcul matriciel AMX), le modèle local ne s’arrête plus lorsqu’un modèle est libéré.
- Un suivi privé gardé dans la bibliothèque n’est plus repris dans une réponse. L’Assistant dit seulement qu’il existe et qu’il se lit dans GLPI.
- Avec GLPI 12, un suivi privé est maintenant reconnu comme privé.
- `Assembler.cmd` fonctionne aussi lorsqu’il est lancé depuis PowerShell 7.

Les contrôles portent sur des tickets fictifs et un portail simulé. Ils ne mesurent ni la couverture réelle de votre cache ni la durée d’une demande sur votre poste.
