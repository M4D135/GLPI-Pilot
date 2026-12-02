# GLPI-AIPilot 5.1.0 · Choisir son modèle et mesurer l’agent

La 5.1.0 rend les modèles téléchargeables depuis l’application, conseille le modèle selon la mémoire du poste et ajoute un banc d’essai qui mesure l’agent sur votre propre GLPI. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache et les modèles déjà installés sont conservés. Le [guide de la 5.0.0](RELEASE-5.0.0.md) reste la référence pour les profils et le déploiement.

## Choisir et télécharger un modèle

Dans **Agent GLPI**, le panneau **Modèle local** liste chaque modèle du catalogue avec sa taille, la mémoire vive qu’il demande et un avis pour le poste.

| Modèle | Téléchargement | Mémoire vive pour une génération |
| --- | ---: | ---: |
| Qwen3.5-2B · Q4_K_M | 1,3 Go | 1,9 Gio mesurés |
| Qwen3-4B-Instruct-2507 · Q4_K_M | 2,5 Go | 3,7 Gio estimés |
| Qwen3.5-9B · Q4_K_M | 5,7 Go | 8,2 Gio mesurés |
| Qwen3.8-27B · UD-IQ3_XXS | 10,9 Go | 11,7 Gio estimés |

- **Conseillé pour ce poste** désigne le modèle le plus capable que la mémoire du poste fait tourner. Un portable de 16 Gio avec une dizaine de gigaoctets libres reçoit le 9B. Le même portable chargé reçoit le 4B.
- **Mémoire juste** signale un modèle qui occupe plus de 40 % de la mémoire installée. **Trop lourd pour ce poste** signale un modèle qui en demande plus de 70 %.
- **Télécharger** lance la réception en arrière-plan. Les questions et les autres écrans restent disponibles. La ligne montre la progression et propose **Interrompre**. Un téléchargement interrompu reprend où il s’est arrêté.
- Le modèle reçu et vérifié par son empreinte SHA-256 devient le modèle utilisé. **Utiliser** revient à un autre modèle installé.

On peut donc commencer avec le pack 2B de la release, puis passer à un modèle plus capable depuis l’application.

Correctif : dans la 5.0.0, le bouton de téléchargement n’apparaissait pas pour un autre modèle dès qu’un modèle était installé.

## Mesurer l’agent sur son GLPI

Le panneau **Banc d’essai de l’agent** rejoue une liste de questions dans GLPI en direct, avec le modèle et le raisonnement choisis. Il chronomètre chaque étape, juge chaque réponse selon les critères écrits avec la question et ne prépare aucune modification.

- **Questions de démarrage** lance dix questions génériques. **Charger des questions…** utilise votre propre fichier.
- Chaque passage écrit un rapport à transmettre et un journal complet. Le rapport contient les verdicts, les durées et les outils choisis. Il ne contient aucun texte lu dans GLPI. Le journal complet reste dans les données locales du poste.
- Rejouer le même fichier avec un autre modèle ou un autre raisonnement donne une comparaison question par question.

La [notice du banc d’essai](Banc-Relais.md) décrit le format des questions, les critères et la lecture du rapport.

## Recherche de solutions plus fiable

- Quand la bibliothèque locale n’a pas de solution, l’agent cherche dans les titres GLPI un mot à la fois, les codes d’erreur d’abord, puis lit les deux fiches les plus proches de la question. La 5.0.0 envoyait jusqu’à huit mots comme une seule expression, que GLPI ne retrouvait presque jamais dans un titre.
- Les solutions sont classées par pertinence sur tous les candidats trouvés. Le classement s’arrêtait aux huit premiers.
- Une solution longue est corroborée en entier dans GLPI. Elle était réduite à sa première phrase, ou écartée.
- Une citation qui ne diffère de la source que par des espaces ou des retours à la ligne est acceptée. La citation affichée reste le texte exact de la source.

## Conversation et commandes

- Une demande interrompue, un délai du modèle ou un refus de GLPI ne ferment plus la conversation : les sources des tours précédents restent ouvrables et la conversation se poursuit. Un changement de session ou de périmètre la ferme toujours.
- « Passe le ticket #42 en attribué » et « en planifié » sont reconnus. « En cours » seul demande une précision.
- Une réponse du modèle trop longue est signalée comme telle.

## Limites

- Les mémoires indiquées valent pour une génération avec le contexte actuel de 4 096 tokens. La latence dépend du processeur : le 9B prend environ quatre fois plus de temps que le 2B sur un processeur de portable.
- La génération de texte utilise le processeur. Le NPU Intel sert au routeur d’intentions.
- Le banc d’essai couvre les profils Technicien et Administrateur.
