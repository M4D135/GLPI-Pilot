# Qualifier KBZA sous Windows

`qualify.py` lance les essais du pont et de la couche Windows avec le Python livré dans le composant, sur des conversations inventées, dans un dossier neuf fermé aux autres comptes. Il n’ouvre aucune mémoire existante.

```text
python tools/kbza/prepare.py --source SOURCES --destination COMPOSANT --private-terms LISTE
python build-tools/python_embarque.py --component COMPOSANT
python tools/kbza/deliver.py --component COMPOSANT --archive composant-kbza-VERSION.zip
```

L’archive va dans une publication GitHub en brouillon nommée `kbza-VERSION`, que seuls les responsables du dépôt voient. Le workflow « Qualifier le moteur de mémoire KBZA sous Windows » la reprend et lance ces essais ; ils se lancent aussi à la main sur un poste Windows :

```text
dotnet run --project tests/KbzaWindowsChecks -- COMPOSANT DONNEES MOTEUR application.json
python tools/kbza/windows/qualify.py --component COMPOSANT --report rapport.json --application application.json
```

Le rapport revient ensuite à l’outil de livraison :

```text
python tools/kbza/deliver.py --component COMPOSANT --archive composant-kbza-VERSION.zip --qualification rapport.json
```

Il écrit `tools/kbza/delivery.json`, à garder dans le dépôt : l’empreinte de l’archive et celle de chacun de ses fichiers. La préparation d’un pack s’arrête sans ce reçu, et refuse toute autre archive. Un essai échoue si le composant change après sa qualification.

- `SOURCES` : l’arborescence du commit inscrit dans `tools/kbza/upstream.json`. Elle est privée et ne va jamais dans ce dépôt.
- `LISTE` : les noms propres et internes à refuser, une ligne `catégorie<TAB>terme`. Elle reste privée elle aussi ; la construction s’arrête sans elle.
- `MOTEUR` : le dossier `wad/relais` d’un pack, avec les poids BGE à côté dans `wad/knowledge`.
- `VERSION` : `kbzaVersion` dans `tools/kbza/upstream.json`.

## Ce que chaque ligne du rapport prouve

| Ligne | Essai |
| --- | --- |
| `captureRecallAfterRestart`, `conversationScopes`, `correctionAndConsolidation`, `forgetNoResurrection` | Le vrai noyau, le vrai pont, le Python livré. |
| `crossAccountAcl` | Le dossier et chaque fichier n’appartiennent qu’à ce compte Windows ; un droit donné à un autre, un refus ou un autre propriétaire arrête la lecture avec l’erreur du noyau. |
| `dependenciesClosed` | Python ne charge que son propre dossier et n’a aucun module réseau. |
| `interruptedWrite` | Processus tué pendant des écritures : aucun demi-échange, aucun échange confirmé perdu. |
| `concurrentProcesses` | Deux processus écrivent en même temps dans le même journal. |
| `vectorProjection`, `cancellation` | L’application, le vrai modèle BGE et l’arrêt d’une recherche en cours. |
| `legacyJournals` | Des fichiers portant les droits laissés par l’ancien moteur sont rendus privés et relus, sans qu’un octet de leur contenu change. |
