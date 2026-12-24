# Remplacement et retour arrière réels sous Windows

Ce harnais utilise le pack PROD-LIGHT déjà construit (seul pack publié depuis 3.14.0 ; un pack PROD reste accepté pour un essai local), son **véritable EXE** et son auxiliaire de maintenance pour exercer les comportements de processus et de verrouillage de fichiers Windows. Il n’effectue aucun téléchargement et ne cible aucune installation existante. Les moteurs de production [UpdateService](../../src/GlpiPilot/Core/UpdateService.cs) et [UpdateService.Transaction](../../src/GlpiPilot/Core/UpdateService.Transaction.cs) sont liés au projet.

Sa compilation ne constitue pas une exécution Windows. Le résultat du commit livré doit être lu dans les journaux de [UpdateStartup](../../build-tools/Invoke-WindowsCi.ps1) et le [rapport de vérification](../../docs/Rapport-verification.txt).

## Prérequis et commande de référence

Il faut Windows x64, une session de bureau interactive hors session 0, le pack PROD-LIGHT et le runtime WebView2 Evergreen (ou un pack PROD complet), et plusieurs gigaoctets libres pour les copies de travail. Le harnais refuse de démarrer si un processus `GLPI-Pilot` est déjà ouvert.

Définir `GLPI_TEST_V4_PACK` avec le chemin du ZIP PROD-LIGHT officiel 4.0.19. Le harnais vérifie son SHA-256 `601e94271257fdcaa9996f8d29f22c3da9eaa67f5ff5c4d133aa820833c95cd7`.

La CI [reconstruit le pack sur le runner Windows](../../build-tools/New-WindowsMigrationFixture.ps1) depuis le [commit source de la 4.0.19](https://github.com/M4D135/GLPI-Pilot/commit/1fccdf99977924f39853cdf9216826e58fbcfcd1). Elle contrôle l’arbre Git et le manifeste puis inscrit le SHA-256 du nouveau ZIP dans le harnais lors de sa compilation. Ce ZIP de migration reste temporaire. Le test vérifie les deux exécutables de cette reconstruction. Une reconstruction peut différer octet par octet du ZIP publié à l’époque.

Depuis la racine du dépôt, après construction et contrôle du pack :

```powershell
.\build-tools\Invoke-WindowsCi.ps1 -Stage UpdateStartup
```

Cette étape publie le harnais dans `artifacts/windows-ci/update-harness`, puis lui passe l’archive PROD-LIGHT exacte du run.

Exécution directe avec une archive déjà construite :

```powershell
dotnet publish tests/WindowsUpdateChecks/WindowsUpdateChecks.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -o .\artifacts\update-harness

.\artifacts\update-harness\WindowsUpdateChecks.exe `
  .\artifacts\windows-ci\release\GLPI-Pilot_5.0.0_PROD-LIGHT_Windows-x64.zip `
  .\artifacts\windows-update-evidence `
  .\artifacts\windows-ci\deployment-native-fixture\GLPI-Pilot.deployment.json
```

Pour un pack, le harnais attend exactement trois arguments : le ZIP PROD-LIGHT (ou PROD), le dossier de preuves et la configuration de déploiement fictive. [Pour un correctif](#le-correctif-publié), il en attend quatre. Adapter les chemins à la construction. La publication du harnais nécessite le SDK .NET 10 et ses dépendances ; dans un environnement hors ligne, effectuer d’abord la restauration depuis les sources locales autorisées, puis publier avec `--no-restore`. Les commandes du laboratoire sont décrites dans [GitHub et compilation](../../docs/GitHub-et-compilation.txt).

## Les quatre contrôles

| Contrôle | Comportement exigé |
| --- | --- |
| Application ouverte | Un véritable processus lancé depuis la copie du pack empêche le remplacement avant toute sauvegarde ; l’inventaire initial reste identique. |
| Fichiers verrouillés | Un EXE tenu ouvert sans partage de suppression empêche son remplacement. Un second cas bloque le retour arrière après le lancement simulé de la sonde : le résultat doit être `recovery-needed`, avec les anciens binaires et la sauvegarde indépendante conservés. |
| Démarrage sain | Le véritable auxiliaire installe le pack vérifié, lance l’EXE et reçoit l’acquittement de l’hôte après bootstrap et premier affichage WebView. La transaction devient `installed`, l’application reste ouverte et la sauvegarde est vérifiée. |
| Acquittement absent | Un dossier placé à l’emplacement du reçu empêche son écriture. L’auxiliaire doit arrêter le nouveau processus, rétablir les fichiers précédents, marquer `rolled-back` et relancer le pack antérieur. |

Les deux versions de fixture utilisent **le même EXE actuel**. La copie dite précédente possède des métadonnées de version `0.0.1` et un document propre à la fixture, avec un inventaire recalculé. Cela vérifie le remplacement et la restauration du pack entier ; cela ne prétend pas valider une migration de données entre deux véritables versions historiques.

Un fichier racine `personal-export.csv`, extérieur à l’inventaire du produit, doit être conservé. Le reçu de démarrage est contrôlé par nonce, version et PID. La politique de signature vérifie un état Windows explicite `Valid` ou `NotSigned` ; le harnais ne signe pas l’application et ne fournit aucun certificat.

## Le correctif publié

```powershell
.\artifacts\update-harness\WindowsUpdateChecks.exe `
  .\GLPI-Pilot_5.9.11-vers-<version>_Windows-x64.zip `
  .\artifacts\windows-patch-evidence `
  --patch .\dossier-installe
```

Le dossier installé contient `GLPI-Pilot.exe` et `wad` d’une version qui sait lire un correctif (6.1 ou plus récente). Le harnais travaille sur une copie et exige `4/4 Windows patch checks passed.` :

| Contrôle | Comportement exigé |
| --- | --- |
| Fichier du programme modifié | Le correctif est refusé, le message nomme le fichier et rien n’est préparé. |
| Installation depuis la page | Le harnais fait les gestes d’une personne dans le programme installé : dossier de diffusion, vérification, confirmation. L’avancement, puis le bilan, sont à l’écran. Le programme se ferme et sa nouvelle fenêtre s’ouvre. La sauvegarde est complète, `models` et les fichiers voisins restent identiques. Le correctif extrait n’est plus sur le disque. |
| Retour arrière demandé | Tous les fichiers de la version précédente reviennent et sa fenêtre s’ouvre. Une seule sauvegarde reste, celle de la version remplacée. |
| Nouvelle version arrêtée au démarrage | La version précédente est remise, vérifiée et rouverte. La dernière sauvegarde n’est pas touchée. |

[Le workflow](../../.github/workflows/update-patch-check.yml) construit deux versions du programme, puis [compose_patch.py](compose_patch.py) en fait un petit pack public installé et son correctif. Le moteur WebView2 de la machine de contrôle y tient lieu de celui du pack.

## Isolation et preuve

Chaque exécution crée un dossier marqué `GLPI-Pilot-Checks-Update-*`. Le profil synthétique est un sous-dossier temporaire explicitement autorisé par `GLPI_PILOT_TEST_MODE=1` et `GLPI_PILOT_TEST_ROOT`. Aucun profil SSO ou réglage personnel existant n’est utilisé, déplacé ou remplacé.

Les extractions sont bornées et leurs chemins vérifiés. Les états, fichiers de transaction et sauvegardes restent dans ce périmètre. Le programme contrôle en fin d’essai les empreintes des réglages synthétiques et du ZIP original.

Pour lancer l’auxiliaire, un processus `cmd.exe` de fixture déjà terminé représente la fermeture ordonnée de l’ancienne application ; son PID et son heure de création sont inscrits dans la transaction. L’auxiliaire conserve ses contrôles réels de provenance et de processus parent.

Les preuves comprennent `windows-update-fixture.log`, les diagnostics de l’application et, pour chaque scénario ayant atteint cette étape, `transaction.json`, `outcome.json` et `health.json`. La CI conserve également `windows-update-build.log` et `windows-update-checks.log`.

## Temps, disque et nettoyage

Chaque phase possède un budget propre de 12 ou 20 minutes. Le parcours de migration part des vrais binaires v4.0.19, puis vérifie la variante Standard seule et la variante à deux lanceurs. Le nouveau processus v5 est unique. Son auxiliaire de restauration vérifie les empreintes des deux anciens EXE et attend l’acquittement du v4 restauré.

Après un échec de santé, l’auxiliaire demande d’abord la fermeture normale de la seule fenêtre qu’il a lancée, avec une limite de **25 secondes** pour le protocole de brouillons et la libération du WebView. Si nécessaire, il arrête ensuite cette arborescence de processus et attend l’hôte jusqu’à **5 secondes**. Les déplacements du retour arrière disposent d’un budget commun de **10 secondes** pour les refus d’accès ou de partage Windows transitoires ; un verrou persistant conserve le résultat `recovery-needed` et la sauvegarde vérifiée. Le bilan conserve séparément l’échec initial et l’erreur de restauration. Une régression Windows de `UpdateChecks` tient réellement le dossier `wad` sans partage de suppression, vérifie que le déplacement est refusé, puis libère ce verrou pendant le retour arrière.

Avec un pack PROD, le runtime fixe représente environ 700 Mo décompressés ; le pack PROD-LIGHT n’en contient pas. Installation, staging, sauvegarde et copie intermédiaire peuvent occuper plusieurs gigaoctets dans un seul cas. Le harnais nettoie les copies terminées **entre les scénarios**, y compris entre les deux cas de verrouillage ; il ne conserve que les petits diagnostics dans le dossier de preuves.

Dans `finally`, les auxiliaires sont arrêtés avant leurs enfants. Seuls les processus dont l’exécutable appartient aux dossiers marqués de la fixture sont ciblés ; les familles runtime incluent `msedgewebview2`, `node`, `notification_helper` et `platform_experiences_helper`. Les dossiers ne sont supprimés qu’après contrôle du marqueur et absence de liens de fichiers.

La réussite exige un code de sortie `0` et exactement :

```text
4/4 Windows update checks passed.
```

Une erreur d’environnement, de contrôle ou de nettoyage produit `1`. Ce protocole complète [UpdateChecks](../UpdateChecks), qui exerce les archives et transactions synthétiques hors ligne, et [WindowsStartupChecks](../WindowsStartupChecks/README.md), qui pilote la fenêtre et ses contrôles. Il ne valide ni un fournisseur externe ni le portail GLPI privé.
