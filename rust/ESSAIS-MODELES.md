# Choix des modèles et recherche seule

Le catalogue court garde au plus trois choix qui tiennent en mémoire. La première place suit le profil matériel de la gamme Qwen. Les deux autres permettent de comparer Granite Micro et Gemma E4B. Si l’un est indisponible, le catalogue essaie une autre taille de sa famille et vérifie aussi la mémoire disponible. Un modèle à l’essai nécessite une sélection manuelle. L’application conserve le choix déjà enregistré et le catalogue détaillé.

## Essai du 26 décembre 2026

Les deux séries ont utilisé les six mêmes questions fictives de l’épreuve 1. Le banc du cœur de l’assistant s’exécute sans OpenCode. La note mesure la solution retrouvée, avec un crédit partiel. La décision vérifie si le bon cas vient en premier ou, en l’absence de précédent, si l’assistant évite de désigner un cas.

| Configuration | Note sur 100 | Bonnes décisions | Médiane observée |
| --- | ---: | ---: | ---: |
| Recherche sans moteur | 75 | 3/6 | Moins de 1 s |
| Granite 4.0 Micro | 67 | 2/6 | 41 s |
| Qwen3.8 4B distillé | 58 | 2/6 | 19 s |
| MiniCPM5 15B A2.5B | 58 | 2/6 | 52 s |
| Granite 4.2 8B | 58 | 2/6 | 116 s |
| Gemma 4 E4B | 50 | 2/6 | 18 s |
| Gemma 4 12B | 50 | 2/6 | 310 s |

Le [test des six modèles](https://github.com/M4D135/GLPI-Pilot/actions/runs/51930869284) précède l’élargissement de la recherche dans les suivis. Il emploie les moteurs du pack v6.0.0, le réglage fidèle et la profondeur équilibrée sur des machines Windows distinctes. L’[épreuve sans moteur](https://github.com/M4D135/GLPI-Pilot/actions/runs/51933764276) est postérieure à ce changement et tourne sur Linux. Les conditions diffèrent. On ne peut pas isoler l’effet du modèle, estimer les temps sur le poste de travail ou déduire un classement général de ces six cas.

Sur les 60 questions sans moteur, 31 décisions sont justes. Le bon ticket arrive en tête pour 16 des 45 demandes qui ont un précédent. Sur les 15 autres, aucun cas n’est affirmé. Aucun ticket caché n’a invalidé une question.

## Avant de choisir un modèle par défaut

Rejouer les 60 demandes sur la même révision, le même matériel et avec les mêmes données. Comparer les branches avec et sans rédaction sur les mêmes passages. Examiner séparément les décisions, les citations, la confidentialité et les délais. Une solution retenue dans le jeu d’essai peut être une piste parmi plusieurs. Par exemple, un écran noir en partage de réunion peut avoir plusieurs causes. Un classement automatique ne suffit pas à valider un geste sur le poste.
