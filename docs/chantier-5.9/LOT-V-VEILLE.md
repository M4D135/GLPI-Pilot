# Lot V — reprise de la collecte après une mise en veille

## Pourquoi

Le 2 décembre, une mise en veille du poste a arrêté l’actualisation de la bibliothèque à 25 000 tickets. La lecture en cours échouait au réveil, et la collecte finissait « à vérifier ». Cet état bloque toute relance automatique jusqu’à une action explicite, et la personne ne s’en apercevait souvent que des heures plus tard.

## Ce qui change

- Quand Windows annonce la veille, le poste met en pause la collecte en cours, comme avec le bouton Pause, et son point de reprise est conservé (`PauseLibraryCollectionForSleep`).
- Une lecture qui échoue à ce moment-là (réseau coupé, navigateur figé) compte comme cette pause. Une panne du stockage local reste une panne.
- Au réveil, le passage suivant de la programmation reprend la collecte une seule fois, comme le bouton Reprendre (`ResumeLibraryCollectionAfterSleep`).
  - Il a lieu toutes les 15 s, dès que la session est déverrouillée et le réseau disponible.
  - La reprise utilise le même journal et les mêmes vérifications.
  - Une collecte manuelle reste manuelle : la programmation n’est pas modifiée.
- Ne sont jamais repris au réveil :
  - une pause ou un arrêt demandés ;
  - un état à vérifier ;
  - une collecte reprise, arrêtée ou remplacée entre-temps ;
  - une collecte d’une autre source ;
  - une collecte d’une application redémarrée : la marque de veille ne vit qu’en mémoire.
- Aucune nouvelle valeur d’état n’est enregistrée.

## Vérification

- Sur le Mac, le 11 décembre 2026 : `tests/LibraryCollectionJourneyChecks`, 23 parcours sur 23. Le nouveau parcours vérifie ceci :
  - la pause après une seule lecture, avec un message qui parle de la veille ;
  - rien de repris tant que le poste ne s’est pas réveillé ;
  - la reprise du même passage jusqu’au bout, chaque ticket lu une seule fois ;
  - rien de relu au passage suivant ;
  - une pause demandée, jamais reprise.
- Ce projet n’embarque que le pilote Playwright Linux : sur le Mac, il faut `PLAYWRIGHT_DRIVER_SEARCH_PATH` pointé sur `tests/RuntimeSessionChecks/bin/Release/net10.0`.
- Le branchement dans `MainForm.PowerChanged` ne compile que sous Windows : la CI le vérifie, pas le Mac. Une vraie mise en veille n’a pas été testée.
- Le Spark a bouclé deux fois sur ce cahier sans rendre de réponse : Claude a écrit ce lot.
