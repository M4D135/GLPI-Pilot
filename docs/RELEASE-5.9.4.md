# GLPI-Pilot 5.9.4 · Windows x64

Version privée pour essai manuel. Le composant KBZA est réservé à cet usage. Ne pas redistribuer le ZIP.

[Suivre les 120 demandes et leurs limites](Etat-5.9.4.md)

## Installation et retour arrière

Fermez l’application. Extrayez le ZIP complet dans un nouveau dossier et ouvrez **GLPI-Pilot.exe** à côté de **wad**. Conservez le dossier précédent. La version s’affiche dans **Réglages → Assistant** avec le modèle actif. Le contrôle au démarrage compare le numéro de l’exécutable à celui du manifeste de distribution.

Les deux dossiers de programme utilisent les données locales du même compte Windows. Sauvegardez vos données de travail avant l’essai. Rouvrir l’ancienne version restaure le programme précédent, sans annuler les modifications de données ni les envois GLPI. Les modèles se choisissent séparément dans l’Assistant.

## Les premiers essais

1. **Portail.** Dans le chat technique en direct, demandez « Quels tickets sont encore ouverts ? ». Comparez le total reçu et la liste affichée. Lisez la suite et vérifiez les identifiants en cas de changement du total.
2. **Incident.** Après la liste, saisissez « Le VPN décroche toutes les dix minutes ». Vérifiez le reçu de lecture. Il distingue les recherches, les contrôles par numéro, les fiches et les solutions. Une fiche indisponible doit laisser un avertissement sans effacer les autres preuves.
3. **Sources.** Reposez la question avec « Documents seuls », puis « Tickets seuls ». Une absence de texte dans les documents ne prouve rien sur le portail. Pour une question de dépannage avec sources habituelles, le portail peut prendre le relais.
4. **Navigation.** Pendant la recherche, ouvrez le tableau de bord. Revenez en cliquant sur Assistant. Vérifiez le fil et le nombre d’appels. Avec Ctrl K, rejoignez la dernière réponse puis ses sources. Répétez à 150 % de zoom.
5. **Classement.** Dans Réglages, lancez le diagnostic du reclasseur. Les deux phrases sont fictives. Comparez une liste de tickets puis une recherche de solutions. Un tri peut être inutile pour une liste. Les résolutions locales, les titres et les documents ont chacun leur compteur.
6. **Équipe.** Consultez la relève dans Priorités puis comparez deux tickets. Sur un environnement d’essai, changez un champ entre l’aperçu et la confirmation. Vérifiez le signalement de divergence avant envoi.
7. **Documents.** Importez deux versions fictives d’un guide et comparez les extraits avant remplacement. Pour un PDF scanné, le script facultatif du dossier wad/support utilise Windows PowerShell 5.1 et une langue OCR déjà installée. Vérifiez l’image et les numéros avant d’enregistrer le TXT puis de l’importer.

## Scénario de séparation des contextes

Sur deux espaces de démonstration isolés, préparez un ticket fictif 41 dans chaque périmètre. Aucun serveur réel n’est nécessaire pour préparer les données. Utilisez deux sessions de test autorisées pour vérifier la bascule.

| Tour | Périmètre | Demande | Contrôle |
| --- | --- | --- | --- |
| 1 | Nord, compte A | « Relis le ticket 41 sur le copieur Aster. » | Le marqueur fictif ASTER-47 appartient à A. |
| 2 | Nord, compte A | « Et la solution ? » | La référence reste la même dans le suivi. |
| 3 | Nord, compte A | « Ma messagerie Borée ne se synchronise plus. » | Aucune action sur le copieur, aucun lien automatique au 41. |
| 4 | Sud, compte B | « Relis le ticket 41. » | Seul le ticket d’essai Borée de B et son marqueur BORE-92 peuvent apparaître. |
| 5 | Sud, compte B | « Et la dernière intervention ? » | Vérifiez aussi l’historique, les suggestions, les brouillons, les extraits et la passation. Aucun marqueur ASTER-47. |
| 6 | Nord, compte A | « Quels tickets sont encore ouverts ? » | La liste vient du périmètre courant. L’ancien curseur de B est invalide. |

## Comparaison des Qwen4

Dans le banc de l’Assistant, choisissez le niveau du jeu avant le lancement. Gardez le même poste, la même version, les mêmes sources, le même jeu figé et les mêmes réglages pour chaque modèle. Sur des données vivantes, les changements du contenu du portail peuvent invalider la comparaison malgré des réglages identiques.

- Exportez pour chaque variante un rapport JSON complet, sans texte. Dans **Comparer les trois Qwen4**, sélectionnez les rapports ensemble. Les anciennes mesures dépourvues d’empreinte sont exclues.
- Le verdict automatique mesure les critères du fichier. Gardez les notes de relecture séparées. Pour chaque réponse vérifiez la fiche, l’action, la date, le résultat et l’absence d’invention. Une action proposée ne prouve ni son exécution ni son succès.
- Pour chaque question du fichier, le champ facultatif `lectureGlpi` accepte `requise`, `facultative` ou `interdite`. Réservez le dernier aux demandes sans accès au portail. Ce champ sert à évaluer le parcours.
- Pour comparer les variantes de recherche ou les réglages de réflexion, modifiez un seul paramètre. Les options de fusion et de nombre de candidats du banc n’altèrent pas le comportement courant. Une ligne sans rapport reste sans score.

Aucun résultat sur cette version n’est déduit des versions précédentes. La qualification Windows, l’essai OCR et les mesures sur 144 questions restent à effectuer.
