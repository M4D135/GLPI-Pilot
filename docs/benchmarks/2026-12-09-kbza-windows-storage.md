# KBZA Windows : diagnostic des permissions SQLite

## Résultat observé

Le [run privé 48236380386](https://github.com/M4D135/kbza/actions/runs/48236380386), sur le source GLPI `087ef26b8921b59f5d8467781f20486205bfc40a`, identifie la cause du refus du journal KBZA. Le SQLite livré choisit par défaut le VFS `win32`. Pendant une transaction, ce mode crée le journal de retour arrière avec le mode POSIX apparent `0700`. Le noyau KBZA attend exactement `0600` pour ce fichier et refuse l’écriture.

Les quatre observations synthétiques sont conservées dans [le reçu expurgé](2026-12-09-kbza-windows-storage.json). Les fichiers sont inspectés pendant la transaction, avant le retour arrière et leur suppression.

| Accès SQLite choisi | Masque de création | Base précréée | Journal pendant la transaction |
| --- | --- | --- | --- |
| Défaut observé : `win32` | `0022`, hérité | `0600` | **`0700`** |
| Défaut observé : `win32` | `0077` | `0600` | **`0700`** |
| `unix`, demandé dans l’URI | `0022` | `0600` | **`0600`** |
| `unix`, demandé dans l’URI | `0077` | `0600` | **`0600`** |

Dans les quatre cas, les deux fichiers sont réguliers, appartiennent à l’UID courant et ont un seul lien. Aucun `chmod` correctif n’est effectué. Le changement du masque seul ne corrige donc pas le défaut observé. Le VFS Unix fourni produit directement le mode attendu.

Le même diagnostic est relevé au moment du refus inchangé du vrai journal : **29 tests exécutés, 29 erreurs**, chacun avec une base `0600` et un journal `0700`. Le fichier principal a passé sa vérification ; c’est le fichier transactionnel qui ne respecte pas le contrat. Le mode `0700` ne démontre pas une lecture par un autre compte : il diffère du mode exact exigé pour un fichier privé non exécutable.

## Limites de cette preuve

Le runtime a passé les vérifications de ses 7 243 fichiers, les primitives de stockage, les verrous, SQLite WAL/FTS5, les canaux entre processus et le contrôle des dépendances. **La qualification KBZA complète de ce run reste en échec.** Les contrôles suivants de capture, consolidation, oubli, BGE réel et refus depuis un second compte ne sont pas attestés par ce résultat.

Le contrôle initial du probe validait le mode d’un fichier créé explicitement en `0600`, puis le fonctionnement de SQLite. Il ne vérifiait pas les permissions du journal transactionnel SQLite. Le diagnostic ajouté expose cette différence ; sa réussite ne remplace aucun contrôle du noyau.

Le reçu publié contient les modes, les compteurs, les empreintes et la provenance du run. Il ne contient ni source privée du noyau, ni chemin de compte, identifiant utilisateur, contenu de journal ou conversation réelle. Les journaux complets restent dans l’artefact privé.

## Adaptation intégrée, à qualifier sur Windows

Le pont sélectionne le VFS existant nommé `unix` au démarrage de chaque processus Cygwin, avant le chargement du noyau et toute connexion. L’[API officielle SQLite](https://www.sqlite.org/c3ref/vfs_find.html) prévoit de retrouver un VFS par son nom et de le réenregistrer comme défaut avec `sqlite3_vfs_register(vfs, 1)`. L’implémentation vérifie le retour et le défaut effectivement sélectionné dans la DLL épinglée utilisée par Python. Elle conserve cette bibliothèque pendant le processus et refuse les erreurs d’initialisation ou de sélection.

Ce choix couvre les connexions ordinaires du processus. Une [URI qui précise son VFS](https://www.sqlite.org/uri.html) reste prioritaire. Tous les processus accédant au journal doivent suivre la même initialisation ; SQLite décrit les risques d’[accès concurrents avec des mécanismes de verrouillage différents](https://www.sqlite.org/vfs.html). Le worker de recherche à budget strict reste indisponible sur ce runtime ; il ne doit pas être activé implicitement par cette adaptation.

Les 134 sources KBZA, les modes attendus, la vérification du propriétaire, les contrôles de liens et les verrous restent inchangés. La prochaine exécution doit démontrer le passage du vrai journal et de toutes les étapes suivantes avec la nouvelle empreinte du pont. Ce document n’anticipe pas leur verdict.

Les vérifications locales Linux passent : 32 tests du pont, 3 contrôles de préparation, 10 contrôles du probe et 4 scénarios d’intégration C#. Le lot ajoute une transaction réelle via l’API SQLite, l’entrée de production dans un nouvel interpréteur démarré avec un masque `0022`, et les refus d’initialisation/VFS/défaut invalides. Le composant utilisé par les contrôles C# a été reconstruit avec ce pont. Ces résultats ne qualifient pas le pack Windows.

## Première relance du pont adapté

Le [run privé 48237840633](https://github.com/M4D135/kbza/actions/runs/48237840633), sur le source `5e45724e6fe146002f41a332163d8b636f024dfa`, confirme la correction des permissions : **31 des 32 tests du pont passent sur Windows**, dont la transaction réelle, l’entrée de production après `exec`, la consolidation, l’oubli, les projections vectorielles du protocole et les sauvegardes. La recherche BGE réelle et les autres étapes de qualification restent en attente ; les vecteurs de la suite du pont sont une fixture explicite.

Un seul test échoue, dans la fenêtre autour d’un message historique corrigé. L’adaptateur ouvre déjà une transaction, puis demande une nouvelle connexion par `read_record`. Le refus observé est `journal_database_error` ; le code SQLite sous-jacent n’est pas exposé dans ce run. Le défaut de réentrée est établi par le chemin d’appel, sans attribuer un code SQL non mesuré.

L’adaptateur lit désormais l’ancre avec `_record` dans le snapshot déjà ouvert. Cette méthode conserve les vérifications du type, de l’identifiant, de la présence, du contenu, de la révision et de l’empreinte. Les contrôles de visibilité et de correction restent appliqués. Le test interdit toute réentrée de connexion pendant cette lecture, puis vérifie encore la correction et le retrait des droits. Les 32 tests du pont, les 3 de préparation et les 4 scénarios C# passent localement après ce changement. Une nouvelle exécution Windows reste requise.

## Relance de la lecture unique : journal et BGE réels réussis

Le [run privé 48239047757](https://github.com/M4D135/kbza/actions/runs/48239047757), sur le source `ded6b61d6f0055870764a8633305289e89d5f1ac`, passe les **32/32 tests du pont en 12,982 secondes**, les **4/4 scénarios d’intégration .NET** et le contrôle de **BGE réel**. Celui-ci réalise 2 appels pour 3 textes et vérifie la projection vectorielle. L’annulation revient en 10,6 ms pendant l’attente du callback d’embedding ; cette mesure ne représente pas une interruption en plein calcul natif. Le contrôle confirme son nettoyage. Aucun des répertoires de fixture possédés par les quatre scénarios ne subsiste.

La capture, le rappel après redémarrage, les scopes, les corrections, la consolidation, l’oubli sans résurrection et les dépendances sont validés dans ce run. **La qualification globale reste fausse** : le processus destiné au second compte Windows ne démarre pas, donc aucune assertion d’isolation de ce compte n’a été exécutée.

Le lanceur utilisait `-EncodedCommand`, qui dépasse 5 556 caractères avant même l’ajout du payload. Microsoft limite la ligne de commande de [CreateProcessWithLogonW à 1 024 caractères](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createprocesswithlogonw). Le harnais lance désormais un fichier local avec une commande courte, conserve le script et ses données en lecture pour le compte de test, et réserve un sous-dossier distinct au contrôle positif d’écriture. Les droits des données KBZA et du runtime ne sont pas modifiés. Les refus réels depuis ce second compte et le nettoyage final restent à obtenir avant l’assemblage qualifié.

## Empreintes du diagnostic

- Runtime : `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33`.
- Pont avant adaptation : `6ef0061386f6c08bfd0916ac10f978f2cf7a14800d7c9e95aafd176fb18e8c50`.
- Pont avec sélection POSIX : `7f9d98c2b05dbee8b5e2e99fbb0183351cdd45c7063dead6e4e25edec799d789`.
- Pont avec lecture dans le snapshot existant : `6257f333d17800d66aa7a8512250301409d42d0bf92682fd073caaf18db0b56c`.
- Probe : `595555f8b6b31f605b816c31ceedf545043f8c16d3f93e12be1916c96c382246`.
- Sortie originale du probe : `bb50895f36350766b6c1a59fadc521e841228aa5c406089ff382db06a3be880d`.
- Journal de la suite : `743ac8dfd95f65cdcf56fd8ca908f20e5046a397b8bbdf3333e24e5174bb5e8b`.
