# GLPI-Pilot 6.3.0 pour Windows x64

## Mettre à jour

**Vous avez la 6.1.0 ou la 6.2.0.** L’application installe elle-même la 6.3.0. Téléchargez le [correctif cumulatif](https://github.com/M4D135/GLPI-Pilot/releases/download/v6.3.0/GLPI-Pilot_5.9.11-vers-6.3.0_Windows-x64.zip) sans l’extraire. Avec le profil Technicien ou Administrateur, ouvrez **Réglages › Mises à jour et journal › Mettre à jour**. Choisissez ce ZIP, collez son empreinte SHA-256, qui se trouve dans le fichier `SHA256SUMS.txt` de la même publication, puis lisez le bilan et confirmez. Prévoyez 9 Gio libres. L’application se ferme pendant quelques minutes, puis la nouvelle version s’ouvre toute seule. [Tout le détail](RELEASE-6.1.0.md#installer-les-prochaines-versions-depuis-lapplication).

**Vous avez une version 5.9.11 à 6.0.0.** Fermez GLPI-Pilot et copiez son dossier. Extrayez le même correctif dans cette copie, à côté de GLPI-Pilot.exe, acceptez le remplacement des fichiers, puis lancez GLPI-Pilot.exe depuis la copie. Les modèles déjà installés, les réglages et l’historique restent en place. Conservez votre ancien dossier jusqu’à la vérification sur le poste.

Pour une première installation, utilisez [le pack complet et son assembleur](https://github.com/M4D135/GLPI-Pilot/releases/tag/v6.3.0).

## Moins d’attente après une pause

Sur un ordinateur sans carte graphique, le modèle quittait la mémoire après cinq minutes sans question. La question suivante devait attendre qu’il se recharge.

- Le modèle revient maintenant dès le premier mot que vous tapez. Il se charge pendant que vous écrivez, dans l’Assistant comme dans l’Atelier.
- Quand l’ordinateur garde au moins 6 Gio de mémoire libre, l’Assistant garde son modèle une demi-heure au lieu de cinq minutes. Si la mémoire vient à manquer, il le range au contrôle suivant, comme avant.

La même question, posée après cinq minutes et demie de pause, demandait 82 secondes avec la 6.2.0. Elle en demande 23 avec celle-ci. C’est une seule mesure par version, sur deux machines d’essai du même type, sans carte graphique, avec vingt secondes pour écrire la question.

## Des réponses qui lisent mieux votre message

- **Moins de questions dont vous avez déjà donné la réponse.** Vous écrivez « le voyant du micro est éteint » : l’Assistant ne demande plus si le micro est allumé. S’il ne trouve rien, il demande seulement ce qui manque : le message affiché, depuis quand, ou si d’autres personnes sont touchées. Il ne repose pas non plus la question qu’il vient de poser.
- **Un autre code d’erreur est une autre panne.** Un ticket réglé pour le code 0x80070005 n’est plus présenté comme proche d’une question sur le code 0x80072F0D.
- **Des fiches d’aide mieux choisies.** L’Assistant relit les quatre plus proches avant d’en montrer une. Sur 423 messages écrits pour l’essai, la bonne fiche arrive en tête 392 fois au lieu de 382. Quand aucun ticket n’est proche, l’Assistant en montrait deux, et la seconde était presque toujours étrangère. Elle ne reste que si elle convient presque autant que la première. En tout, ces messages font apparaître 39 fiches étrangères au lieu de 329. Ils ont aussi servi à régler ce choix.
- **Ce que vous n’avez pas essayé peut être proposé.** « Je n’ai pas essayé de redémarrer » comptait comme un redémarrage déjà fait. À l’inverse, « éteint puis rallumé » compte maintenant comme un redémarrage.

## Des alertes de sécurité plus justes, et plus rapides

- **Moins de fausses alertes.** « Quand j’entre mon mot de passe, un message d’erreur s’affiche » pouvait afficher « Isolez le poste du réseau ». « J’ai perdu le son sur mon PC » affichait la consigne d’un appareil volé. L’alerte attend maintenant que le message dise ce qui a été fait, et à quoi : un lien suspect ouvert, un mot de passe donné, un appareil perdu.
- **Un danger raconté autrement est mieux reconnu.** « Un visiteur est reparti avec la tablette » ne parle ni de vol ni de perte : l’alerte vient quand même, pendant la recherche. Sur 59 dangers écrits pour l’essai, dont beaucoup ne disent pas leur nom, et jamais vus pendant le réglage, l’Assistant en reconnaît 24. La 6.2.0 en reconnaissait 5. Sur 100 messages sans danger, il donne une fausse alerte, comme la 6.2.0.
- **L’absence d’alerte ne prouve pas qu’il n’y a rien.** Beaucoup de dangers racontés à demi-mot lui échappent encore.
- **Plus tôt.** Quand les mots suffisent, la consigne s’affiche dès l’envoi de la question, sans attendre les modèles. Le technicien la lit au-dessus de la recherche, le demandeur à sa place. Elle n’arrivait qu’avec la réponse complète.
- **Sans conseil étranger au danger.** Pour un lien douteux, une fausse alerte ou un appareil volé, la consigne vient avec la fiche sur ce danger et les cas dont l’Assistant est sûr. Les autres cas proches sont seulement cités, plus bas.

## Corrigé

- **En mode Demandeur, une réponse d’une seule consigne ne s’affichait pas.** La page restait sur « Je cherche dans l’aide du service ». Ce défaut existait depuis la 6.0.0.
- **En mode Demandeur, « Je préfère envoyer une demande » n’ouvrait rien** après « Bonjour », après une recherche arrêtée, après « Ça marche » et dans une conversation reprise.
- **En mode Demandeur, une consigne de sécurité disparaissait** dès que la personne préparait une demande écrite. « Crée un ticket : ma batterie est gonflée » n’affichait aucune consigne. Maintenant, la consigne reste au-dessus de la demande.
- En mode Demandeur, la question posée après « Ça marche » restait cachée derrière « Très bien. Bonne journée. » Les mots de « Crée un ticket pour mon écran cassé », écrits après une première question, n’arrivaient pas dans la demande. Une demande ne pouvait pas partir si la page avait été quittée pendant la recherche.
- **En mode Demandeur, la conversation d’une personne restait à l’écran** quand une autre se connectait à GLPI sur le même poste, sans fermer l’application. Elle est maintenant retirée.
- **Arrêter une recherche effaçait la réponse précédente**, et sa consigne de sécurité avec elle. Les deux restent maintenant à l’écran. Pour le technicien, la réponse et la consigne restent aussi quand la recherche échoue.
- **Un suivi ou une solution déjà ajoutés dans GLPI pouvaient l’être une seconde fois** depuis la même conversation. L’Assistant répond maintenant que le ticket les contient déjà. Si vous fermez la fenêtre avant la fin de l’ajout, le résultat de l’ajout s’affiche quand même.
- L’Assistant proposait d’écrire dans GLPI depuis un fichier ou un ancien relevé, alors que l’ajout était ensuite refusé.
- Une question envoyée pendant la lecture d’une capture partait sans le texte de l’image, qui arrivait dans la question suivante. L’envoi attend maintenant la fin de la lecture.
- « Ne plus partir de ce ticket » le retirait de l’écran, mais pas de la conversation. Deux tickets de même numéro, sur deux GLPI différents, étaient pris pour le même.
- « Réglé » restait affiché au-dessus d’une réponse suivante. « Plus court », arrêté en route, remplaçait le texte entier par ses premiers mots.
- « Poser la question telle quelle », sous une phrase prise pour un souvenir, redonnait la même carte au lieu de chercher.
- Dans le planning, après le choix entre deux versions d’une intervention, le panneau « Versions à examiner » pouvait se fermer sans revenir.
- Une capture lue par un Windows qui ne connaît que l’anglais donnait « Ie » pour « le ». Une fausse alerte collée en image pouvait passer inaperçue à cause de cette erreur.
- Un numéro de mobile écrit « 00 33 6 » n’est plus pris pour celui d’un faux support.
- Quand le portail d’assistance ne répond pas, un demandeur lit que GLPI ne répond pas, et non que la page n’existe pas.

## Ce qui est essayé, et ce qui ne l’est pas

- Les contrôles automatiques passent sur Windows, et l’Assistant a répondu à 60 questions d’essai avec les vrais modèles du pack. Les messages, les tickets et les personnes de ces essais sont inventés.
- Rien de cette version n’a encore tourné sur un poste de travail, ni sur votre GLPI. Les limites données dans les [notes de la 6.0.0](RELEASE-6.0.0.md) restent valables.
