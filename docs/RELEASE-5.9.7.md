# GLPI-Pilot 5.9.7 · Assistant et collecte GLPI

Version privée pour essais manuels Windows x64. Fermez la version précédente et extrayez le ZIP dans un nouveau dossier. Gardez le dossier `wad` à côté de `GLPI-Pilot.exe`. Le composant privé KBZA ne doit pas être redistribué.

## Retrouver la liste courante

Si une ancienne collecte a laissé le critère **Statut** sur **Tous**, arrêtez la collecte, ouvrez la liste des tickets dans GLPI et réappliquez votre recherche habituelle. Vérifiez le nombre de résultats avant de revenir à GLPI Live. La mise à jour ne peut pas retrouver un filtre déjà perdu.

Pour la collecte courante, l’application vérifie si la session a gardé une liste sans autre filtre que **Statut = Tous**. Si le nombre de tickets atteint dix fois le nombre de lignes du relevé précédent et que la liste couvre plusieurs pages, elle s’arrête avant l’extraction. Cette précaution vise les adresses sans paramètres de recherche, sans total imposé, avec un relevé précédent disponible. Les commandes explicites **Exporter la recherche affichée** et **Actualiser tout l’historique** restent accessibles dans **Données**.

## Points à vérifier sur le poste

- **Assistant** · Ouvrez et repliez Mes conversations, réduisez la fenêtre, puis changez le zoom. Vérifiez que le champ de saisie et le bouton d’envoi restent utilisables. Quand la largeur disponible descend sous 820 pixels CSS, les conversations passent au-dessus du chat.
- **Historique** · Si vous avez besoin de tous les statuts, vérifiez l’avancement avec le numéro de page, le cumul des tickets et le temps estimé à partir de la troisième page. La durée dépend du serveur et peut varier.
- **Arrivée de tickets** · La hausse du total pendant le changement de taille de page est acceptée pour l’inventaire complet si les premières lignes restent dans le même ordre croissant, les critères, les colonnes et le périmètre sont identiques et les limites sont respectées. Une variation du total à elle seule n’interdit plus de restaurer le filtre précédent. Contrôlez la confirmation dans le journal.
- **Réseau** · Vérifiez séparément l’accès à GLPI et l’accès au dépôt de modèles. Si le DNS ne résout pas une adresse, vérifiez la connexion au réseau attendu sur le poste.

Compilation Windows x64 depuis macOS. Validation fonctionnelle et visuelle à réaliser manuellement. [Version précédente](RELEASE-5.9.6.md)
