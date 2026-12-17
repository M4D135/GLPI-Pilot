# GLPI-Pilot 5.9.14 pour Windows x64

## Installer le correctif cumulatif

Depuis un pack complet 5.9.11, 5.9.12 ou 5.9.13, attendez la fin des opérations en cours et fermez GLPI-Pilot. Extrayez le ZIP du correctif sur une copie du dossier existant, à côté de `GLPI-Pilot.exe`. Acceptez le remplacement des fichiers et conservez les dossiers `wad` et `models`. Depuis une version plus ancienne, installez le pack complet dans un nouveau dossier.

## Quand une recherche rapporte beaucoup de tickets

L’Assistant distingue les titres trouvés, les fiches relues et les résolutions retenues. Une recherche peut avoir d’autres pages disponibles. Le détail de la consultation indique les fiches examinées et les résolutions écartées faute de lien avec le problème.

- Les clôtures avec accord ou faute de réponse restent consultables comme faits d’historique. Une formule de politesse ne suffit plus à les faire passer pour des corrections techniques.
- Le moteur examine le problème, l’intervention et son éventuelle confirmation. Une réparation matérielle sans lien établi avec le service demandé peut être écartée. Une action sur un moyen d’authentification peut en revanche expliquer un rétablissement de connexion si le ticket le documente.
- En l’absence de résolution adaptée dans le premier groupe de fiches, l’Assistant peut parcourir une page supplémentaire du même filtre. Il peut aussi vérifier une solution locale même si des pistes occupent déjà la liste.
- OpenCode reçoit les repères exacts des extraits lors de la rédaction. En cas de référence invalide, il peut corriger une fois sa réponse dans la session en cours, sans relancer la recherche. Une référence toujours invérifiable bloque la réponse. Les éventuels extraits restent identifiés comme tels.

Sur un poste utilisant le processeur, la correction peut prolonger la génération. Vous pouvez l’interrompre avec **Arrêter**. La pertinence d’un précédent dépend des données disponibles et reste à confirmer pour le cas actuel.

La synchronisation et la diffusion du MasterPack restent disponibles dans **Accueil → Historique de l’Assistant** et **Réglages → Diffuser cette version**. Ne partagez une copie contenant un cache en clair qu’avec les personnes habilitées à consulter toutes ses données.

Version d’évaluation. La qualification fonctionnelle sur un poste Windows connecté au portail reste manuelle.
