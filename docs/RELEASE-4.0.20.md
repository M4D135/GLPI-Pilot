# GLPI Pilot 4.0.20 · Historique complet pour Relais

Pour compter les tickets accessibles au compte connecté, ouvrir **Données → Préparer la collecte pour Relais**, choisir **Historique complet GLPI** et cliquer sur **Prévisualiser le périmètre**. Pilot lit le total courant, réinitialise la recherche GLPI, applique **Statut = Tous** puis relève le nouveau total. Les tickets résolus et clos des entités actives sont inclus. La prévisualisation restaure ensuite la recherche précédente.

Si le total dépasse les limites de lecture, **Régler les limites de collecte** permet d’ajuster le nombre de lignes et de pages. **Mettre à jour** lance la lecture des fiches. Le journal indique le total annoncé par GLPI et le nombre d’identifiants distincts lus. La vérification finale compare les identifiants des deux passages.

Après **Exporter pour Relais**, le bilan indique le nombre de tickets résolus ou clos exportés et le nombre de fragments encore disponibles avant le plafond du format. Le fichier conserve le format `.relais` v1. [Guide de collecte](Collecte-ciblee.md) · [Format et compteurs d’export](Format-export-Relais.md)
