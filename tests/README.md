# Vérifier GLPI Pilot

La chaîne de référence est [Windows](../.github/workflows/windows.yml). Le script [Invoke-WindowsCi.ps1](../build-tools/Invoke-WindowsCi.ps1) contrôle codes de sortie, résumés de réussite et délais des processus. Un simple build depuis Linux ne remplace pas les étapes Windows.

## Moteurs et fichiers locaux

Avec le SDK .NET 10, chaque projet console s’exécute ainsi :

```sh
dotnet run --project tests/CompletionChecks/CompletionChecks.csproj -c Release
```

Les dix-huit suites métier sont : StartupDiagnosticsChecks, StartupResilienceChecks, FoundationChecks, WorkplaceChecks, ConfigurationChecks, DashboardChecks, DashboardLayoutChecks, PreviewQueryChecks, TechnicianWorkloadChecks, CityDetectionChecks, TourPlanningChecks, QueryChecks, NativeImportChecks, ExportChecks, AnalyticsChecks, CompletionChecks, UpdateChecks et LanguageAssistantChecks.

Les dernières suites vérifient notamment :

- **AnalyticsChecks** : comparabilité, ruptures, cohortes, mouvements, scénarios, index, effectifs datés et reconstruction des périmètres historiques.
- **CompletionChecks** : isolation des profils/identités, points de reprise, échantillon de valeurs, horaires, recettes, santé des sources, alertes de variation, conflits de configuration et ordonnanceur.
- **UpdateChecks** : provenance et inventaire des ZIP, chemins Windows, intégrité, politique de signature, correctif publié et ses refus, dossier réseau, préparation, restauration et effacement des anciennes sauvegardes sur fichiers synthétiques.
- **LanguageAssistantChecks** : contexte choisi, DSL borné, citations exactes, rejet des sorties incorrectes et du contexte périmé. Les fournisseurs sont simulés, sans appel externe.

Les tests créent leurs fichiers dans des répertoires temporaires. Les preuves finales et nombres de contrôles sont consignés dans [Rapport-verification.txt](../docs/Rapport-verification.txt) et les journaux du commit livré.

## Navigateur isolé

BrowserChecks, AutomationChecks et TicketDetailChecks utilisent Chromium sur des routes synthétiques. `GLPI_TEST_CHROMIUM` peut désigner l’exécutable Chromium disponible. Les contrôles DOM complémentaires s’exécutent avec `tests/NativeDomChecks/run.cjs` et le module Playwright du build.

La collecte couvre expiration SSO, réseau interrompu, reprise contrôlée, portée modifiée, pagination, téléchargements invalides et échantillon dont les identifiants concordent mais pas les cellules. Les formulaires d’affectation, suivi et tâche sont des pages de test ; aucun GLPI réel n’est modifié.

## Windows et packs

Exécuter les étapes dans l’ordre depuis PowerShell 7.2 ou plus :

```powershell
./build-tools/Invoke-WindowsCi.ps1 -Stage BclChecks
./build-tools/Invoke-WindowsCi.ps1 -Stage BrowserChecks
./build-tools/Invoke-WindowsCi.ps1 -Stage LibraryAcquisitionChecks
./build-tools/Invoke-WindowsCi.ps1 -Stage WebViewChecks
./build-tools/Invoke-WindowsCi.ps1 -Stage BuildPack
./build-tools/Invoke-WindowsCi.ps1 -Stage PackStartup
./build-tools/Invoke-WindowsCi.ps1 -Stage UpdateStartup
```

Dans la qualification (`.github/workflows/windows.yml`), les quatre premières étapes forment le job **Windows x64 · contrôles C# et WebView** et les suivantes le job **Windows x64 · contrôles réels et packs** : après un échec des packs, `gh run rerun <run> --failed` ne relance que ce second job. **UpdateStartup** exerce le remplacement réel sur le pack PROD-LIGHT publié ; le pack PROD n'est construit que pour vérifier l'exécutable commun. La reconstruction DEV n'est plus dans la qualification : `-Stage BuildPack -IncludeDevRebuild` la lance, comme le workflow manuel `dev-rebuild.yml`.

**WebViewChecks** exécute les contrôles des opérations C# et les parcours des modules HTML/CSS/JavaScript de production : socle, analyses, travail personnel et terrain. Les suites utilisent des données synthétiques et le pilote officiel .NET de Playwright. Elles ne remplacent pas le démarrage du véritable hôte Windows.

Le parcours privé `dotnet run --project tests/WebViewChecks -c Release -- --relais-history-only` utilise le composant KBZA fourni par `GLPI_KBZA_PACK`, Chromium indiqué par `GLPI_TEST_CHROMIUM` et, hors Windows, l’interpréteur Python indiqué par `GLPI_KBZA_PYTHON`. Sur macOS, `TMPDIR` doit désigner le chemin physique du dossier temporaire pour le stockage SQLite privé. Le contrôle crée deux conversations depuis le formulaire. Après recréation de l’hôte C# et du contexte Chromium, il ouvre les deux fils, continue le plus ancien et vérifie les références des messages dans le journal du profil temporaire. Une recherche par sujet et une question de rappel vérifient le repère visible dans le premier fil.

Les parcours dédiés `--library-only`, `--navigation-only` et `--shared-operations-only` vérifient la bibliothèque, le menu personnalisable et les reprises des outils partagés. `--palette-only` utilise la véritable recherche SQLite et le pont C# pour contrôler le numéro exact, l’isolation des installations, les commandes clavier et la conservation d’une saisie en cours. `--library-workflows-only` exerce les bilans persistants, leur pagination, la reprise et la comparaison des conflits. Les captures de chaque parcours sont conservées séparément dans les journaux de CI.

`TicketLibraryChecks` couvre aussi le journal de collecte et les preuves de confirmation ; `RuntimeSessionChecks` vérifie le parcours d’acquisition, l’annulation et les exports de paires concurrentes. Les scénarios PostgreSQL restent un job distinct sur un véritable serveur éphémère. Les comptes finaux sont calculés depuis les résumés effectifs, sans compter deux fois un journal recopié ou les mêmes cas portables rejoués sur un second système.

`TicketLibraryKnowledgeChecks` couvre le corpus SQL versionné destiné aux intégrations futures : champs, cellules, observations, texte, provenance, confidentialité observée, couverture, confirmation et archives. Neuf cas s’exécutent sans navigateur sur SQLite ; trois autres contrôlent les mêmes vues après de vrais échanges PostgreSQL. La migration FTS est vérifiée sans réécrire les documents ou la file de synchronisation.

`TicketResolutionChecks` vérifie le classement des précédents, les codes d’erreur, les correspondances insuffisantes, l’isolation entre installations, l’exclusion des contenus incomplets ou non confirmés, les extraits exacts et les limites de recherche sans mutation de la bibliothèque. Le parcours `WebViewChecks --resolution-only` utilise le même moteur C# depuis le lecteur et vérifie le retour vers la fiche de départ.

**PackStartup** et **UpdateStartup** exigent Windows et une session de bureau interactive ; ils refusent de démarrer si un processus GLPI Pilot existe déjà. Chaque harnais extrait le pack PROD dans un dossier temporaire marqué et active explicitement un profil synthétique isolé, sans jonction ni remplacement des réglages personnels. Le premier teste le vrai hôte WinForms/WebView2, la navigation, les thèmes, le zoom natif persistant, l’instance unique et la fermeture. Le second teste le refus d’un processus actif, l’EXE verrouillé, le remplacement réel avec acquittement du premier affichage, puis le retour arrière après échec de démarrage provoqué. La restauration bloquée conserve les sauvegardes et le diagnostic.

Les commandes directes, délais et preuves attendues sont décrits dans [WindowsStartupChecks](WindowsStartupChecks/README.md) et [WindowsUpdateChecks](WindowsUpdateChecks/README.md). Le correctif publié est essayé à chaque changement par [Mise à jour par le correctif](../.github/workflows/update-patch-check.yml), avec deux vraies versions du programme. Le contrôle du runtime fixe est [RuntimePackagingChecks](RuntimePackagingChecks/Program.ps1) ; il vérifie le cache et ses empreintes sans lancer le runtime. Pour construire les packs hors ligne, utiliser les SDK, source NuGet et runtime locaux décrits dans [GitHub et compilation](../docs/GitHub-et-compilation.txt). Les étapes CI connectées préparent explicitement leurs dépendances.

Les packs ne sont promus en Release qu’après réussite des étapes. Chaque ZIP possède `wad/version.json`, son inventaire SHA-256 et le même EXE que l’autre édition. Le certificat Authenticode demeure un prérequis externe facultatif ; absence de certificat signifie pack non signé.
