# Preuves de livraison GLPI Pilot 5.8.0

Run `48408502609`, tentative 1 ; application `539e05b9e80674e4bf9351914b2cd83c7504560c` ; workflow `3fa855441da8ae83d9d7c6d1d6e8b0f11e112709`.

Le [bilan de qualification](../../../2026-12-09-539e05b-qualification-status.md) et le [guide d’installation](../../../2026-12-09-539e05b-installation.md) présentent la remise.

## Ordre de lecture

1. `delivery-final-analysis.json` ferme les liens entre les ZIP originaux reçus, le contrôle canonique, le reçu, les checksums et les neuf assets GitHub.
2. `independent-pack-verification.json` est le résultat local du vérificateur canonique du candidat. Il retrouve exactement le contenu du rapport produit sous Windows, avec 8 207 et 7 881 fichiers attestés.
3. `private-delivery.json`, `qualification.json` et `SHA256SUMS.txt` sont les octets originaux conservés par le workflow. Les analyses natives et KBZA les recoupent avec les journaux téléchargés.
4. Les fichiers `*.verification.json` attestent la réception des petites archives de preuves : SHA256 externe, taille, CRC, inventaire et hashes des membres. Le script `verify_downloaded_evidence.py` documente cette vérification.
5. `closure-status.json` conserve l’état administratif observé : workflow désactivé et changement de visibilité encore en attente d’authentification GitHub à cet instant.

Les analyses `prod-native`, `light-native`, `qualification` et `receipt` gardent leur portée au moment de leur rédaction. Elles indiquaient encore les ZIP de distribution comme à vérifier séparément ; le rapport final de livraison ferme explicitement ces vérifications, sans réécrire les constats intermédiaires.

Les originaux et leurs journaux complets restent dans le [brouillon de release non publié](https://github.com/M4D135/glpi-kbza-qualification/releases/tag/untagged-60cdc98b76d3d6173cff). Ce dossier ne contient aucun ZIP de distribution, poids de chat, source personnelle KBZA ou session GLPI réelle.
