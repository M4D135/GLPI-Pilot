# GLPI-Pilot 5.9.13 pour Windows x64

## Un cache pour l’Assistant, indépendant du tableau actif

Sur un poste Technicien ou Administrateur, ouvrez votre session GLPI en direct et laissez GLPI-Pilot ouvert. La synchronisation démarre automatiquement pendant les périodes disponibles. Vous pouvez quitter la page Assistant. L’application interrompt les lectures pour laisser passer une question. Fermer l’application arrête le travail. La reprise utilise les points enregistrés sur le disque.

Dans **Accueil** ou **Données**, suivez **Historique de l’Assistant**. Les lignes du tableau correspondent à la recherche affichée, souvent les tickets actifs. Le total du portail est le dernier comptage tous statuts. Le panneau de l’Assistant sépare les titres indexés des fiches relues et confirmées. La pause manuelle persiste sur le poste.

- L’inventaire parcourt les statuts accessibles dans les entités autorisées, toutes dates, hors corbeille, par pages de 1 000 au maximum. Chaque page validée alimente la recherche par mots. Les titres servent de pistes. Un changement de compte, profil ou entités exige une nouvelle vérification. Si GLPI ne fournit pas de preuve de périmètre, la synchronisation se suspend.
- L’application récupère ensuite le contenu accessible par lots de 25 fiches au maximum, y compris les suivis, tâches, historiques et solutions. Les pièces jointes restent des références. Les fiches incomplètes sont signalées puis réessayées. Les résolutions doivent être documentées. Le modèle reçoit le mode de recherche et doit distinguer un exemple d’un diagnostic établi.
- La recherche par mots fonctionne pendant la préparation de BGE. L’indexation par le sens prend du temps sur un portable. Le nombre de fiches confirmées ne mesure pas l’avancement des vecteurs.
- Le passage initial peut durer plusieurs jours sur un grand portail. L’estimation de lecture du tableau ne couvre pas l’ouverture des fiches. Le temps dépend du réseau, du portail et du poste. Les lectures sont séquentielles. Prévoyez de l’espace pour la base, les index et les modèles.
- Après la première liste, le programme vérifie les modifications environ toutes les 30 minutes disponibles. Il repart du début du passage précédent avec un recouvrement de dates. Les versions inchangées sont conservées. Sans date visible, les lignes signalées par le filtre de modification peuvent nécessiter une nouvelle vérification. Une comparaison complète des titres au moins hebdomadaire lorsque le poste est disponible permet de détecter les retraits. Si le filtre de modification est refusé, la liste est comparée quotidiennement. Une suppression n’est prise en compte qu’après un inventaire vérifié.
- **Actualiser tout l’historique** reste une commande distincte qui remplace le tableau. La version 5.9.13 peut en récupérer les titres après vérification des limites, de l’ordre et du périmètre. Un ancien tableau ou un CSV seul ne prouve pas cette couverture.

## Préparer une copie pour des collègues

1. Sur le poste de référence, terminez de préférence la synchronisation. Vérifiez le nombre de fiches à jour et les éventuelles reprises en attente.
2. Ouvrez **Réglages → Diffuser cette version**. Sélectionnez les modèles installés et celui à utiliser au premier démarrage.
3. Le cache est facultatif. Pour le joindre, ouvrez la session technique d’origine et confirmez que chaque destinataire peut consulter tout le contenu. Le pack emporte les titres présents dans l’index automatique, ses vecteurs de titres disponibles et les seules fiches confirmées exportables de ce périmètre. Une copie partielle reste partielle.
4. Choisissez un dossier de destination sur un disque disposant de la place nécessaire. Attendez la fin de la copie et des contrôles. Transmettez le dossier **MasterPack-GLPI-…** entier, sur un support interne adapté.
5. Le collègue copie le dossier sur son disque et ouvre **GLPI-Pilot.exe**. Un profil neuf reçoit les réglages fournis. Sur un profil existant, examinez la configuration proposée. Chaque personne se connecte avec sa propre session GLPI.
6. Sur un nouveau poste, le logiciel vérifie l’empreinte du cache et l’installation GLPI. Avec un compte ou un périmètre différent, il demande de confirmer l’autorisation d’utiliser la copie ou de repartir de GLPI. La liste est alors contrôlée en arrière-plan pour ce compte. Ce contrôle peut prendre du temps. Les fiches déjà confirmées et de même version sont réutilisées. Un historique automatique existant reste prioritaire sur celui du pack.

**Le cache de diffusion contient des données privées en clair.** Réservez ce dossier aux personnes disposant des mêmes autorisations. Une confirmation dans le logiciel ne protège pas les fichiers contre la lecture directe. Ne déposez jamais ce dossier sur un dépôt public. L’empreinte vérifie l’intégrité du fichier, pas l’identité de l’émetteur.

La copie comprend l’application, les composants hors ligne, les modèles choisis et les paramètres transférables du portail, de l’interface et de la collecte. Les mots de passe, sessions navigateur, conversations KBZA, préprompts personnalisés, documents personnels, chemins locaux et recherches mémorisées ne sont pas repris.

## Installer la mise à jour

Depuis un pack complet 5.9.11 ou 5.9.12, fermez GLPI-Pilot après la fin des opérations en cours. Extrayez le ZIP du correctif cumulatif à côté de GLPI-Pilot.exe sur une copie de votre dossier et acceptez le remplacement des fichiers. Conservez les dossiers wad et models. Pour les versions plus anciennes, utilisez le pack complet dans un nouveau dossier.

Version d’évaluation. La qualification fonctionnelle sur un poste Windows connecté au portail reste manuelle. Aucune durée de synchronisation ni couverture du portail réel n’est certifiée par la compilation.
