# Contrôle des propositions Atelier

Le registre [ATELIER.tsv](ATELIER.tsv) suit les 160 propositions indépendamment des 537 opérations de la [matrice 6.4](LECTURE.md). Les chemins partent de `rust/portal/src`. Un élément à examiner peut déjà disposer de code. Une proposition partielle garde au moins un critère à exercer ou à réaliser.

| État | Nombre |
| --- | ---: |
| vérifiée | 1 |
| partielle | 9 |
| à examiner | 150 |

## Écran compact

Le parcours de la fenêtre d’origine du lot 73 passe avec et sans assistant. Il active le mode compact dans les outils du tableau, fixe WebView2 à 1366 × 768 et à l’échelle 1, compte les lignes entières au-dessus de la barre d’état et vérifie les deux bandes de commandes au maximum. Il essaie aussi les détails par ligne, le repli à 200 % et le retour à la présentation initiale. Ce dernier contrôle de largeur ne couvre pas à lui seul tout le parcours VU03.

## Relevés et brouillons

- CO01 conserve la date de l’observation sur la liste et la fiche. La date de relecture d’une fiche ne rajeunit pas le relevé. Une page isolée, un décompte incohérent ou un périmètre instable restent signalés. Le profil demandeur ne reçoit aucun détail dans ces indicateurs.
- RC05 demande une évaluation au moteur de comparaison avant de montrer les compteurs. Une fiche incomplète, une date indéterminée ou une rupture de périmètre suppriment la possibilité de consulter les anciennes différences. Le contrat de référence sans cette option reste inchangé.
- RC02 mémorise aussi le déplacement du curseur et le sens de sélection dans le magasin chiffré du profil. Le test de récupération termine le processus rédacteur dès la confirmation de la sauvegarde. Un autre processus rouvre le brouillon et teste les refus sur un autre profil, une autre visibilité et un autre ticket. La frappe avant confirmation de sa sauvegarde reste susceptible d’être perdue.

Le contrôle Windows de la fenêtre doit être rejoué après ces modifications. Les comparaisons utilisent des données fictives et ne lancent aucun envoi à GLPI.
