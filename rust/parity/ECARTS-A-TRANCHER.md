# Écarts de conception et décisions

David a validé toutes les recommandations ci-dessous le 31/12/2026. Les questions
de fait (D2, D10, D11, D16) et l'autorisation D17 restent ouvertes.

Première application : 20 opérations dont le seul reste était un écart accepté
sont passées à « portée » (D1 : 5, D2 : 5, D3 : 4, D8 : 1, D14 : 3, D15 : 2).
La matrice est à 320 portées et 217 partielles. Le tableau et les totaux par
famille plus bas décrivent l'état d'avant, à 237 partielles.

État au 31/12/2026, commit `ce4cc87` : 300 opérations portées, 237 partielles sur 537.

Ce classement vient du texte « périmètre identifié » de `operations.tsv`, pas d'une
relecture du code de chaque opération. Les nombres par décision sont approximatifs ;
les totaux par famille sont exacts.

Pour chaque décision, deux réponses possibles :

- **Aligner** : le client Rust fait comme la 6.4. C'est du travail à faire.
- **Accepter** : l'écart est voulu. L'opération est déclarée portée dès qu'une
  comparaison avec la 6.4 couvre ce qui reste commun.

## Vue d'ensemble

| Famille | Partielles | Décisions |
|---|---|---|
| Assistant et IA locale | 84 | D1 à D4 |
| Collecte GLPI | 37 | D5 à D7 |
| Partage et équipe | 45 | D8 à D11 |
| Mises à jour et déploiement | 26 | D12 à D14 |
| Tableau de bord, terrain, historique | 33 | D15, D16 |
| Poste Windows | 12 | D17 |

## Assistant et IA locale (84)

`relais.*` 53, `assistant.*` 6, `study.*` 6, `trial.*` 4, `library.relais.*` 4,
`library.index.*` 7, `library.history.*` 4.

**D1 — Moteurs résidents et OpenCode** (environ 15)
La 6.4 garde des services d'IA en mémoire, précharge OpenCode et lui confie la
navigation, les suggestions de fichiers et la passerelle KBZA. Le client Rust
lance le modèle CPU à la demande et n'exécute ni OpenCode ni la passerelle Python.
Concerne `relais.warm`, `relais.agent.resume`, `relais.agent.unload`,
`relais.harness.enable`, `relais.files.assist`, `relais.pilot.navigate`,
`relais.documents.query`, `relais.kbza.*`, `relais.journal.*`.
Recommandation : **accepter**. Pas de service résident, c'est aussi ta règle sur
les daemons.

**D2 — Calcul sur carte graphique** (6)
Le client Rust installe et détecte CUDA mais génère toujours sur le processeur.
Concerne `relais.cuda.*` et `relais.graphics.*`.
Recommandation : **accepter** tant qu'aucune machine d'essai n'a de carte NVIDIA.
À confirmer : en existe-t-il une ?

**D3 — Profil demandeur** (environ 9)
La mémoire et la connexion de l'assistant restent fermées au demandeur tant que
son identité GLPI n'est pas attestée dans la fenêtre.
Concerne `relais.memory.*` et `relais.agent.connect`.
Recommandation : **accepter**, c'est une protection.

**D4 — Deux moteurs pour une même opération** (environ 25, toutes familles)
Dans la fenêtre d'origine, ces opérations tournent sur une simulation ; le vrai
moteur existe ailleurs dans le client Rust, dans les outils.
Concerne `assistant.*`, `study.*`, `trial.*`, `relais.ticket.create.*`,
`library.relais.action.prepare`, `objects.*`, `reports.*`.
Recommandation : **aligner**, en branchant la fenêtre d'origine sur le vrai
moteur. C'est le plus gros gisement de promotions sans choix délicat.

Décision du 1er janvier 2027 pour D4. L’assistant est une application autonome. GLPI conserve le contrôle de son contexte, de ses droits et de ses opérations. Une même commande Rust doit être invocable depuis l’interface, la CLI et une API typée. Le registre historique reste une référence de comparaison. Le retrait des composants embarqués et la parité des commandes restent à vérifier séparément. Voir [l’état des premières lectures](CONSOLE.md).

Reste sans décision à prendre, seulement du travail : PDF et OCR des documents,
traces du journal, reprise des téléchargements, banc d'essai des 144 exercices.

## Collecte GLPI (37)

`collect.*` 11, `library.collection.*` 7, `library.capture`, `objects.*` 6,
`sources.*` 3, `automation.*` 4, `cache.*` 2, `session.get`, `operations.list`,
`host.editor`.

**D5 — Collecteur authentifié dans la fenêtre d'origine** (environ 22)
La fenêtre d'origine n'attache pas le collecteur connecté : aucune collecte GLPI
réelle au démarrage, pas d'onglets multiples, pas de formulaires d'export ni de
pagination sans CSV.
Concerne `collect.*`, `cache.*`, `session.get`, `library.collection.*`,
`library.capture`, et par ricochet `library.index.*` et `library.history.*`.
Recommandation : **aligner**. C'est le premier verrou : une quarantaine
d'opérations en dépendent directement ou non.
État — lot 72 : `collect.startup` raccordé, non exercé sur un GLPI réel.

**D6 — Exécution en arrière-plan** (environ 6)
La 6.4 répète les collectes et les recettes par des services. Le client Rust ne
les répète qu'au premier plan, fenêtre ouverte.
Concerne `automation.*`, `host.editor`, `operations.list`.
Recommandation : **accepter**.

**D7 — Contenu d'un profil de source** (environ 5)
En 6.4, un profil transporte l'interprétation des colonnes, les requêtes, le
dossier d'export et 25 clés d'acquisition. Le client Rust garde adresse, mode,
navigateur et 7 limites ; l'interprétation est rangée par site.
Concerne `sources.*`, `settings.*`, `mapping.save`.
Recommandation : **accepter** le rangement par site, mais **aligner** les
sélecteurs d'acquisition, nécessaires sur les GLPI personnalisés.

## Partage et équipe (45)

`workspace.*` 14, `sharing.*` 6, `field.*` 7, `library.*` 10 (échange,
conflits, amorçage), `backup.*` 5, `admin.*` 3.

**D8 — Échange automatique** (2)
Le client Rust n'échange seul qu'après un accord donné dans la session et
s'arrête après une erreur. La 6.4 le fait dès que le réglage est actif et
réessaie seule. Elle publie aussi les réglages métier au premier échange.
Concerne `library.tick`, `library.sync`.
Recommandation : **accepter**. Aucun envoi sans accord.

**D9 — Espace d'équipe simulé dans la fenêtre d'origine** (environ 16)
Les publications, les reprises et l'arbitrage des conflits métier tournent sur
un espace de démonstration.
Concerne `workspace.publish*`, `workspace.operation.*`,
`workspace.configuration.preview`, `sharing.*`.
Recommandation : **aligner**, même logique que D4.

**D10 — Terrain partagé** (7)
Catalogue et besoins de terrain restent privés au poste : pas de registre
partagé, pas d'envoi à l'équipe, pas de conflits distants.
Concerne `field.*`.
Recommandation : à toi de dire. Aligner est un chantier complet. Accepter
revient à dire que le terrain est personnel dans le client Rust.

**D11 — Reprise des données 6.4** (environ 12)
Les sauvegardes sont au format Rust et les archives 6.4 ne s'importent pas. Même
question pour les anciens dictionnaires, relevés, registres de mémoire et
dispositions de tableau.
Concerne `backup.*`, `admin.local.*`, `terrain.review.*`,
`terrain.reference.*`, `dashboard.layout.*`, `history.*`.
Recommandation : dépend d'une question de fait. Y a-t-il des postes en 6.4 dont
les données doivent survivre au passage ? Si oui, aligner. Sinon, accepter.

## Mises à jour et déploiement (26)

`update.*` 8, `deployment.*` 8, `configuration.*` 3, `components.*` 2,
`settings.*` 2, `mapping.save`, `app.bootstrap`, `app.ready`.

**D12 — Installation des mises à jour** (8)
Le client Rust contrôle les paquets mais n'installe rien et ne restaure rien.
Concerne `update.*`.
Recommandation : **aligner**, mais en dernier. Il faut d'abord un certificat de
signature pour la vérification Authenticode.

**D13 — Portée d'un déploiement** (environ 14)
Seule la présentation est appliquée ; les autres réglages ne sont pas importés
et rien n'est appliqué au premier lancement.
Concerne `deployment.*`, `configuration.*`, `components.*`, `app.bootstrap`.
Recommandation : **aligner** l'import des autres réglages, toujours avec
confirmation ; **accepter** l'absence d'application silencieuse au premier
lancement.

**D14 — Droits du technicien** (3)
Le client Rust réserve à l'administrateur des opérations que la 6.4 ouvre au
technicien.
Concerne `update.shared.*`, `update.state`.
Recommandation : **accepter**.

## Tableau de bord, terrain, historique (33)

`dashboard.*` 11, `terrain.*` 12, `history.*` 5, `reports.*` 2, `records.*` 2,
`library.loadRecords`.

Une vingtaine d'opérations n'attendent aucune décision : familles de widgets,
tableaux croisés, tri par site, métadonnées des classeurs. C'est du portage
ordinaire.

**D15 — Expressions régulières .NET** (2)
Les règles de terrain n'acceptent que la syntaxe commune à Rust.
Concerne `terrain.reference.simulate`, `terrain.reference.upsert`.
Recommandation : **accepter**, avec un refus clair à la saisie.

**D16 — Trajets routiers et météo** (4)

**Vérification du 1er janvier 2027.** La [source des requêtes 6.4](SERVICES.md#origine-des-données-de-tournée-en-64) est identifiée. Les adresses OSRM et Open-Meteo dépendent des réglages. La comparaison emploie des réponses fictives. Les deux opérations de consultation restent distinctes du calcul du planning et des essais chez un fournisseur réel.

État de la question au 31 décembre 2026
Les tournées sont calculées sans données routières ni météo actualisée.
Concerne `terrain.tours.*`.
Recommandation : à préciser avant de trancher. Je n'ai pas vérifié d'où la 6.4
tire ces données.

## Poste Windows (12)

`workplace.*` 6, `calendar.reminders.check`, `profile.configure`,
`host.assist`, `app.demo`, `app.diagnostic`, `library.open`.

**D17 — Essais réels** (environ 10)
Ces opérations sont écrites mais jamais exercées en vrai : notification Windows,
écriture du registre, ouverture des paramètres, lecture et écriture sur un GLPI
réel avec sélecteurs personnalisés.
Ce n'est pas un choix de conception mais une autorisation : puis-je faire ces
essais sur le HP, et sur quel GLPI ?

## Ce que ça donne

Si tu suis toutes les recommandations :

- environ 45 opérations sont à comparer puis à déclarer portées sans nouveau
  code de fond (D1, D2, D3, D6, D8, D14, D15) ;
- trois chantiers portent l'essentiel du reste : D5 (collecteur connecté),
  D4 et D9 (fenêtre d'origine sur les vrais moteurs) ;
- quatre points attendent une réponse de fait : D2, D10, D11, D16, et
  l'autorisation D17.
