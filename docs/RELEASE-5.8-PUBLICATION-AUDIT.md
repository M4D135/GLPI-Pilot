# Publication 5.8 : inventaire, barrières et migration depuis 5.7

> **Mise à jour du 19 décembre 2026.** Cet audit décrit l’état du 9 décembre et n’a pas été réécrit. Depuis, la diffusion publique des packs qui contiennent KBZA a été autorisée (décision du 17 décembre 2026, voir [Intégration KBZA](KBZA-INTEGRATION.md)) et des packs 5.9 sont publics.

Audit du 9 décembre 2026. **Aucune publication ni transmission du composant KBZA privé vers le dépôt public n’a été effectuée.** Le mode `PrivateKnowledgeEvaluation` du constructeur reste réservé à la qualification privée. Le contrat courant du noyau n’accorde pas sa redistribution publique : un pack complet peut donc être qualifié en privé tout en restant impubliable publiquement.

## Corrections raccordées

Les scripts utilisent désormais [release58_policy.py](../build-tools/release58_policy.py) pour déterminer l’inventaire selon la version.

| Version | Originaux applicatifs inspectés | Poids de chat séparés dans cette publication |
| --- | --- | --- |
| 5.0 à 5.7 | PROD-LIGHT | Archive Qwen3.5-2B historique. |
| 5.8 et suivantes | PROD et PROD-LIGHT | Aucun : téléchargement des modèles depuis le catalogue. |

[select-verified-release.py](../build-tools/select-verified-release.py) exige deux SHA-256 distincts pour une publication 5.8, les deux originaux du même run et de la même tentative, et le succès du démarrage natif des deux éditions. Les reçus doivent préciser le périmètre public et porter la même empreinte d’exécutable et de manifeste de connaissances. Un reçu de workflow privé ne remplace pas la qualification publique `windows.yml`.

[retain-ci.py](../build-tools/retain-ci.py) admet PROD et PROD-LIGHT à partir de 5.8. Avant de sceller un original destiné au run public, il appelle le vérificateur canonique du pack avec `private_evaluation=False`. Ce contrôle précède l’upload public d’artefact, qui serait déjà une redistribution. Il vérifie aussi que les octets copiés n’ont pas changé depuis cette validation complète.

[publish-release.sh](../build-tools/publish-release.sh) copie les deux originaux inspectés, vérifie leurs empreintes, contrôle le pack complet, puis prépare leurs deux noms stables. Il n’assemble plus le modèle Qwen séparé pour 5.8. Les contrôles de run, commit main, tag, inventaire exact et comparaison après téléchargement sont conservés. Les deux noms stables sont comparés aux originaux. Le script ne transmet jamais `--private-evaluation` au vérificateur.

Les chemins publics 5.8 requièrent en plus :

```text
EXPECTED_PROD_SHA256
EXPECTED_LIGHT_SHA256
GLPI_KBZA_RUNTIME_MANIFEST_SHA256
GLPI_KBZA_QUALIFICATION
GLPI_KBZA_QUALIFICATION_SHA256
```

Le rapport Windows doit être un fichier borné dont les octets correspondent à l’empreinte inspectée. Ces entrées ne donnent aucune autorisation de redistribution. Le vérificateur canonique conserve le refus fondé sur le noyau privé, même si quelqu’un remplace artificiellement `publication_scope` ou `publicationAllowed` dans une archive.

Le sélecteur conserve sa CLI historique pour les anciennes versions. Pour 5.8, ajouter `--prod-sha256 <SHA_PROD>` à la commande existante, qui reçoit toujours l’empreinte LIGHT comme dernier argument positionnel.

## Raccordement public restant — volontairement non activé

`windows.yml`, `Invoke-WindowsCi.ps1` et `publish-verified-release.yml` n’ont pas été modifiés par cet audit. Leur état actuel reste incompatible avec une publication 5.8 complète et échoue sans promouvoir un pack partiel. Le workflow privé construit déjà les deux éditions avec `PrivateKnowledgeEvaluation` ; il reste le parcours de qualification du composant privé.

**Fusion de la 5.8 dans `main` sans release publique (décision de David, 10 décembre 2026).** Pour que la qualification publique déclenchée par `main` reste exacte, `windows.yml` lit la version du projet : à partir de 5.8.0, le job `Windows x64 · contrôles réels et packs` n’est pas lancé, et le résumé du run l’annonce. Tous les autres contrôles s’exécutent. Aucun pack n’est construit ni joint, et `publish-verified-release.yml` refuse donc toute publication depuis ces runs. Les packs 5.8 qualifiés restent ceux du dépôt privé de qualification. Le raccordement ci-dessous remplacera cette porte quand un composant effectivement redistribuable existera.

Le raccordement public minimal, après obtention d’un composant effectivement redistribuable, est le suivant :

1. **Entrée de construction.** Fournir à l’étape `BuildPack` un répertoire de connaissances complet préalablement vérifié, son SHA-256 de manifeste runtime et son rapport Windows. Ajouter à `Invoke-WindowsCi.ps1` les paramètres correspondants et les transmettre à `build.ps1` : `-KnowledgePackDirectory`, `-KnowledgeRuntimeManifestSha256`, `-KnowledgeQualification`. Transmettre aussi le `-SourceCommit` attendu. Le parcours public ne doit pas passer `-PrivateKnowledgeEvaluation` ni offrir un commutateur de contournement dans son formulaire.
2. **Contrôle avant conservation.** Appeler `verify-release-packs.py` sur les deux ZIP avec les entrées KBZA, sans `--private-evaluation`. Fournir les trois variables `GLPI_KBZA_*` aux étapes de conservation. Les empreintes et rapports doivent provenir du même parcours de qualification, sans téléchargement automatique d’un artefact du dépôt privé.
3. **Démarrage des deux éditions.** Conserver le démarrage LIGHT existant et ajouter `PackStartupProd`, sous le nom exact `Démarrer les vrais EXE, vérifier le zoom et le PDF · PROD`. Le nom de l’étape LIGHT reste `Démarrer les vrais EXE, vérifier le zoom et le PDF · PROD-LIGHT`.
4. **Deux originaux.** Ajouter une étape `Conserver le pack PROD Windows (runtime WebView2 inclus)` avec le chemin `steps.pack.outputs.prod-pack-path`, puis joindre cet original avec `archive: false`, comme LIGHT. Le sélecteur contrôle les fenêtres temporelles de ces deux étapes et leurs reçus officiels. Corriger le résumé qui dit encore que PROD n’est ni conservé ni publié.
5. **Formulaire de promotion.** Dans `publish-verified-release.yml`, ajouter l’empreinte PROD inspectée ; utiliser `--prod-sha256` pour les deux sélections ; récupérer séparément les identifiants d’artefacts PROD et LIGHT. Copier les octets exacts dans le magasin attendu, vérifier chaque SHA, puis fournir les variables de preuve KBZA au script de publication. Aucun asset provenant directement d’une qualification privée ne doit être aspiré par ce formulaire public.
6. **Migration.** L’étape `UpdateStartup` actuelle exerce LIGHT et le parcours historique 4.0.19. Elle ne démontre pas une migration exécutée par le lecteur 5.7 vers les packs 5.8. Le parcours de transition retenu doit posséder son propre essai natif avant d’être annoncé comme fonctionnel.

Il ne faut pas activer seulement les étapes d’upload : le maintien du contrôle public avant conservation est nécessaire pour ne pas publier le noyau privé comme artefact Actions, même sans créer de release GitHub.

## Mesures de taille

Les mesures portent sur le staging complet privé BGE + OpenCode + KBZA, vérifié avant l’audit. La compression a été comptée en mémoire, fichier par fichier, avec DEFLATE niveau 6 ; aucun ZIP supplémentaire n’a été enregistré. **Ce calcul n’est pas le poids final des ZIP Windows.** Il exclut l’exécutable applicatif, Playwright, le moteur d’inférence, les ressources de l’application et les navigateurs.

| Élément | Taille non compressée | Mesure de compression |
| --- | ---: | ---: |
| Connaissances, licences et manifeste | 439 049 941 octets | 416 121 262 octets DEFLATE. |
| OpenCode et reçu | 278 506 401 octets | 132 592 622 octets DEFLATE. |
| KBZA, runtime, sources et notices du runtime | 1 329 726 102 octets | 833 142 920 octets DEFLATE. |
| **Ensemble connaissances** | **2 047 282 444 octets** | **Environ 1 383 458 308 octets ZIP**, en incluant l’estimation des en-têtes. |

Le staging contient 7 391 fichiers avec le manifeste. Le plus gros fichier est BGE, à 437 778 496 octets ; le plus long chemin d’archive contient 134 caractères. Les 26 fichiers llama.cpp Windows réellement utilisés ajoutent 50 188 061 octets non compressés, mesurés dans l’archive officielle épinglée. Le WebView2 fixe de PROD ajoute 701 153 191 octets selon son manifeste vérifié. **Connaissances + llama.cpp + WebView2 représentent donc déjà 2 798 623 696 octets**, avant le reste de PROD.

Le relevé complet et ses hypothèses sont enregistrés dans [la mesure JSON](benchmarks/2026-12-09-knowledge-pack-size.json). Les archives Cygwin incluses sont les sources et offres requises pour leur distribution ; leur retrait pour réduire la taille nécessiterait une stratégie de conformité distincte et vérifiée.

## Blocages de la mise à jour depuis 5.6.1 et 5.7

Le tag local `v5.6.1` (`e895ce5f89152ae52f5ae05d107e8c76c8823c7b`) et la source 5.7.0 du commit `306c6ca92df5f128a6278d194c87979328281eb1` fixent les mêmes limites dans `UpdateService` :

| Limite | Lecteurs 5.6.1 et 5.7 | Lecteur 5.8 du candidat |
| --- | ---: | ---: |
| ZIP entrant | 768 Mio : 805 306 368 octets | 2 Gio : 2 147 483 648 octets. |
| Ensemble décompressé | 2 Gio : 2 147 483 648 octets | 5 Gio : 5 368 709 120 octets. |
| Fichier individuel | 768 Mio | 1 Gio. |
| Fichiers | 20 000 | 50 000. |

L’ensemble connaissances seul dépasse déjà largement la capacité d’archive du lecteur 5.7. Avant tout autre fichier applicatif, il ne reste que 100 201 204 octets sous sa limite de contenu décompressé ; après les fichiers llama.cpp, il reste 50 013 143 octets. PROD dépasse de façon certaine la limite décompressée avec son WebView2 fixe. Le premier saut ne peut donc pas être rendu compatible en changeant uniquement les constantes du programme 5.8 : c’est encore le programme 5.7 qui valide le ZIP avant installation. Le choix d’un ZIP sur un partage réseau applique les mêmes limites.

Le parcours retenu est le remplacement manuel dans un répertoire séparé, en conservant l’ancien programme et une sauvegarde de son profil partagé. La [procédure des notes 5.8](RELEASE-5.8.0.md#remplacer-manuellement-une-installation-561-ou-57) précise les chemins réels, les modèles, la configuration de déploiement et le retour arrière. Elle attend la remise d’un pack qualifié ; elle ne crée aucune version de transition et ne demande pas de désactiver les vérifications du programme installé.

Le remplacement automatique exige aussi la même édition WebView2. Une installation LIGHT ne peut pas être remplacée par PROD au travers de ce mécanisme. Les deux téléchargements stables doivent donc rester distincts.

### Espace et durée

Pendant une transaction, l’application conserve le ZIP téléchargé, la préparation extraite, une sauvegarde de l’ancienne installation et une copie entrante du nouveau pack. Si ces emplacements partagent un volume, une estimation prudente de l’espace libre supplémentaire est `ZIP + 2 × nouveau contenu + ancienne installation`. La première préparation de KBZA peut en outre copier environ 1,33 Go de runtime dans un emplacement privé du compte. La mesure du véritable pic disque reste à effectuer sur Windows ; elle doit inclure la sauvegarde et le retour arrière, pas seulement la taille du téléchargement.

La hausse de taille multiplie les lectures et vérifications SHA-256. Les budgets du harnais et le démarrage confirmé doivent être mesurés avec les vrais packs, sans étendre automatiquement les délais lorsqu’un test échoue. Le message de taille maximale de `UpdateService` a été aligné sur sa limite effective : « au plus 2 Gio ».

## Vérification de ce lot

La suite `tests/ReleasePackChecks` passe avec **92 tests**, dont 17 nouveaux scénarios de publication 5.8. Elle couvre les deux éditions, les empreintes distinctes, l’exigence de deux preuves de démarrage réussies, les reçus publics cohérents, la garde de taille, les preuves manquantes ou altérées, le refus avant conservation d’un original privé et la modification des octets après inspection.

Un test lance le véritable script Bash de publication dans un répertoire isolé avec deux ZIP privés synthétiques et des commandes réseau factices qui échouent si elles sont appelées. Le script refuse ces ZIP **avant tout appel GitHub ou curl et avant téléchargement de modèle**. Ce test est destiné à Ubuntu, système du job de publication ; les autres contrôles sont portables. `bash -n` et `git diff --check` passent. Aucun binaire Windows de distribution n’a été exécuté par ce lot.
