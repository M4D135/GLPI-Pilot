# GLPI-Pilot 5.9.6 · Actualisation et pagination

Version privée pour essai manuel sous Windows x64. Extrayez le ZIP dans un nouveau dossier et gardez `wad` à côté de `GLPI-Pilot.exe`. Le pack inclut KBZA et ne doit pas être redistribué.

## Choisir ce que GLPI lit

| Action | Données demandées |
| --- | --- |
| GLPI Live, retour depuis le cache, actualisation en direct et collecte courante | La recherche GLPI avec ses filtres et ses limites configurées |
| Données → Actualiser tout l’historique | Tous les statuts visibles dans les entités actives, hors corbeille |
| Collecte maître | L’index et les contenus selon le mode de collecte choisi |

Les commandes courantes pouvaient lancer un inventaire de tous les statuts. Le relevé précédent restait affiché comme terminé pendant la nouvelle lecture. Une attente répétée dans le journal pouvait alors donner l’impression que la même page était sans cesse relancée.

## Vérification manuelle

1. Depuis un cache local, revenez à GLPI Live avec une recherche filtrée. Comparez les résultats à la liste affichée dans GLPI. Le compteur de l’ancien relevé doit disparaître pendant la collecte.
2. Dans Données, demandez tout l’historique sur une liste de plusieurs pages. Le journal doit indiquer chaque page lue et le cumul. Sur une page lente, la durée augmente dans la barre du bas et le journal signale l’attente une seule fois pour cette page.
3. Annulez durant une lecture puis vérifiez que le relevé précédent reste consultable. Relancez explicitement la lecture pour la terminer.
4. Si le lien suivant contient plusieurs positions ou propose une page au-delà du total, la lecture doit s’arrêter sans demander ce lien. Une lecture incomplète ne doit pas remplacer le relevé par un historique annoncé comme complet.

Aucun délai supplémentaire ne coupe les requêtes GLPI lentes. Une page qui reste en attente peut toujours être annulée. La validation sur le poste Windows reste à faire.

[Guide de l’Assistant et des essais de la 5.9.5](RELEASE-5.9.5.md) · [Suivi des 120 demandes](Etat-5.9.5.md)
