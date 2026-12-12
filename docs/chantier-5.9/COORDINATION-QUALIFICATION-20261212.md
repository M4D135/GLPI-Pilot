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
