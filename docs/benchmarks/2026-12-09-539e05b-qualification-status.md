# GLPI Pilot 5.8.0 — qualification du candidat 539e05b

**Les deux packs Windows réussissent : PROD 94/94 et PROD-LIGHT 94/94. Le reçu final est valide et les deux ZIP originaux ont été téléchargés et vérifiés intégralement.** Le [run 48408502609](https://github.com/M4D135/glpi-kbza-qualification/actions/runs/48408502609), tentative 1, se termine avec succès le 9 décembre 2026 à **22 h 45 min 14 s à Paris (21:45:14 UTC)**. Le code applicatif reste `539e05b9e80674e4bf9351914b2cd83c7504560c` ; aucune modification du produit ou de ses délais n’a été nécessaire pour terminer cette qualification.

La clôture administrative est confirmée : **workflow désactivé ; dépôt temporaire repassé en privé**, constaté par l’API GitHub le 10 décembre 2026 à **7 h 01 min 58 s à Paris (06:01:58 UTC)**. Les archives sont conservées dans un brouillon de release non publié, pas dans une release publique. La PR 9 reste en brouillon.

## Identités et périmètre

| Élément | Identité |
| --- | --- |
| Application | `539e05b9e80674e4bf9351914b2cd83c7504560c` |
| Arbre applicatif | `2f46259af31a7fd2d06c5aaa1d6f185adf316fcb` |
| Workflow d’évaluation | `3fa855441da8ae83d9d7c6d1d6e8b0f11e112709` |
| Run / tentative | `48408502609` / `1` |
| Source KBZA | `01dd0682aec02d75b2daf6be92910b8eada50c0e` |
| Manifeste du runtime KBZA | `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33` |
| Matériel observé | Windows Server 2025, Intel Xeon 6973P-C, 4 processeurs logiques, 17 174 360 064 octets de mémoire visible |
| Conservation | Brouillon de release `475842315`, neuf assets ; publication absente |

Le [contexte original](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/evaluation-context.json) indique `repositoryVisibilityAtTrigger=public` et `temporaryEvaluation=true`. Le champ `private_evaluation` décrit les packs et ne change pas cette provenance. Les tests emploient des données synthétiques, des profils isolés et aucune session GLPI réelle de l’utilisateur.

## Les deux ZIP originaux sont vérifiés

Les archives ci-dessous ont été conservées sans recomposition. Le vérificateur canonique `build-tools/verify-release-packs.py` du candidat termine avec **code zéro** après relecture locale des deux originaux. SHA-256, tailles, inventaires et empreintes des fichiers concordent avec les contrôles du runner, le reçu, `SHA256SUMS.txt` et les assets du brouillon.

| ZIP original | Octets | SHA-256 recalculé | Fichiers du manifeste vérifiés |
| --- | ---: | --- | ---: |
| [GLPI-Pilot_5.8.0_PROD_Windows-x64.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/GLPI-Pilot_5.8.0_PROD_Windows-x64.zip) | 2 006 548 651 | `36b88d40eea2689d5ebdfaa94b2192f86157a77755ca3580c01ed52d64f6e753` | 8207 |
| [GLPI-Pilot_5.8.0_PROD-LIGHT_Windows-x64.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/GLPI-Pilot_5.8.0_PROD-LIGHT_Windows-x64.zip) | 1 551 787 636 | `26f7e76efe4230a66cd4bcda36369f548dd55b6588b23120dbb2b200fb4ab7d7` | 7881 |

Les deux éditions contiennent le même EXE, SHA-256 `66d05af6d9cc394f1c5aa6ccaf09082f06b1b9c07bcae6727988d5e19442c1a3`, et le même manifeste de connaissances, SHA-256 `d38e62d359a9469ed5f58b23832509c61e10ba9d4d0da9e33a28e125d9e544aa`. Les ZIP diffèrent notamment par la distribution du moteur WebView2 : PROD l’embarque ; PROD-LIGHT utilise le moteur du poste ou le composant fixe déjà installé.

BGE, OpenCode, KBZA et son runtime sont inclus. **Aucun poids de modèle de chat, aucune mémoire personnelle, aucun document de l’utilisateur ni session GLPI réelle n’est livré.** Les contrôles d’inventaire et de provenance portent sur les octets originaux conservés. Le vérificateur d’archives est structurel ; l’exécution des vrais EXE est attestée séparément ci-dessous.

## Reçu et qualification autonome

Le reçu `private-delivery.json` relie la même source, le même arbre, le workflow, la tentative, le contexte d’exécution, la qualification, les deux ZIP, leur EXE, leurs manifestes et les journaux natifs. Son SHA-256 est :

`96c33a24bf7cfa3735a24f1959b0030228537d5b1c640ef6fe011d65588e301e`

La qualification autonome réussit **9/9 étapes**, avec **18 empreintes stdout/stderr** vérifiées, **37/37 cas du pont** et **4/4 cas d’intégration runtime**. Elle confirme le journal, les périmètres, corrections, consolidation, oubli sans réapparition, BGE réel, annulation pendant le callback, isolement d’un second compte et dépendances complètes. Les fixtures et copies de runtime sont nettoyées. `qualification.json` a pour SHA-256 `186b79d6fe6ffed87d02db7a91d30da65d2f3e07f5430c49bd1342a009e2f911`.

Les archives originales de preuves et leurs CRC, manifestes et empreintes ont été vérifiés. Le [brouillon de release](https://github.com/M4D135/glpi-kbza-qualification/releases/tag/untagged-60cdc98b76d3d6173cff) conserve :

- [glpi-58-native-prod-48408502609-1.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/glpi-58-native-prod-48408502609-1.zip).
- [glpi-58-native-light-48408502609-1.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/glpi-58-native-light-48408502609-1.zip).
- [glpi-58-proofs-48408502609-1.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/glpi-58-proofs-48408502609-1.zip).
- [glpi-58-qualified-prod-48408502609-1.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/glpi-58-qualified-prod-48408502609-1.zip).
- [glpi-58-qualified-light-48408502609-1.zip](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/glpi-58-qualified-light-48408502609-1.zip).
- [storage-index-48408502609-1.json](https://github.com/M4D135/glpi-kbza-qualification/releases/download/untagged-60cdc98b76d3d6173cff/storage-index-48408502609-1.json).

Les paquets `qualified-prod` et `qualified-light` contiennent les reçus et métadonnées ; **ce ne sont pas les ZIP d’installation**. Ceux-ci portent les noms complets de la table précédente. Les liens du brouillon demandent l’accès GitHub approprié ; aucune publication de release n’a été effectuée.

La vérification indépendante est également archivée avec le [rapport canonique des deux ZIP](evidence/2026-12-09-539e05b/full-packs/independent-pack-verification.json), le [recoupement final des octets et des assets](evidence/2026-12-09-539e05b/full-packs/delivery-final-analysis.json), les analyses [PROD](evidence/2026-12-09-539e05b/full-packs/prod-native-analysis.json), [LIGHT](evidence/2026-12-09-539e05b/full-packs/light-native-analysis.json), [KBZA](evidence/2026-12-09-539e05b/full-packs/qualification-analysis.json) et [reçu](evidence/2026-12-09-539e05b/full-packs/receipt-analysis.json). Les analyses intermédiaires conservent leur périmètre initial ; le recoupement final clôt explicitement les vérifications des originaux qui restaient alors en attente.

## Démarrage réel, conversations et interface

| Mesure de la tentative courante | PROD | PROD-LIGHT |
| --- | ---: | ---: |
| Assertions natives | **94/94** | **94/94** |
| Durée totale de la fixture | 190,474 s | 164,182 s |
| Cumul des phases KBZA | 53,511 s | 43,788 s |
| Compteur d’interactions, injections comprises | 99,808 s | 94,845 s |
| Injections de défauts comprises dans ce compteur | 0,771 s | 0,420 s |
| Nettoyage | 4,680 s | 4,073 s |
| Première recherche KBZA | 3,282 s | 3,285 s |
| Recherche après redémarrage réel | 4,267 s | 4,146 s |
| Délai global UI ou KBZA atteint | Non | Non |

Les deux EXE préparent KBZA, conservent les échanges synthétiques, retrouvent le message demandé et relisent les **quatre messages exacts après redémarrage**, avec identités, contenu, dates, ordre et révisions. Le parcours atteint la démonstration puis en sort, poursuit les contrôles d’interface, d’export et de profils, récupère les deux crashs injectés et termine son nettoyage. Les ZIP restent identiques après les essais.

Les limites restent **180 s** pour la préparation initiale du harnais, **180 s** pour celle du runtime KBZA, **20 s** par opération KBZA, **300 s** cumulées pour ses phases, **420 s** d’interactions, **480 s** avec la réserve d’injection et **60 s** de nettoyage. Les phases emboîtées ne sont pas additionnées comme des budgets indépendants.

La portée de ces résultats demeure précise : les conversations sont contrôlées par le pont de production depuis WebView2, sans exécuter toute la chaîne de clics de leur gestion. La recherche littérale « Bonjour » ne constitue pas seule une preuve sémantique ; BGE réel est vérifié séparément. Les contrats de pause pendant la simulation sont couverts par les CI publiques, mais ce harnais natif ne mesure pas directement une suspension CPU de BGE sur toute la démonstration. Les ressources échantillonnées toutes les cinq secondes ne garantissent pas les mêmes performances sur un autre poste.

Les CI publiques exactes du candidat restent vertes : [Chatbot 48311178834](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311178834), 1/1 job, et [Interface 48311179181](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311179181), 5/5 jobs, tentative 1.

## User : deux questions réussies avec le vrai 9B préchauffé

Le [run 48402600714](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402600714) réussit avec le pilote `36fad602ca2ead5feadad9c2ad7d870c0e6e5b43`, dont l’arbre applicatif `src` est identique à `539e05b`. Le préchauffage normal et sa libération sont constatés après **80,270 s** (`warm.first`), sans erreur tardive.

| Question FAQ synthétique | Appel applicatif | Harnais |
| --- | ---: | ---: |
| Imprimante USB | 49,239 s | 44,021 s |
| VPN | 39,211 s | 39,112 s |

Chaque question utilise exactement deux outils, `chercher_aide` puis `lire_aide`, avec revalidation. Aucun accès interdit ou article non publié lu n’est observé ; le nettoyage applicatif et CIM réussit. Les limites productives restent **60 secondes et deux outils** par question. Le [rapport User et ses preuves](https://github.com/M4D135/GLPI-Pilot/blob/b77b38fe351f8e27bf3ead57785f6c83a9ceec1a/docs/benchmarks/evidence/2026-12-09-539e05b/user-prewarmed/RAPPORT.md) conservent l’archive originale de 12 209 octets, 14 entrées, SHA-256 `0b7c34277432aef654fc44a84530503a56ded16e226c591774c17bdb49f19bed`.

Ce succès porte sur des **extraits FAQ protégés et cités**, pas sur une rédaction libre arbitraire. BGE prépare les requêtes mais le scénario annonce un repli lexical faute de corpus prêt ; KBZA est absent, historique/mémoire/apprentissage désactivés. Ce banc n’utilise pas une session GLPI réelle et reste distinct du démarrage des packs. **Qwen4 n’a pas été exécuté ni benchmarké sous Windows.** Le 2B conserve sa portée d’extraits vérifiés.

## Installation manuelle

La [procédure de remise et de remplacement](2026-12-09-539e05b-installation.md) reprend les instructions de RELEASE-5.8.0 et fournit les deux liens et empreintes vérifiés. Depuis 5.6.1/5.7, il faut remplacer manuellement le dossier du programme : leurs lecteurs de mise à jour limitent le ZIP à 768 Mio et son contenu extrait à 2 Gio.

Le même compte Windows réutilise `%LOCALAPPDATA%\GLPI-Pilot`. Avant lancement, fermer l’application et ses fenêtres GLPI, sauvegarder ce profil et toute bibliothèque externe, vérifier le SHA-256, extraire intégralement dans un dossier vide et garder EXE et `wad` ensemble. Reprendre uniquement la configuration de déploiement personnalisée selon la priorité documentée, puis contrôler version, identité et données. Les modèles déjà dans le profil restent accessibles ; ceux présents uniquement dans l’ancien dossier du programme doivent être réimportés depuis leur pack d’origine. Un retour à l’ancien EXE seul ne restaure pas les données partagées modifiées.

## Historique utile

Le précédent run `48403016168` avait déjà réussi **94/94 sur les deux EXE**, mais sa variable PowerShell `$executionContext` entrait en collision avec la variable automatique protégée `$ExecutionContext` : aucun reçu final ni ZIP original n’avait été conservé. Le correctif `3fa85544` touche uniquement les scripts et le workflow d’évaluation : renommage, contrôle préalable des variables protégées et conservation diagnostique des originaux. Il n’altère ni l’application `539e05b`, ni les harnais, ni leurs limites.

Les échecs de recherche de `22ede42`, les dépassements UI de `d07de17` et les anciens diagnostics User restent conservés dans le [rapport historique à b77b38f](https://github.com/M4D135/GLPI-Pilot/blob/b77b38fe351f8e27bf3ead57785f6c83a9ceec1a/docs/benchmarks/2026-12-09-539e05b-qualification-status.md). Les temps du précédent runner AMD EPYC 9V74 ne sont pas utilisés pour attribuer un gain causal au correctif de script sur le nouveau Xeon.

## Clôture de l’évaluation temporaire

Les calculs ont utilisé le runner standard `windows-2025` du dépôt temporairement public. Aucun runner payant ni augmentation de plafond de dépenses n’a été activé. L’API du run confirme zéro artefact Actions ; les fichiers sont conservés comme assets du brouillon de release. Le [constat de clôture](evidence/2026-12-09-539e05b/full-packs/closure-status.json) distingue le calcul terminé, le workflow désactivé et la visibilité privée désormais confirmée. Le dépôt KBZA d’origine est resté privé.

**Workflow désactivé ; dépôt temporaire repassé en privé.** La lecture de l’API GitHub du 10 décembre 2026 à **7 h 01 min 58 s à Paris (06:01:58 UTC)** confirme `visibility=private` pour `M4D135/glpi-kbza-qualification` et `state=disabled_manually` pour son workflow. La vérification du compte qui bloquait le changement est terminée. Cet horodatage est celui du constat, pas celui de l’application exacte du changement.

La qualification technique, les originaux et leurs preuves sont conservés dans le brouillon de release. La PR reste en brouillon et la release non publiée. Cette évaluation ne qualifie pas la redistribution publique générale de KBZA, ni son mode de recherche imposant une borne stricte de mémoire virtuelle sous Cygwin. La clôture de visibilité est confirmée par la lecture API du 10 décembre 2026, consignée dans le constat de clôture.
