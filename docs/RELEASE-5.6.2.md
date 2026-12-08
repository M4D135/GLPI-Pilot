# GLPI-AIPilot 5.6.2 · Recherche filtrée au démarrage

## Problème corrigé

L’option **Collecter au démarrage** annonce une collecte de la recherche GLPI active, avec ses filtres enregistrés. Le démarrage appelait pourtant la commande de collecte sans préciser ce périmètre. Depuis l’ajout de l’actualisation de l’historique à cette commande, une source de tickets réelle pouvait donc déclencher la lecture de tous les statuts, hors corbeille, dans les entités actives.

Sur une grande installation, une recherche courante pouvait ainsi devenir un inventaire de plusieurs centaines de pages. Les messages répétés d’attente de pagination donnaient peu d’indications sur cette augmentation du travail demandé.

## Correction

Le démarrage transmet explicitement le choix de la recherche affichée, comme le fait déjà la collecte programmée. Il retrouve le parcours d’export configuré, ses filtres et ses limites. Le contrôle d’une seule tentative par lancement, l’annulation et l’interruption pour consulter les tickets s’appliquent à ce même parcours.

Dans **Données**, **Exporter la recherche affichée** collecte la recherche filtrée. **Actualiser tout l’historique** demande l’index de tous les tickets visibles. La collecte maître des fiches possède son propre écran et ses réglages de reprise.

## Contrôles

Les suites de démarrage vérifient le périmètre transmis au moteur depuis le runtime et depuis le parcours de l’interface. Un scénario de navigateur utilise une recherche filtrée et un historique distincts sur un portail synthétique : il vérifie que le démarrage conserve la recherche et que la commande explicite d’historique reste disponible.

```sh
dotnet run --project tests/RuntimeSessionChecks -c Release -- --startup-collection-only
dotnet run --project tests/WebViewChecks -c Release -- --data-source-workflow-only
```

Le scénario de navigateur nécessite `GLPI_TEST_CHROMIUM`. La qualification Windows complète exécute ces parcours avec le navigateur du runner avant la publication du pack. Elle ne mesure pas les performances du portail privé d’une organisation.

Le contrôle de reprise après une lecture échouée ou partielle dispose aussi d’un délai d’annulation de 45 secondes pour chacun de ses deux passages, et d’une garde totale de 90 secondes. Une garde totale de 45 secondes pouvait interrompre ce scénario pendant son second passage. Les délais de lecture du navigateur, les données synthétiques et les assertions de reprise sont conservés.
