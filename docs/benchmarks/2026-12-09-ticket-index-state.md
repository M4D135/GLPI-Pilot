# Index des titres : état terminal cohérent

## Échec observé sous Windows

Le [run 48241542904](https://github.com/M4D135/GLPI-Pilot/actions/runs/48241542904), sur le source `803f0d0fe0ed6a21f4eae34a8ad8739bf8e5b8f7`, passe la compilation, les contrats du chatbot, la génération, le harnais et la mémoire. L’index conserve bien les 180 000 titres synthétiques et passe les filtres, les contrôles vectoriels et la pause pendant le chat. Il échoue ensuite sur la vérification de reprise complète. Les étapes UI, pack et probe suivantes ne sont pas exécutées dans ce run.

Le contrôle échoue environ 0,84 seconde après la pause ; son budget d’attente n’est pas épuisé. Le problème se situe dans la réponse de `library.index.get` : l’état de la base est lu avant l’activité du travail en arrière-plan. Si ce travail se termine entre ces deux lectures, la réponse peut associer un état ancien et une activité terminale.

## Reproduction déterministe et effet

La fixture conserve la véritable pause et la véritable reprise. Elle suspend seulement la vérification finale avec le délégué de page déjà prévu pour les tests. Un `SynchronizationContext` de fixture retient la continuation de la lecture de l’état après sa première réponse de base. La fixture libère ensuite le travail, attend sa tâche réelle, puis reprend la lecture de l’API. Aucun état de base, résultat produit ou callback de production n’est remplacé.

L’ancien code renvoie exactement :

```json
{
  "state": { "state": "running", "indexed": 6, "complete": false },
  "activity": { "running": false, "state": "completed" }
}
```

La reprise a donc bien eu lieu ; son affichage est incohérent pendant cette fenêtre. L’interface continue son rafraîchissement périodique, mais peut brièvement proposer une reprise inutile. Le test quitte sa boucle sur l’activité terminée puis refuse l’état partiel, conformément à son contrat.

## Correctif et preuve locale

L’API capture désormais l’activité **avant** les lectures persistées. Les opérations de contrôle et de démarrage sont sérialisées : un travail déjà terminé a donc achevé ses écritures avant la lecture de l’état. Un travail qui se termine ensuite reste annoncé occupé jusqu’au prochain rafraîchissement. Aucun délai, filtre, mécanisme de pause ou critère de complétude n’est modifié.

Le même scénario échoue sur l’ancien code puis passe sur le correctif. Les cinq répétitions locales passent chacune cinq contrôles : page conservée pendant le travail, pause effective, snapshot cohérent, reprise exacte à six titres sans LLM et refus d’accès au profil utilisateur. La compilation ne produit ni erreur ni avertissement. Ce résultat Linux de fixture demande sa confirmation par la suite Windows ; il ne constitue pas un test sur les tickets réels du poste.

| Preuve conservée | SHA-256 |
| --- | --- |
| Archive du run Windows échoué, sept journaux | `db35d42320b8f90dfa2a9c5d4a936ce275c25e231738aa662a8159f3db928c55` |
| Reproduction locale avant correctif | `672aaa16b1998565efbba87986ad8d8a65e92c7f43fdcb5fb6309048dc10c693` |
| Cinq répétitions après correctif | `49fa257c3815ad00476753cfc23ab853d819996b91b756afcb42a932775d8968` |

Code : [lecture de l’état](../../src/GlpiPilot/Runtime/PilotApplication.TicketSearchIndex.cs), [scénario de non-régression](../../tests/TicketSearchIndexChecks/RuntimeChecks.cs).
