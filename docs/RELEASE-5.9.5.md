# GLPI-Pilot 5.9.5 · Windows x64

Version privée pour essai manuel. Le composant KBZA est réservé à cet usage. Ne pas redistribuer le ZIP.

[Suivre les 120 demandes et leurs limites](Etat-5.9.5.md)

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
7. **Documents.** Importez deux versions fictives d’un guide et comparez les extraits avant remplacement. Avec **Lire un PDF scanné**, relisez la transcription locale à côté de la page. Contrôlez les chiffres avant import. Une langue de reconnaissance Windows compatible doit être installée.
8. **Arrêt et reprise.** Interrompez une recherche après la première fiche. Vérifiez la proposition de conserver les extraits relus, puis essayez de reprendre une recherche inachevée dans la même session. Après une bascule de compte, aucun extrait ancien ne doit être récupéré.
9. **Clavier.** À 150 % de zoom, essayez Alt+Q pour la saisie, Alt+S pour arrêter et Alt+R pour revenir à la preuve. Le navigateur doit rendre la main à l’application après l’ouverture dans GLPI.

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

## Comparer les modèles sur le même poste

Dans **Réglages → Assistant**, installez les variantes de Qwen4 que vous souhaitez comparer. Le banc ne télécharge aucun poids. Les versions IQ2 XXS, IQ3 XXS et GSQ-RCO utilisent le même modèle 35B avec des formats de poids différents.

1. Dans **Banc d’essai de l’assistant**, choisissez **Charger des questions…** et ouvrez le ZIP séparé **GLPI-Pilot-144-fictif.zip** sans l’extraire. Le banc vérifie l’empreinte de cette archive et ouvre une copie temporaire de sa bibliothèque. Les 288 tickets restent séparés de votre collecte. Les douze questions de suivi reprennent chacune leur fil d’origine.
2. Choisissez **Cas de réglage** pour les questions déjà connues. Dans **Calibrer et comparer sur ce poste**, cliquez sur **Comparer les 3 Qwen4 sur 144 cas**. Laissez le banc ouvert. Le moteur est déchargé entre les séries. Vérifiez le nombre de cas terminés, ignorés et en erreur pour chaque variante. Un modèle absent reste sans note.
3. Ouvrez le rapport de chaque modèle. Le verdict automatique mesure les fiches montrées et citées selon le barème historique. Une fiche bien choisie peut accompagner une réponse fausse. Relisez le journal privé du passage et notez séparément le ticket, l’action, la date, le résultat et les détails inventés. Le critère de relecture figure dans le journal après réponse. Exportez votre grille avant de changer de sélection.
4. **Comparer auto et désactivée** exécute deux passages avec le modèle choisi. Pour mesurer la consultation du portail, utilisez un autre jeu JSON annoté en direct avec les outils attendus et les valeurs de lecture GLPI requise, facultative ou interdite. Les résultats du portail peuvent changer. Le banc les sépare des comparaisons sur une bibliothèque figée.
5. Avec **Comparer les 3 recherches**, examinez les codes, synonymes, descriptions et suivis séparément. La présence de la bonne fiche dans les premiers candidats, la citation finale et la fidélité de la réponse sont trois mesures différentes. Comparez les coûts et les lectures avant de retenir un changement.

La calibration rapide emploie six petits exemples à classements prédéfinis. Elle mesure la sélection de sources, y compris une solution au huitième rang. Elle ne donne aucun score sur les 144 questions. Le conseil proposé reste facultatif. Le bouton de restauration est disponible tant que le panneau reste ouvert.

Les mesures mémoire additionnent les ensembles de travail des processus Windows du programme par échantillon de 500 ms. Une page partagée peut compter plusieurs fois, et un pic très bref peut passer entre deux relevés. La mémoire vidéo dédiée reste inconnue si Windows ne fournit pas le compteur. Le disque indique les tailles des poids présents. Les échecs relevés couvrent le démarrage du moteur résident, les poids manquants et les refus d’allocation signalés.

## Exploiter les rapports

Le journal privé peut contenir des informations GLPI. Gardez-le sur le poste. Pour un partage, relisez d’abord les éléments exportés. Un rapport sans texte de réponse peut encore contenir une question non marquée confidentielle. Le scénario fictif conserve uniquement les opérations, les délais et les volumes. Le registre local regroupe les incidents par version, avec le nombre d’essais comme dénominateur.

Les sources des scénarios de volume distinguent le contrôle des recherches SQLite dans **TicketSearchIndexChecks** et la navigation dans **relais-profile-ui.cjs** avec une interface de communication simulée. La seconde mesure ne reproduit pas les délais réseau du portail.

## Points de vigilance

- Les conflits de planning antérieurs à la première révision commune restent à arbitrer manuellement. Les suggestions de fusion concernent les champs indépendants dont la base commune est connue.
- Le suivi de diffusion des fiches s’alimente lors des prochains échanges confirmés. Pour la préparation des tournées, le navigateur signale la demande d’impression. La sortie papier reste à contrôler.
- La reconnaissance d’un changement de sujet dépend des indices explicites de la question. Vérifiez le périmètre avant de continuer un ancien fil.
- La compilation Windows x64 est réalisée sur macOS. Aucune qualification sur Windows ni mesure de qualité des trois modèles n’a été effectuée sur cet assemblage.
