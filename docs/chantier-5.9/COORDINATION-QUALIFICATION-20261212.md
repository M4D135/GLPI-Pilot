# Qualification privée de GLPI-Pilot 5.9 du 12 décembre 2026

Le candidat `5fcf6b4` réunit la tête de la PR #12 (`335bb72`) et les correctifs de Claude sur le contrôle du reclasseur et la qualification Windows (`61e2392`, `1ae0c7c`). La base commune est `0519cb4`.

| Responsable | Branche ou poste | Périmètre réservé |
| --- | --- | --- |
| Claude Code, conversation « Conversation opencode glpi-pilot » | PC Windows 11 de banc, Intel UHD, 16 Go | Qualification en session interactive avec un second compte, construction PROD et PROD-LIGHT, démarrage des EXE. Répartition confirmée dans la conversation. |
| Codex, coordination | `agent/codex-59-qualification-20261212` | Tests du harnais et du noyau, relecture des preuves Windows, journal de livraison |
| Sources et banc | `glpi-pilot/sources-5.9-eb476750` dans le dépôt KBZA privé, puis lot distinct du banc | Origine, vérification des octets, comparaison stricte, seconde lecture des archives |
| Runtime | `agent/codex-59-cuda-20261212` | Installation facultative, choix du backend, diagnostic et repli |
| Mesures | Mac et Spark | Matériel, versions exactes, mesures de génération et de recherche sur corpus synthétique |

## Sources vérifiées

Le commit `eb476750d385bd7911fe1b364b14ba60db80aec8` existe dans le dépôt de mémoire sur le Mac et le Spark. Pour reproduire le composant, la branche privée ci-dessous contient les seuls 135 chemins épinglés et la notice. Son commit racine est distinct de la révision d’origine et ne transporte aucun historique de mémoire. Les objets Git et SHA-256 ont été revérifiés dans un clone indépendant après récupération depuis GitHub. Le manifeste amont conserve son empreinte `35df9cfa1dfa122e22699c93dbc3ffefbae4e855e16fa101f2f1ea8a96bea10f`. [Instantané privé vérifié](https://github.com/M4D135/kbza/commit/23e5a1c38b7fde3ab4b46f7c4f8d21a573580629).

## Contrôles effectués

| Hôte | Commande depuis la racine du dépôt | Résultat |
| --- | --- | --- |
| Mac arm64, SDK 10.0.401 | `dotnet run --project tests/TicketResolutionChecks/TicketResolutionChecks.csproj -- --harnais` | 21/21, dont les huit reçus incomplets, la réinstallation et la remise en service |
| Mac arm64, Python 3.14.7 | `GLPI_KBZA_SOURCE=<clone-privé> python3 -B -m unittest discover -s tools/kbza -p 'test_*.py' -v` | 47/47 avec les fichiers épinglés |
| Mac arm64, Python 3.14.7 | `GLPI_KBZA_PACK=<composant> GLPI_KBZA_PYTHON=<python3> dotnet run --project tests/RuntimeSessionChecks -- --kbza-only` | 5/5, dont la réouverture de l’historique, le refus interprofils et le reclassement |
| Spark Linux arm64 | Suites Python ReleasePackChecks, constructeur Cygwin, sondes Windows et RuntimeContract | 98 + 12 + 16 + 5 = 131 réussites |

Sur macOS, les gardes de chemins refusent l’alias système /var des dossiers temporaires. Pour le harnais, utiliser un répertoire temporaire privé et physique sous /private/tmp. Un chemin trop long dépasse la limite des sockets Unix et empêche le démarrage du composant de test.

Les résultats Windows, les SHA des deux ZIP et les mesures de modèles doivent être rattachés au commit de l’exécutable effectivement testé. Le PC de banc Intel et le Spark GB10 ont du matériel différent du PC Windows NVIDIA demandé.

## Composant KBZA sous Windows

Sur le HP EliteBook Intel UHD sous Windows 11 Pro x64, la qualification finale en session interactive et priorité normale a exécuté neuf étapes sur `1ae0c7c`. Le rapport original indique `passed` et `windowsQualified: true`. La relecture sur le poste a recalculé les 18 SHA-256 des sorties standard et d’erreur. Le SHA-256 du rapport original est `f7c1172e8662111afef461a5dce6cb89e8e9ceb5502eacad469fef52f5bda354`. Celui du manifeste approuvé est `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33`. [Résultats et empreintes des journaux](preuves-20261212/kbza-windows.json).

Les essais ont couvert la préparation du runtime Cygwin, ses primitives, la fermeture des dépendances, le pont de conversation, l’intégration .NET, la projection BGE, l’annulation, les droits du second compte et la vérification finale du composant. Le rapport laisse ouverts le budget de la recherche amont et la redistribution publique. Deux passages précédents ont échoué, le premier pour le lancement du second compte depuis la session de service, le suivant au délai de préparation sur le banc. Leurs rapports ont été conservés à part.

Le candidat combiné `5fcf6b4` garde les octets du pont, de l’hôte KBZA et du script de qualification. Son staging ajoute les contrôles du lanceur répertoriés dans la PR #12. Le staging et le contenu de chaque ZIP ont ensuite été vérifiés au commit du candidat. Le lancement sur un bureau Windows interactif fait l’objet d’un parcours distinct.

Les suites applicatives supplémentaires ont réussi sur le Mac avec le même SDK. ChatbotMasterChecks a passé 82/82 contrôles. Les filtres RuntimeSessionChecks ont passé 15/15 pour la mémoire, 18/18 pour les actions, 3/3 pour la pause et la reprise de l’index, et 6/6 pour les téléchargements. Les deux parcours Chromium RelaisLiveChecks (harnais et rôle Utilisateur) et les cinq scripts d’interface conversation, effacement KBZA, assistant, documents et harnais sont sortis avec le code 0. La suite ReleasePackChecks de la PR #12 a passé 98/98 sur macOS avec Bash 5.3 et un répertoire temporaire physique.

## Compatibilité des correctifs et réparation de BGE

Une copie temporaire de la PR #13 à `abdb5e7` a reçu les différences des PR #14 (identité des questions et abstention), #15 (moteur CUDA facultatif) et #16 (durée de vie du relais Linux). Sur le Spark arm64, le SDK 10.0.401 a compilé cet arbre sans avertissement ni erreur. Les 78 contrôles TicketResolutionChecks et les 101 tests ReleasePackChecks ont réussi ensemble. L’empreinte de l’arbre testé est `70af343e43fe0ef785bd4988cf10c50c34b69937`. Les ZIP Windows utilisent le candidat `5fcf6b4`. [Révisions et commandes du test conjoint](preuves-20261212/compatibilite-spark.json).

Sur le Mac, dans un profil temporaire vide, la commande de production du catalogue appelée par `--relais-install-check <pack> bge-m3` a repris un transfert HTTPS de BGE à 402 653 184 octets. L’installation a contrôlé les 437 778 496 octets du modèle. Après altération d’un octet de la copie de test, une seconde installation a restauré le poids exact depuis le transfert temporaire complet, conservé la copie endommagée et retrouvé les mêmes octets au lancement suivant. [Empreintes et étapes du contrôle de BGE](preuves-20261212/bge-reparation.json).

## Archives Windows du candidat

Le contrôle canonique a vérifié la provenance Git `5fcf6b415ca5024a1c72b097b35cbb3f35174186`, les octets du composant qualifié et les manifestes des deux éditions. Une seconde lecture sur le poste a décompressé chaque membre en flux, recalculé les SHA-256 et les CRC, vérifié l’exhaustivité des manifestes et recherché les signatures GGUF. Le seul poids trouvé est BGE-M3. Les sources KBZA, Cygwin et OpenCode correspondent aux pins. L’EXE commun a pour SHA-256 `926bd295983cc4f4380838cab20e7e6dea260fe571f9063042076efd8fb5682b`.

| Archive privée | Octets | Fichiers, manifeste inclus | SHA-256 du ZIP |
| --- | ---: | ---: | --- |
| GLPI-Pilot_5.9.0_PROD_Windows-x64.zip | 2 006 861 162 | 8 292 | `5e4f75b9698dcc09bc7a54d827ae0d73e3a9f295e1867b598a1fcdfdbdb7a040` |
| GLPI-Pilot_5.9.0_PROD-LIGHT_Windows-x64.zip | 1 552 100 196 | 7 966 | `ff69abd0016081e56a6dc9ce276acc63f5d70dcc7d6f0d7f3fed55dea12f46dc` |

Les ZIP restent sur le banc Windows sous `%USERPROFILE%\glpi-q59\glpi-5fcf6b4\artifacts\windows-ci\release`. PROD embarque WebView2 fixe. PROD-LIGHT utilise WebView2 Evergreen du poste. [Vérification canonique](preuves-20261212/packs-verification.json) · [Lecture indépendante du contenu](preuves-20261212/packs-controle-independant.json).

La préparation du harnais natif de `3db24a1` est terminée sur le poste. Le SHA-256 de `WindowsStartupChecks.dll` est `67defd0e19f2c9dc48620c83f36e862b0454f9162083769164ae97e80cbded0f`. Le 12 décembre à 12 h 06, le bureau Windows était verrouillé. Les manipulations WebView2 et la boîte d’enregistrement nécessitent une session ouverte.

Sur une copie temporaire réunissant aussi la PR #18 (`f6c3ee2`), la compilation du runtime sans avertissement a été suivie de 16/16 contrôles mémoire et de 5/5 contrôles sur le vrai noyau KBZA sur le Spark. Le premier répertoire temporaire, accessible en écriture au groupe, avait été refusé. Les cinq contrôles passent dans un répertoire privé avec `umask 077`. L’arbre Git de cet essai est `b0569212bd4a48d5ecd10a88f2d1b02ed489f501`.

## Parcours des processus sur Windows Intel

OpenCode 2.4.2 a utilisé le véritable moteur CPU du candidat avec le mini vérifié fourni séparément et un relais MCP branché sur des outils synthétiques. Le préchauffage a pris 69,05 s. Les quatre tours ont renvoyé du texte et le processus s’est arrêté, avec un appel d’outil pour le ticket 42. Le tour sur les coupures VPN a annoncé une recherche sans appeler d’outil ni proposer de solution. [Rapport OpenCode](preuves-20261212/opencode-windows.json).

Les deux EXE du candidat, chacun extrait de son ZIP, ont répondu « Paris » sous grammaire sur CPU. Les PID et les DLL chargées ont été relevés sur Windows. Chaque processus s’est terminé, avec le code `0xFFFFFFFF` lors de la fermeture standard. Sur une nouvelle génération prise en témoin, la fermeture du tube a laissé l’EXE s’arrêter de lui-même en 548 ms avec le code 0. Le délai de 300 ms prévu par le parent était écoulé. La PR #19 accorde jusqu’à 1 500 ms au déchargement normal. Son parent corrigé, essayé avec chacun des deux EXE d’origine, a obtenu deux sorties à zéro, en 633 et 688 ms, sans processus résiduel. Les archives privées ont été construites avant ce correctif. [Mesures des deux EXE](preuves-20261212/exe-residents-windows.json) · [Arrêt autonome](preuves-20261212/exe-arret-autonome.json) · [Deux EXE avec le parent corrigé](preuves-20261212/exe-parent-corrige.json) · [PR #19](https://github.com/M4D135/GLPI-Pilot/pull/19).

La copie finale des correctifs #14, #15, #16, #18 et #19 sur la base de qualification a passé 79/79 contrôles C# et 101/101 tests Python sur le Spark, sans conflit d’application ni avertissement de compilation. Cette vérification a utilisé l’arbre temporaire `038d97549841d7ddbdcf4ff9d8fd4e0be34671c9`. [Révisions et commandes](preuves-20261212/compatibilite-finale-spark.json).

Les mesures sur Mac, le rejeu sous charge réduite et la tentative du 35B sur Spark sont consignés dans la [PR #17](https://github.com/M4D135/GLPI-Pilot/pull/17). Le 9B a réussi six cas sur six en rapide, trois en équilibré et trois en approfondi lors de la campagne initiale. Un second essai sur trois cas en charge plus faible a donné les six réponses attendues en temps utile et deux réussites sur trois pour chacun des deux modes. Tous deux se sont abstenus malgré la source indiquant la version 4.6. Les cinq questions de recherche ont gardé leur première source après restauration du vrai fichier BGE. Le PC de banc permet de valider le repli CPU, et sa carte Intel laisse l’exécution CUDA sur NVIDIA à qualifier.

Le 12 décembre à 13 h 06 (heure de Paris), après une heure de surveillance, le HP présentait toujours l’écran de verrouillage. Le harnais interactif était à l’arrêt et aucun des deux journaux de démarrage graphique n’avait été créé. [État de la session et des deux journaux](preuves-20261212/bureau-windows.json).

## Parcours graphique des deux éditions sur le HP Intel

**Les deux parcours graphiques Windows ont réussi.** Sur le HP Intel, le 12 décembre 2026, le harnais `3db24a1` a démarré les exécutables du candidat `5fcf6b4` sur des profils isolés. PROD a passé 108/108 contrôles avec WebView2 fixe. PROD-LIGHT a passé 108/108 contrôles avec WebView2 Evergreen 159.0.4402.55. L’étape interactive a commencé à 13 h 31 et s’est terminée à 13 h 42 avec le code 0. Les SHA-256 des deux ZIP sont identiques avant et après. La tâche de test et ses processus étaient fermés au contrôle final.

Dans chaque édition, le harnais a vérifié la fenêtre native, l’export PDF de deux pages par la boîte d’enregistrement Windows et les restrictions du rôle Utilisateur. Après redémarrage, KBZA a retrouvé les quatre messages du premier fil avec leurs identifiants, dates et révisions. Poursuivre ce fil a ajouté deux messages et laissé le second fil intact.

Sur le profil initial, BGE était présent et OpenCode activé. Après le parcours sans modèle de chat, le harnais a placé dans le profil un téléchargement local complet du mini 4B au stade `.partial`. À la demande explicite d’installation via le pont de production, l’application a vérifié le fichier, finalisé son installation et sélectionné le modèle. OpenCode l’a reconnu à sa réactivation. Ce scénario couvre la reprise et la vérification d’un téléchargement. Les mesures de génération sur CPU figurent dans les essais séparés des exécutables.

Le script de banc `etape5-natif.ps1` a exécuté successivement `Invoke-WindowsCi.ps1 -Stage PackStartupProd` et `-Stage PackStartupLight`. Le premier essai à 13 h 30 s’était arrêté dans le script de maintien de l’écran allumé, avant de lancer un EXE. La correction de l’argument PowerShell a permis la relance. Les 216 assertions et les empreintes des journaux ont été relues séparément. [Résultats détaillés](preuves-20261212/parcours-windows-natif.json).
