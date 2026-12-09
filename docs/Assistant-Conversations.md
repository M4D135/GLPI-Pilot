# Conversations enregistrées et reprise

## Comportement

Le panneau des conversations affiche les échanges enregistrés dans l’installation et la source actives. Le serveur fixe le propriétaire et l’audience depuis le profil de la session ; ces droits ne viennent pas du navigateur. La liste propose une recherche dans les messages, l’ouverture, le renommage, la reprise et la suppression complète lorsqu’elle est autorisée par les dépendances de mémoire.

Une recherche dans les conversations utilise `Engine.context` de KBZA, puis rattache les passages aux conversations et revalide leurs sources. Le résultat indique si la recherche a combiné les mots et BGE, ou utilisé seulement les mots. Il annonce son périmètre borné. Une erreur de composant reste une indisponibilité visible ; elle n’est pas transformée en historique vide.

Les échanges retrouvés conservent leur rôle, leur date et leur référence de version. Ils ne constituent pas une preuve de l’état actuel d’un ticket, ni une instruction de l’utilisateur au tour courant. Le texte restauré n’est jamais converti en préprompt, commande, confirmation d’action ou règle du chatbot. Le contexte de la prochaine question est reconstruit et revalidé côté serveur depuis le journal de la conversation.

La carte historique attribue chaque message à **Vous** ou **Assistant**, avec sa date ; elle ne fournit pas un nom d’auteur historique supplémentaire. Continuer un fil reprend le même identifiant avec son contexte récent autorisé. Le passage ouvert sert de repère de lecture : il ne crée pas une branche à cette ancienne position et ne transmet pas automatiquement tout le journal au modèle. Les outils de recherche et de lecture permettent de retrouver les échanges plus anciens utiles à la demande.

Les réponses d’aide du chat Utilisateur conservent leur provenance : FAQ publiée, solution publique vérifiée ou fiche intégrée. La recherche dans l’historique vérifie encore cette source et l’identité de la session, y compris après redémarrage. Un passage retiré, devenu inaccessible ou dépourvu de provenance vérifiable reste masqué. Les références internes nécessaires à cette vérification ne sont pas affichées dans les conversations ni transmises au modèle.

Une demande « retiens que… » reste visible dans le fil comme proposition en attente ; la conserver dans l’historique ne confirme pas la mémoire et ne déclenche pas d’apprentissage automatique pour ce tour. La consultation des souvenirs, les demandes d’oubli et les refus sensibles conservent seulement une notice : les valeurs affichées, les textes à oublier, les secrets et les actions à confirmer ne sont pas recopiés dans cette notice. La carte indique le résultat réel de conservation, y compris lorsqu’elle est désactivée ou indisponible.

## Module d’interface

`web/js/pages/relais-conversations.js` exporte :

| Export | Rôle |
| --- | --- |
| `relaisConversations({ api, signal, getScope, onOpen, onNew, onDelete, onRename })` | Panneau de liste, recherche, ouverture et gestion. |
| `conversationPage(value)` | Validation et sélection des seules données nécessaires à l’affichage. |
| `mergeConversationPages(previous, next, direction = 'after')` | Fusion des pages précédentes ou suivantes et des fragments contigus d’un même message. |
| `conversationSourceCard(source, { onOpen, label })` | Carte d’un passage historique cité, datée et ouvrable. |

Le panneau renvoie `{ node, refresh, open, readMore, clearSearch, setSelected, dispose }`. `getScope()` fournit uniquement `{ installation, source: 'live' | 'cache' }`. En mode cache, une installation vide désigne le poste local avant configuration de GLPI ; le mode live exige une installation. `onOpen` reçoit les messages déjà chargés et fusionnés avec `id`, `title`, `restorable`, `anchor`, `before`, `hasBefore`, `after`, `hasMore`, `scope`, `selectedMessageId` et `displayOnly: true`. Le champ `displayOnly` décrit le contrat de l’interface ; la sécurité repose sur la reconstruction du contexte serveur, et non sur ce champ du navigateur.

L’ouverture depuis la liste commence par les messages les plus anciens. Une recherche ou une citation de conversation, telle que `C1`, ouvre une fenêtre autour de l’événement exact cité, puis fait défiler le fil jusqu’à lui. La carte conserve sa date, son attribution et un éventuel avis de correction. Le navigateur transmet l’identifiant opaque de l’événement au serveur ; une réponse ne contenant pas cette ancre est refusée, sans revenir silencieusement au début du fil.

Les boutons **Charger les messages précédents** et **Charger la suite de cette conversation** étendent la fenêtre déjà affichée. Les curseurs sont propres au périmètre, au fil et à leur direction ; la fusion conserve la limite opposée et l’ordre des séquences. Un message long peut être réparti sur plusieurs pages. Les offsets sont des points de code Unicode, conformément à Python : la fusion utilise `Array.from(content).length`. Seuls des fragments contigus ou des recouvrements identiques portant la même référence de version, la même empreinte et la même longueur totale sont joints. Une incohérence masque le fragment au lieu de fabriquer une citation. La reprise depuis n’importe quelle fenêtre conserve l’identifiant stable du fil ; elle reconstruit les derniers échanges autorisés côté serveur.

Les messages masqués après révocation d’une source restent explicitement masqués, sans contenu ni sources réinjectés. Une sélection d’installation ou de source différente annule la lecture précédente et ferme les dialogues ; une réponse tardive de l’ancien périmètre ne peut pas repeupler le panneau. Le signal de fin de page empêche de nouveaux appels.

## API

Les opérations utilisent l’enveloppe existante :

```js
api.call('relais.kbza.operation', {
  installation,
  source: 'live',
  action,
  arguments: { /* paramètres ci-dessous */ },
  confirmed: true // uniquement pour une mutation confirmée dans son dialogue
}, { signal });
```

| Action | Paramètres | Résultat utilisé |
| --- | --- | --- |
| `glpi-conversations` | `query: ''`, `limit: 30`, `after?` | `sessions`, `after`, `hasMore` |
| `glpi-conversation-search` | `query`, `limit: 12` | `matches`, `backend`, `withheld`, `coverage` |
| `glpi-conversation-read` | `conversation`, `limit: 40`, au plus un de `anchor?`, `before?`, `after?` | `id`, `title`, `messages`, `anchor`, `before`, `hasBefore`, `after`, `hasMore`, `restorable` |
| `glpi-conversation-rename` | `conversation`, `title` | `id`, `title` |
| `glpi-conversation-delete` | `conversation`, `mode: 'all'` | `deleted`, ou `state: 'blocked'` et sa raison |

Un résultat de suppression bloqué conserve le dialogue et la conversation dans la liste. Le panneau ne déclenche `onDelete` qu’après `deleted: true`. Le serveur assure l’effacement et la vérification des événements et éléments dérivés ; l’interface ne prétend pas avoir supprimé des éléments protégés.

## Effacement explicite d’un espace

Le panneau KBZA propose une action distincte « Effacer tout cet espace… ». Lorsqu’une consolidation ou une correction empêche la suppression d’un seul fil et que le serveur renvoie `nextAction: 'glpi-space-clear-plan'`, le dialogue peut aussi ouvrir cet aperçu. Un refus de suppression ciblée ne déclenche jamais un effacement global.

`openKbzaSpaceClear` dans `assistant-kbza.js` demande d’abord `glpi-space-clear-plan` sans mutation. L’aperçu affiche les libellés d’installation et d’audience calculés par le serveur, puis les six compteurs : conversations, messages, propositions apprises, consolidations, corrections et sauvegardes gérées. Il indique également la taille des fichiers concernés. Un aperçu incomplet ne peut pas être confirmé.

L’utilisateur doit cocher une confirmation explicite et cliquer sur l’effacement définitif. L’interface envoie alors uniquement la révision examinée et `acknowledge: 'all-conversations-and-knowledge'`, avec `confirmed: true`. Un changement d’installation ou de source invalide l’aperçu. Un plan périmé ou un effacement interrompu demande une nouvelle lecture du plan puis une nouvelle confirmation ; aucun nouvel essai de mutation n’est automatique.

Le bouton de reprise reste accessible lorsque le serveur annonce `erasurePending: true`, même si les opérations ordinaires de cet espace sont indisponibles. Le serveur garde alors la clôture de l’espace jusqu’à l’achèvement explicite de l’effacement. La réussite exige `state: 'cleared'`, `scopeWide: true`, `noResurrection: true` et le même identifiant d’espace que celui du plan. Les autres espaces et les copies exportées hors de KBZA restent hors du périmètre.

Après réussite, le panneau historique ouvre un nouveau fil et recharge sa liste. Le panneau de mémoire émet `pilot:kbza-space-cleared` avec l’installation et la source pour que le chat actif abandonne son contexte affiché correspondant. Les réponses tardives du panneau de mémoire sont invalidées après changement de périmètre ou effacement.

## Vérification

`tests/TicketResolutionChecks/relais-conversations-ui.cjs` exécute le module dans Chromium avec une API contrôlée. Les scénarios vérifient la liste, la recherche hybride, l’échappement du texte, le renommage confirmé, la suppression bloquée puis réussie, les pages et fragments Unicode dans les deux directions, le masquage des sources retirées, l’exclusion des rôles et commandes historiques non affichables, les réponses tardives après changement de périmètre, l’arrêt de la page et la carte de citation historique. Une fixture de 100 messages place le résultat au message 80 ; les pages avant/après retrouvent les 100 identifiants sans doublon, et une ancre absente ne remplace pas le fil ouvert.

`tests/TicketResolutionChecks/relais-ui.cjs` vérifie le raccordement dans la page Assistant complète : recherche au message 80, pagination, citation `C1` datée et corrigée, continuation avec le même identifiant, absence de LLM, suppression et remise à zéro après effacement de l’espace actif. Effacer un autre espace ne vide pas le fil courant ; effacer le bon espace annule la réponse en cours et crée un nouvel identifiant pour la prochaine question.

Le test de ce module ne remplace pas les essais intégrés de reprise côté serveur ou de recherche OpenCode. Les tests KBZA valident séparément les droits, la recherche réelle, la revalidation et les dépendances d’effacement.

`tests/TicketResolutionChecks/assistant-kbza-clear-ui.cjs` vérifie séparément l’aperçu complet, les compteurs, le consentement distinct, l’annulation, le changement de source, les réponses tardives, le plan périmé, la reprise d’un effacement interrompu et la séparation entre suppression d’un fil bloquée et effacement de tout l’espace. Il utilise une API contrôlée ; les tests du bridge valident l’effacement réel des données synthétiques.
