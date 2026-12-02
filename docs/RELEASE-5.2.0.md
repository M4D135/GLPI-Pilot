# GLPI-AIPilot 5.2.0 · Un agent qui observe puis décide, un banc qui mesure le moteur

La 5.2.0 remplace la boucle de l’agent par un harnais qui observe le résultat de chaque opération avant de décider de la suivante, et donne au banc d’essai de quoi mesurer avant de changer. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache et les modèles installés sont conservés.

## Un agent qui observe puis décide

- Après chaque opération, le modèle reçoit une observation courte : l’outil, le nombre de résultats, les fiches lues, ou la cause d’un refus. Il choisit alors l’opération suivante ou s’arrête.
- Le mode **Rapide** fait une opération, comme avant. **Équilibré** en fait trois au plus et **Approfondi** six, dans un temps limité par demande.
- Un plan invalide est redemandé une fois au modèle, avec le motif du rejet. En Équilibré et Approfondi, une citation introuvable dans la source est redemandée une fois, avec le rappel de la règle.
- Un refus de GLPI, par exemple un ticket introuvable, revient au modèle comme une observation tant que la session et le périmètre tiennent. Un changement de session ou de périmètre arrête toujours la demande.
- Quand la recherche s’arrête sur une limite d’opérations, de temps, ou parce que le modèle se répète, la conversation l’indique. La réponse s’appuie alors sur les observations déjà faites.

Les règles ne changent pas : une citation affichée est le texte exact de la source, et aucune modification de GLPI ne part sans aperçu et confirmation.

## Mesurer avant de changer

- **Générer depuis l’historique** construit jusqu’à 200 questions depuis les tickets résolus de la bibliothèque. Chaque question attend son ticket parmi les sources. Elles sont toutes confidentielles : ni titre ni numéro ne sort dans le rapport à transmettre, qui donne seulement le taux de tickets retrouvés.
- Le banc lit les temps réels du moteur pour chaque génération : chargement du modèle, lecture du prompt, génération, tokens par seconde.
- **Réglages du moteur pour ce passage** essaie d’autres valeurs de fils de calcul et de lots, sans changer le réglage habituel.

La [notice du banc d’essai](Banc-Relais.md) détaille ces trois nouveautés.

## Limites

- Le harnais est vérifié par des contrôles avec un modèle scripté et sur un portail GLPI synthétique. L’usage que fait un vrai modèle de 2B à 9B des observations reste à mesurer avec le banc sur votre GLPI.
- Chaque opération supplémentaire coûte une génération du modèle. Sur un processeur de portable, les modes Équilibré et Approfondi sont plus lents que le mode Rapide.
