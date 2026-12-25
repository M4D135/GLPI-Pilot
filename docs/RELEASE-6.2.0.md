# GLPI-Pilot 6.2.0 pour Windows x64

## Mettre à jour

**Vous avez la 6.1.0.** L’application installe elle-même cette version. Téléchargez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v6.2.0/GLPI-Pilot_5.9.11-vers-6.2.0_Windows-x64.zip) sans l’extraire. Avec le profil Technicien ou Administrateur, ouvrez **Réglages › Mises à jour et journal › Mettre à jour**. Choisissez ce ZIP, collez son empreinte SHA-256, qui se trouve dans le fichier `SHA256SUMS.txt` de la même publication, puis lisez le bilan et confirmez. Prévoyez 9 Gio libres. L’application se ferme quelques minutes, puis la nouvelle version s’ouvre toute seule. [Tout le détail](RELEASE-6.1.0.md#installer-les-prochaines-versions-depuis-lapplication).

**Vous avez une version 5.9.11 à 6.0.0.** Fermez GLPI-Pilot. Extrayez le même correctif sur une copie de votre dossier actuel, au même niveau que GLPI-Pilot.exe, et acceptez le remplacement des fichiers. Les modèles déjà installés, les réglages et l’historique restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v6.2.0).

## Coller une capture d’écran

Faites une capture du message d’erreur avec **Windows + Maj + S**, puis collez-la dans la question avec **Ctrl + V**. Windows lit le texte de l’image sur ce poste, et l’Assistant l’écrit dans votre question. Relisez-le, surtout les codes et les chemins, puis envoyez. Un demandeur peut le faire aussi, et la case de l’Atelier accepte les captures de la même façon.

L’image n’est ni gardée, ni envoyée, ni montrée au modèle de langue. Seul le texte que vous envoyez sert à la question.

## Repérer une panne commune

Un technicien pose une question, et au moins trois tickets non résolus, ouverts depuis moins de 24 heures, ressemblent à ce problème : l’Assistant le dit avant les gestes. Vous lisez combien, depuis quelle heure, et les six premiers tickets. Vérifiez alors le service concerné avant d’intervenir poste par poste.

L’Assistant compare ce nombre à celui des jours précédents. Des mots de passe oubliés ou des toners vides, qui reviennent chaque jour, ne sont pas une panne. Tant qu’il connaît trop peu de tickets passés pour comparer, il ne signale rien.

C’est un indice, pas une preuve. L’Assistant ne connaît que les tickets copiés sur ce poste et ceux de votre liste. Un demandeur ne voit rien de tout cela.

## Reconnaître une fausse alerte

« Votre ordinateur est bloqué, appelez le support Microsoft au… » : c’est une arnaque courante. L’Assistant la reconnaît et commence par la consigne à suivre : ne pas appeler, ne cliquer sur rien, ne donner aucun code, et quoi faire si quelqu’un a déjà appelé.

## L’Atelier

- Il affichait « Session GLPI ouverte » même quand GLPI ne répondait plus. Il dit maintenant « GLPI n’a pas répondu », avec l’heure et un bouton **Réessayer**.
- Une panne de GLPI pendant une question n’efface plus la conversation.
- Après **Arrêter**, les passages déjà cités restent à l’écran, avec leur source. Pour une recherche en direct, un bouton propose de revoir les extraits lus.

## Ce qui est essayé, et ce qui ne l’est pas

- **Capture d’écran** : mesurée avec le lecteur français de Windows, sur 60 images dessinées à partir de 12 messages d’erreur inventés. 54 codes d’erreur sur 55 sont justes, et 4 lettres sur 100 sont fausses. Les chemins et les adresses passent moins bien : 28 sur 50 sont exacts, 14 manquent. C’est pourquoi l’Assistant demande de les relire. Une fenêtre se lit en une seconde environ sur la machine d’essai, un écran entier en trois.
- **Panne commune** : la règle est mesurée sur deux journées de tickets inventés. Elle voit 18 pannes sur 20. Elle en signale 5 de trop pour 31 questions, dont 3 sur des demandes qui reviennent chaque jour ; c’est ce que doit corriger la comparaison aux jours précédents. Celle-ci n’est pas mesurée sur de vrais tickets.
- **Fausse alerte** : la règle reconnaît 43 arnaques sur 45 et ne se trompe sur aucun des 55 messages ordinaires qui lui ressemblent, tous inventés.
- Rien de cette version n’a encore tourné sur un poste de travail, ni sur votre GLPI. Les limites données dans les [notes de la 6.0.0](RELEASE-6.0.0.md) restent valables.
