# Lot P — passages montrés pendant la rédaction

## Pourquoi

Depuis la 5.8, chaque tour de chat suit la règle de preuve stricte. Un modèle qui rédige n’affiche alors rien avant d’avoir fini : un texte partiel pourrait dire ce que la barrière de preuve retirera ensuite. Avec le 9B, la personne attend 39 à 49 s devant « J’écris ».

Une réponse à preuve stricte est pourtant surtout faite des passages trouvés. L’application sait déjà les citer sans modèle, étape par étape, telles qu’elles sont écrites.

## Ce qui change

- Juste avant d’appeler le modèle qui rédige, l’application montre les étapes des passages trouvés, exactement comme elle les citerait sans modèle (`RelaisAnswer.Quote`).
- Le bloc est marqué « Passages trouvés · le modèle vérifie sa réponse ». La réponse finale le remplace.
- Rien n’est montré quand la citation sans modèle ne montrerait rien : aucune pièce sûre, ou une suite après une réponse qui n’a pas suffi.
- Si le modèle ne retient rien et que l’agent continue de chercher, le bloc est retiré.
- Ne changent pas :
  - le contenu de la réponse finale ;
  - les droits ;
  - les citations ;
  - la vérification des sources.
- Le banc note `passagesMs`, le délai avant ces passages, et sa médiane.

## Couvert et non couvert

Couvert :
- la bibliothèque locale (`RelaisAnswer.AskAsync`) ;
- la réponse en direct (`WriteRelaisAsync`).

Non couvert :
- la reprise d’une réponse précédente (`RetellAsync`, `RetellRelais`), déjà faite de citations ;
- le parcours OpenCode ;
- la conversation sans recherche.

## Mesure à faire

Sur le poste de 32 Gio, avec le banc (étape R4 du reclasseur), comparer `passagesMs` à la durée totale. Le gain attendu est la durée de rédaction, `ecritureMs`.

## Vérification sur le Mac, 11 décembre 2026

- `tests/TicketResolutionChecks` : 78 contrôles sur 78. Le contrôle de la réponse vérifie que, sous la preuve stricte, les passages sont montrés une fois, avant l’appel d’écriture, et pas hors de la règle ni pour un modèle qui cite. Celui du banc vérifie `passagesMs` dans une ligne et `passagesMedianeMs` dans les totaux.
- Écrans de l’assistant (`relais-ui.cjs`) : le bloc et son libellé, l’absence de bouton et d’une autre demande, le retrait par un texte vide, le remplacement par la réponse finale.
- Banc Python : 8 tests, dont la ligne « Passages montrés avant la rédaction ».
- Code écrit par le Spark à partir de ce cahier, relu et corrigé par Claude.
