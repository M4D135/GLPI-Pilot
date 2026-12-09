# Conversations enregistrées et reprise

## Comportement

Le panneau des conversations affiche les échanges enregistrés dans l’installation et la source actives. Le serveur fixe le propriétaire et l’audience depuis le profil de la session ; ces droits ne viennent pas du navigateur. La liste propose une recherche dans les messages, l’ouverture, le renommage, la reprise et la suppression complète lorsqu’elle est autorisée par les dépendances de mémoire.

Une recherche dans les conversations utilise `Engine.context` de KBZA, puis rattache les passages aux conversations et revalide leurs sources. Le résultat indique si la recherche a combiné les mots et BGE, ou utilisé seulement les mots. Il annonce son périmètre borné. Une erreur de composant reste une indisponibilité visible ; elle n’est pas transformée en historique vide.

Les échanges retrouvés conservent leur rôle, leur date et leur référence de version. Ils ne constituent pas une preuve de l’état actuel d’un ticket, ni une instruction de l’utilisateur au tour courant. Le texte restauré n’est jamais converti en préprompt, commande, confirmation d’action ou règle du chatbot. Le contexte de la prochaine question est reconstruit et revalidé côté serveur depuis le journal de la conversation.

## Module d’interface

`web/js/pages/relais-conversations.js` exporte :

| Export | Rôle |
| --- | --- |
| `relaisConversations({ api, signal, getScope, onOpen, onNew, onDelete, onRename })` | Panneau de liste, recherche, ouverture et gestion. |
| `conversationPage(value)` | Validation et sélection des seules données nécessaires à l’affichage. |
| `mergeConversationPages(previous, next)` | Fusion des pages et des fragments contigus d’un même message. |
| `conversationSourceCard(source, { onOpen, label })` | Carte d’un passage historique cité, datée et ouvrable. |

Le panneau renvoie `{ node, refresh, open, readMore, clearSearch, setSelected, dispose }`. `getScope()` fournit uniquement `{ installation, source: 'live' | 'cache' }`. En mode cache, une installation vide désigne le poste local avant configuration de GLPI ; le mode live exige une installation. `onOpen` reçoit les messages déjà chargés et fusionnés avec `id`, `title`, `restorable`, `after`, `hasMore`, `scope`, `selectedMessageId` et `displayOnly: true`. Le champ `displayOnly` décrit le contrat de l’interface ; la sécurité repose sur la reconstruction du contexte serveur, et non sur ce champ du navigateur.

La lecture commence par les messages les plus anciens. Le bouton de suite charge les pages suivantes sans remplacer les messages déjà affichés. Un message long peut être réparti sur plusieurs pages. Les offsets sont des points de code Unicode, conformément à Python : la fusion utilise `Array.from(content).length`. Seuls des fragments contigus portant la même référence de version et la même empreinte sont joints. Une incohérence masque le fragment au lieu de fabriquer une citation.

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
| `glpi-conversation-read` | `conversation`, `limit: 40`, `after?` | `id`, `title`, `messages`, `after`, `hasMore`, `restorable` |
| `glpi-conversation-rename` | `conversation`, `title` | `id`, `title` |
| `glpi-conversation-delete` | `conversation`, `mode: 'all'` | `deleted`, ou `state: 'blocked'` et sa raison |

Un résultat de suppression bloqué conserve le dialogue et la conversation dans la liste. Le panneau ne déclenche `onDelete` qu’après `deleted: true`. Le serveur assure l’effacement et la vérification des événements et éléments dérivés ; l’interface ne prétend pas avoir supprimé des éléments protégés.

## Vérification

`tests/TicketResolutionChecks/relais-conversations-ui.cjs` exécute le module dans Chromium avec une API contrôlée. Les scénarios vérifient la liste, la recherche hybride, l’échappement du texte, le renommage confirmé, la suppression bloquée puis réussie, les pages et fragments Unicode, le masquage des sources retirées, l’exclusion des rôles et commandes historiques non affichables, les réponses tardives après changement de périmètre, l’arrêt de la page et la carte de citation historique.

Le test de ce module ne remplace pas les essais intégrés de reprise côté serveur ou de recherche OpenCode. Les tests KBZA valident séparément les droits, la recherche réelle, la revalidation et les dépendances d’effacement.
