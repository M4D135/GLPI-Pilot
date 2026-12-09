# Runtime Cygwin privé de KBZA

## État de la préparation

Le runtime a été assemblé à partir des paquets officiels, avec leurs dépendances et leurs sources correspondantes. Son inventaire est figé et reproductible. **Cette préparation statique ne constitue pas une qualification Windows.** Les vérifications de stockage privé, verrouillage, SQLite, journal, recherche, annulation, reprise et ACL entre deux comptes doivent encore s’exécuter dans le pack livré.

| Élément | Valeur figée |
| --- | --- |
| Architecture | Windows x86-64, environnement Cygwin |
| Cygwin | 3.6.12-1 |
| Python | 3.12.12-1 |
| Git | 2.51.0-1 |
| Fermeture de dépendances | 88 paquets binaires |
| Sources correspondantes | 70 archives distinctes, incluses dans le runtime |
| Archives vérifiées | 158, soit 483 376 717 octets compressés |
| Fichiers du runtime | 7 243 fichiers ordinaires |
| Taille déployée du runtime | 1 326 195 114 octets, sources comprises |
| SHA256 du manifeste approuvé | `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33` |

KBZA utilise ici la bibliothèque standard de Python : SQLite avec FTS5, JSON, primitives POSIX et verrouillage. BGE reste exécuté par le moteur de GLPI Pilot ; le pont transmet les vecteurs à KBZA. Aucun NumPy, ONNX, PyTorch ou poids de modèle de chat n’est ajouté à ce runtime.

## Provenance

L’index officiel [`setup.xz`](https://sourceware.org/pub/cygwin/x86_64/setup.xz) du 8 décembre 2026 a été vérifié avec sa signature détachée et la [clé publique Cygwin](https://cygwin.com/key/pubring.asc). L’empreinte du signataire est `56405CF6FCC81574682A5D561A698DE9E2E56300`, publiée dans les [instructions officielles de vérification](https://cygwin.com/install.html).

| Élément vérifié | SHA256 |
| --- | --- |
| Index signé, 3 655 432 octets | `47c43f237da26aadde9c7e692f903ff8480320d9669f78da10075ea5921bd904` |
| Signature détachée | `7417122413bb9a9751e4e3cc485fe7905c641d045361a42a058900455fcb0978` |
| Clé publique téléchargée | `9b7a0601b17571453e2e5fb2d8854412fefc8b7f0323ae4b4316242a23f415e1` |

Chaque archive a d’abord été comparée à sa longueur et son SHA512 provenant de cet index signé. Son SHA256 a ensuite été ajouté au lock. Le constructeur exige **les deux empreintes** avant toute extraction ; il ne remplace jamais une empreinte attendue par celle d’un fichier reçu. Les miroirs HTTPS utilisés figurent dans la [liste officielle](https://cygwin.com/mirrors.html). Une réponse HTML reçue à la place d’une archive a été refusée ; les six archives gettext concernées ont été obtenues et vérifiées sur un autre miroir officiel.

Le lock [`build-tools/kbza-cygwin.lock.json`](../build-tools/kbza-cygwin.lock.json) conserve toutes les versions, relations de dépendance, résolutions de paquets virtuels, tailles, SHA256 et SHA512. Il contient aussi `runtimeManifestSha256`, établi lors de l’assemblage contrôlé. La présence de ce champ est obligatoire ; le constructeur refuse un résultat différent.

## Construction sur Windows

Le constructeur utilise le Python du poste de construction. `zstandard` sert uniquement à lire les archives officielles `.tar.zst` ; il n’est pas ajouté au Python de KBZA.

```powershell
python -m pip install zstandard==0.25.0
python build-tools/kbza_cygwin.py `
  --output C:\qualification\runtime-kbza `
  --cache C:\qualification\cache-cygwin `
  --download
```

Le dossier de sortie doit être nouveau. Sans `--download`, toutes les archives doivent déjà se trouver dans le cache avec leur chemin relatif officiel. Le constructeur contrôle les archives présentes avant de les utiliser. Il publie le dossier final seulement après comparaison du manifeste produit avec l’empreinte approuvée dans le lock.

Le téléchargement et la vérification des archives indépendantes utilisent au plus **quatre workers**. `--download-workers 1` permet de réduire ce parallélisme ; les valeurs supérieures à quatre sont refusées. Chaque archive correctement vérifiée produit une ligne JSON de progression sur stderr (`glpi-cygwin-archive-progress/1`, chemin, compteur et taille). stdout conserve le rapport JSON final. L’extraction ordonnée commence uniquement lorsque toutes les archives ont réussi les deux contrôles d’empreinte ; le parallélisme ne change ni le lock ni le manifeste attendu.

La sortie contient `cygwin/`, `qualification-manifest.json` et :

```json
{
  "schema": "glpi-kbza-runtime/1",
  "pathStyle": "cygwin",
  "python": "cygwin/bin/python3.12.exe",
  "cygpath": "cygwin/bin/cygpath.exe",
  "inventorySha256": "438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33"
}
```

L’inventaire donne un rôle unique à Python, `cygwin1.dll`, Git, `cygpath`, `id`, `chmod`, une licence et la notice des sources. Tous les autres fichiers distribués restent également inventoriés. L’empreinte attendue est distincte du manifeste qu’elle authentifie ; elle n’est pas recalculée pour approuver automatiquement le résultat d’un runner.

## Extraction et fichiers conservés

Les montages implicites Cygwin `usr/bin` et `usr/lib` sont matérialisés dans `bin` et `lib`. Les 227 liens symboliques ou physiques des paquets sont résolus uniquement vers les octets vérifiés d’un fichier du runtime. Aucun lien n’est conservé dans le résultat. Une cible externe, absente ou cyclique arrête la construction.

Trois cas particuliers sont enregistrés explicitement :

- Les deux documents grep `README` et `readme` sont conservés sous des noms distincts compatibles avec Windows.
- Le manuel bash du builtin `:` est conservé sous `colon-builtin.1.gz`.
- L’ancien modèle de configuration OpenSSL 1.1 est conservé dans `usr/share/glpi-runtime/original-defaults/libssl1.1/openssl.cnf`, à côté du modèle courant OpenSSL 3 resté à son chemin de paquet. Aucun de ces modèles n’est installé comme configuration active.

Ces changements conservent les octets d’origine. Les correspondances se trouvent dans `materialized-links.json` et `renamed-documentation.json`. Les collisions imprévues de casse, les fichiers divergents au même chemin et les chemins réservés ou sortant du runtime sont refusés.

Les sources exactes sont incluses sous `usr/share/glpi-runtime/sources/`. Les licences des paquets et la notice `SOURCES.txt` les accompagnent, conformément à la [documentation de redistribution Cygwin](https://cygwin.com/licensing.html). La licence du noyau privé KBZA demeure une question distincte traitée par son vérificateur de composant.

Aucun script d’installation de paquet n’est exécuté. Aucune configuration de service, de compte, de registre ou de confiance TLS machine n’est créée. Le Git attendu par KBZA sert à son espace local ; les opérations réseau/TLS Git ne sont pas qualifiées par cette préparation. Les dossiers de données et le montage privé `/kbza-home` sont créés ensuite par le bootstrap du compte, hors de l’inventaire statique.

## Vérifications et qualification restante

Les douze scénarios de `tests/test_kbza_cygwin.py` couvrent les sorties d’archive, les cibles externes et cycles, les copies de liens internes, les répertoires implicites, les collisions de casse, les modèles de configuration conservés séparément, la double vérification des archives, le parallélisme borné et sa progression après vérification, la fermeture de dépendances et le refus de publier un manifeste différent de celui approuvé. La liste finale a été relue et chaque fichier comparé à son SHA256 ; aucun fichier inattendu, lien, base de données ou poids de chat n’a été admis.

L’examen des imports statiques de 441 contenus PE distincts retrouve les 61 DLL Cygwin requises dans le bundle. Aucun import Cygwin manquant n’a été relevé ; les autres imports correspondent aux DLL Windows listées dans le [rapport statique conservé](benchmarks/2026-12-09-cygwin-static.json). Ce contrôle ne couvre pas les chargements dynamiques ni l’exécution des primitives.

Le [probe Windows](../tools/kbza/windows/README.md) reçoit cette empreinte depuis le code et le workflow de qualification, puis utilise exclusivement les exécutables épinglés. Un rapport de primitives ne suffit pas à qualifier le vrai journal KBZA. `windowsQualified` et `boundedKbzaSearch` restent faux dans la préparation statique ; seul le rapport de qualification séparé peut établir les capacités effectivement observées, sans modifier les octets de ce runtime.
