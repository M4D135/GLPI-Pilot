# GLPI-Pilot 5.9.15 pour Windows x64

## Mettre à jour

Depuis la 5.9.11, 5.9.12, 5.9.13 ou 5.9.14, fermez GLPI-Pilot et extrayez le correctif cumulatif sur une copie du dossier existant, à côté de `GLPI-Pilot.exe`. Acceptez les remplacements. Conservez `wad` et `models`. Pour une installation plus ancienne ou un nouveau poste, assemblez le pack complet et extrayez-le dans un nouveau dossier.

## Retrouver la résolution d’un ancien ticket

Décrivez le produit, le symptôme et, si possible, le code d’erreur. Le chat technique peut retrouver un ticket dont le titre mentionne l’application et dont une tâche ou un suivi mentionne le code. Il vérifie la fiche dans la session GLPI en cours avant de s’appuyer sur le passage.

Pour un incident précis, une résolution comparable et vérifiée peut suffire. Pour demander une recherche plus large, précisez « recherche à nouveau dans tous les tickets ». Un ticket fermé faute de réponse ne suffit pas à prouver une résolution.

Si une solution ne fonctionne pas, utilisez **Ça n’a pas suffi** dans la conversation en cours. L’Assistant reprend le problème initial, examine les pistes restantes et écarte les réponses déjà proposées à l’identique. **Continuer** reprend les lectures en attente tant que le contexte de la session le permet. La durée de génération sur CPU ne compte plus comme une période d’inactivité. Les droits, les changements d’identité et la validité des pages GLPI restent contrôlés.

## Comprendre l’avancement

- **Total GLPI** indique le nombre de tickets annoncé dans les entités accessibles, tous statuts hors corbeille.
- Le **tableau** conserve les filtres de la recherche affichée. L’index de titres et les fiches complètes avancent séparément en arrière-plan.
- Dans l’Assistant, le suivi indique les recherches et les fiches effectivement relues pour la question. Un même ticket peut apparaître dans plusieurs recherches. Les totaux ne s’additionnent pas.
- Le volet **Activité OpenCode** permet de relire les étapes puis de revenir au direct. Les observations et les sources sont présentées séparément.

La collecte favorise les tickets résolus et clos, tout en réservant des places aux autres statuts, aux fiches anciennes et aux reprises. La file enregistre chaque validation avec la fiche. Une interruption laisse les autres lectures en attente. L’index BGE écrit les vecteurs par lot.

Après un inventaire long, une passe de rattrapage peut démarrer immédiatement. Quand GLPI refuse le filtre de modification, l’application effectue des inventaires périodiques et réessaie ce filtre après sept jours. Une modification sans changement visible dans la liste et sans date exploitable peut échapper à la détection.

## Préparer une copie pour ses collègues

1. Enregistrez les réglages, puis ouvrez **Réglages → Diffuser cette version**.
2. Sélectionnez les modèles installés et le modèle par défaut. Choisissez si le portail doit être préconfiguré.
3. Pour inclure les données déjà disponibles, ouvrez la session GLPI correspondante, conservez le portail et contrôlez les nombres de titres et de fiches. Confirmez que tous les destinataires sont habilités à consulter l’ensemble des données copiées.
4. Choisissez le dossier de destination. Attendez la fin de la copie et de la vérification des fichiers avant de transmettre le dossier complet.

**Le cache est en clair.** Le nom `MasterPack-GLPI-PRIVE` identifie une copie contenant des tickets. Réservez-la à un emplacement et à des destinataires autorisés. Gardez cette copie hors des publications publiques. La relecture des gros fichiers sur le disque cible prend du temps, notamment sur une clé USB.

Cette version d’évaluation reste à qualifier manuellement sur Windows et sur le portail de destination.
