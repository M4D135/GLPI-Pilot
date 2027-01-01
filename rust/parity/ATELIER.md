# Contrôle des propositions Atelier

Le registre [ATELIER.tsv](ATELIER.tsv) suit les 160 propositions indépendamment des 537 opérations de la [matrice 6.4](LECTURE.md). Les chemins partent de `rust/portal/src`. Un élément à examiner peut déjà disposer de code. Une proposition partielle garde au moins un critère à exercer ou à réaliser.

| État | Nombre |
| --- | ---: |
| vérifiée | 7 |
| partielle | 8 |
| à examiner | 145 |

## Commandes de lecture

VU04 reste partielle. Le Trio conserve le libellé des statuts. Après chaque reconstruction de la barre de fiche, les boutons de navigation retrouvent un nom accessible et une infobulle. Le contrôle du bureau remplace les boutons Précédent et Suivant et vérifie leur nom. La distinction des statuts en niveaux de gris et au lecteur d’écran reste à éprouver.

## Bureau personnalisable

VU07 reste partielle. Le [bureau](BUREAU.md) conserve trois dispositions, les onglets et les épingles. Le menu change de côté, sa largeur se règle au pointeur ou au clavier et les lignes de 24 à 56 px sont réglables par pixel. Le contrôle WebView2 distingue les icônes de détachement et de restauration et vérifie que le détachement du volet Liste conserve la saisie. Le rattachement automatique des colonnes à chaque écran et le débranchement physique restent à démontrer.

## Écran compact

Le parcours de la fenêtre d’origine du lot 73 passe avec et sans assistant. Il active le mode compact dans les outils du tableau, fixe WebView2 à 1366 × 768 et à l’échelle 1, compte les lignes entières au-dessus de la barre d’état et vérifie les deux bandes de commandes au maximum. Il essaie aussi les détails par ligne, le repli à 200 % et le retour à la présentation initiale. Ce dernier contrôle de largeur ne couvre pas à lui seul tout le parcours VU03.

## Relevés et brouillons

- CO01 conserve la date de l’observation sur la liste et la fiche. La date de relecture d’une fiche ne rajeunit pas le relevé. Une page isolée, un décompte incohérent ou un périmètre instable restent signalés. Le profil demandeur ne reçoit aucun détail dans ces indicateurs.
- RC05 demande une évaluation au moteur de comparaison avant de montrer les compteurs. Une fiche incomplète, une date indéterminée ou une rupture de périmètre suppriment la possibilité de consulter les anciennes différences. Le contrat de référence sans cette option reste inchangé.
- RC02 mémorise aussi le déplacement du curseur et le sens de sélection dans le magasin chiffré du profil. Le test de récupération termine le processus rédacteur dès la confirmation de la sauvegarde. Un autre processus rouvre le brouillon et teste les refus sur un autre profil, une autre visibilité et un autre ticket. La frappe avant confirmation de sa sauvegarde reste susceptible d’être perdue.

Le test Windows du lot 77 a exécuté le scénario de la fenêtre dans Edge isolé, sans réseau ni hôte GLPI. Il exerce les modules embarqués de la liste, de la fiche et de la comparaison avec un interlocuteur fictif. Le test Rust a aussi rouvert le brouillon après la sortie du processus et vérifié le masquage des compteurs. Ces preuves portent sur CO01, RC02 et RC05. La recette complète de WebView2 reste distincte.

## Bandeau d’appel

Le lot 79 sépare les incidents du site des dossiers de l’appelant. Une liste d’homonymes ne dévoile aucun incident. Après sélection, chaque ligne de la personne doit indiquer le même site et la même entité si elle existe. Une colonne de type explicite et un statut actif connu sont nécessaires. Le panneau ne reprend ni les noms de tiers, ni leur poste, ni le texte de leurs fiches. Les numéros ambigus, même au-delà de la page, ne sont pas cliquables.

Le compte rendu permet de choisir le ticket de destination. Toute modification invalide l’aperçu. Après confirmation, un brouillon de nouvelle demande conserve la description à part, sous le ticket ayant servi de point de départ. Le bouton n’ouvre aucun formulaire distant et ne soumet aucune donnée. La nouvelle demande reste un brouillon local.

Le contrôle Windows du lot 79 a vérifié la sélection entre homonymes, le masquage des informations d’un autre site, la séparation entre note et description et le refus de réutiliser une confirmation après changement de cible. Edge a rejoué le bandeau embarqué avec des données fictives. AP01 et AP02 sont vérifiées dans ce périmètre.

## Suivis, tâches et reçus du lot 81

La fiche demande de choisir entre note interne et réponse publique pour un suivi ou une tâche. Ce choix contraint l’aperçu. Il ne modifie aucun champ de confidentialité du serveur. L’inspecteur lit le formulaire et le client refuse toute divergence ou visibilité indéterminée. Un changement de visibilité prépare un nouveau champ sans reprendre le texte, les pièces jointes ou la pile d’annulation. Le changement de profil ferme l’aperçu.

Les saisies sont conservées dans un espace chiffré par contexte, identité, rôle, ticket, type d’action et visibilité. Elles restent séparées des brouillons génériques et de la liste des textes non envoyés. La dernière saisie peut avoir déjà été envoyée. Sa reprise nécessite une action explicite et invite à vérifier les reçus. Une sauvegarde refusée empêche le changement de visibilité et laisse le texte à l’écran.

Le parcours Edge de la fenêtre vérifie les changements de visibilité, un refus de sauvegarde, une réponse tardive, les aperçus et les trois issues de rapprochement après coupure. Il utilise un interlocuteur fictif. La lecture du vrai formulaire du site de test relève du parcours WebView2 isolé. Ce dernier ajoute successivement un changement de visibilité, un retrait de la commande et une pièce jointe fictive entre l’aperçu et le contrôle précédant la confirmation. Il vérifie que le nombre de soumissions reste nul pour ces trois essais.

## Contrôles de réponse du lot 83

Le rejeu Windows du lot 82 a passé les contrôles de visibilité et de rapprochement, avec 87 appels de préparation et de confirmation, 45 de rapprochement et 35 de récupération. Le contrôle des reçus dans la fenêtre et la réouverture après interruption couvrent RP03. Une correspondance textuelle reste un indice.

Le lot 83 ajoute une lecture de la fiche avant de présenter l’aperçu d’un suivi ou d’une tâche. Le navigateur compare le traitement, les acteurs, les droits et le formulaire. Ce premier contrôle ne reçoit ni le texte du brouillon ni le code de soumission. Le contrôle final recommence au moment de la confirmation. Le nom des destinataires de notification reste inconnu.

La commande « Relire localement » vérifie le texte sur ce poste. Un rendez-vous peut être ajouté puis parcouru champ par champ. La détection tient compte des citations et des caractères sur deux unités UTF-16. Les champs obligatoires en attente bloquent l’aperçu. Une pièce annoncée sans fichier déclenche un avertissement. L’envoi de fichiers reste exclu.
