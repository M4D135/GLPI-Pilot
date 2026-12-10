# Qualification du runtime privé KBZA sous Windows

Ce dossier contient un **probe de primitives Cygwin**, indépendant du code privé de KBZA. Il ne distribue pas ce code, ne le modifie pas et ne vaut pas qualification du pack Windows. Aucun téléchargement, service, changement de registre ou installation machine n’est effectué par le probe.

Le composant visé est `wad/components/kbza`, contenant le pont, le paquet source épinglé autorisé et un runtime Cygwin complet. La mémoire persistante demeure dans le dossier privé de données du compte, hors du dossier de programme remplaçable. Python, Git et leurs DLL doivent appartenir à la même distribution ; un Python ou Git natif Windows trouvé dans le `PATH` ne convient pas à ce contrat.

## Configuration du lanceur

Le `runtime.json` compris par le lanceur utilise ce schéma ; les noms d’exécutables ci-dessous sont des exemples à remplacer par les fichiers effectivement vérifiés :

```json
{
  "schema": "glpi-kbza-runtime/1",
  "pathStyle": "cygwin",
  "python": "cygwin/bin/python3.12.exe",
  "cygpath": "cygwin/bin/cygpath.exe"
}
```

L’inventaire et les hashes ne sont pas ajoutés silencieusement à ce contrat : le vérificateur de bundle possède son manifeste. Le probe lit un **inventaire de qualification séparé**, décrit plus bas. Le résultat du probe doit être associé aux hashes du manifeste, de `cygwin1.dll`, du Python, du Git et du probe lui-même. Une autre DLL, un autre compte, un autre système de fichiers ou un autre montage exige une nouvelle qualification.

## Montage persistant privé, sans installation machine

Extraire le runtime dans un dossier appartenant au compte qui exécutera GLPI Pilot. Depuis ce runtime, `/` doit être détenu par l’UID courant ou l’UID `0`, sans droit d’écriture pour groupe/autres. Ne pas modifier artificiellement les UID ou neutraliser les contrôles du journal pour faire passer la vérification.

Créer le dossier de données sous le compte courant, sur NTFS, puis un montage utilisateur nommé `/kbza-home`. Il évite que le parcours POSIX du journal traverse les ancêtres Windows de `/cygdrive/c/Users`. Le dossier de données doit rester détenu par l’UID courant avec le mode `0700`. Les fichiers privés créés par le journal doivent avoir le mode `0600` et un seul lien physique.

Dans le runtime privé, créer `etc/fstab.d/<nom renvoyé par id -un>` avec une entrée adaptée au véritable dossier de données :

```text
C:/Users/COMPTE/AppData/Local/GLPI-Pilot/kbza-private /kbza-home ntfs binary,acl,user 0 0
```

Utiliser des `/` côté Windows et écrire `\040` pour les espaces dans ce fichier. Le nom du compte n’est pas à deviner : il doit venir du `id -un` de ce runtime. Démarrer ensuite un nouveau processus Cygwin. La conversion du chemin de données par **son** `cygpath -a -u` doit produire `/kbza-home`, puis le test `openat` du probe doit réussir. Ne pas remplacer le montage de `/`, ni monter les données avec `noacl` : cette option ne donne pas les protections POSIX que le journal exige. Ne pas pointer les données vers un partage réseau ou un volume sans sémantique NTFS qualifiée.

Ces possibilités de montage utilisateur et le rôle de `fstab.d` sont documentés dans le [guide des chemins Cygwin](https://cygwin.com/cygwin-ug-net/using.html). Les ACL réelles et les limites de `noacl` sont expliquées dans le [guide des permissions](https://cygwin.com/cygwin-ug-net/ntsec.html). Le placement physique de `etc` à côté du répertoire contenant la DLL est décrit dans les [fichiers particuliers](https://cygwin.com/cygwin-ug-net/using-specialnames.html).

Le probe vérifie les propriétaires et modes visibles par Cygwin ; **un essai Windows avec un second compte** doit encore prouver le refus de lecture/écriture des données par les ACL. Il ne suffit pas d’afficher `0700`.

## Inventaire de qualification et lancement

L’inventaire JSON fourni par le constructeur du bundle contient au moins les trois rôles ci-dessous et les hashes de tous les fichiers distribués nécessaires au fonctionnement. `path` est relatif à la racine Cygwin. Chaque SHA256 doit être réel, en minuscules ; les valeurs d’exemple sont volontairement refusées.

```json
{
  "schema": 1,
  "files": [
    { "role": "python", "path": "bin/python3.12.exe", "sha256": "REMPLACER_PAR_LE_SHA256_VERIFIE" },
    { "role": "cygwin", "path": "bin/cygwin1.dll", "sha256": "REMPLACER_PAR_LE_SHA256_VERIFIE" },
    { "role": "git", "path": "bin/git.exe", "sha256": "REMPLACER_PAR_LE_SHA256_VERIFIE" }
  ]
}
```

Lancer avec le Python épinglé, dans le runtime qui vient d’être monté. Les chemins de script et d’inventaire sont convertis avec le `cygpath` du même bundle ; ils ne sont pas construits par substitution de chaînes Windows.

```bash
/usr/bin/python3.12 -I -B /chemin/du/probe_runtime.py \
  --manifest /chemin/de/qualification-manifest.json \
  --manifest-sha256 SHA256_APPROUVE_DU_MANIFESTE \
  --runtime-root / \
  --data-root /kbza-home \
  --require-budget-primitives
```

`--manifest-sha256` doit provenir de l’inventaire approuvé, fourni hors de ce fichier. Le probe compare chaque fichier, vérifie que son propre Python est bien le Python épinglé, puis utilise exclusivement le Git épinglé. Il ne fabrique pas un nouveau manifeste à partir des fichiers présents pour les déclarer automatiquement fiables.

Le JSON est écrit sur stdout. Aucun contenu de mémoire ni identifiant de compte n’est inclus. Les chemins d’échec et stderr des sous-processus sont masqués. Les essais de stockage créent un dossier temporaire sous `/kbza-home`, puis le retirent. Le code de sortie est `0` lorsque les primitives demandées sont confirmées, `2` pour un refus préalable et `3` lorsqu’un essai requis échoue. Sans `--require-budget-primitives`, le succès des primitives ordinaires peut donner `0` avec `budgetPrimitives:false` ; lire les capacités du JSON avant toute activation.

## Ce que les essais établissent

| Contrôle | Critère observé |
| --- | --- |
| Provenance runtime | Hash du manifeste, hash de chaque fichier déclaré, identité du Python réellement exécuté |
| Répertoire privé | Parcours par des descripteurs avec `O_DIRECTORY` et `O_NOFOLLOW`, propriétaires et permissions des ancêtres, `0700` sur la racine de données |
| Fichier privé | `0600`, UID courant, un seul lien physique, création exclusive |
| Verrouillage | Un autre processus ne peut pas prendre le verrou `flock` détenu |
| SQLite | WAL, FTS5, passage original retrouvé après fermeture/réouverture |
| Git | Création et commit vide dans un dépôt jetable, configuration globale et hooks désactivés |
| Canal worker | `socketpair` transmis au sous-processus par `pass_fds`, aller-retour confirmé |
| Délai worker | `SIGALRM` met effectivement fin au sous-processus dans le délai |
| Limite de mémoire engagée | Allocation par blocs touchés refusée dans la marge demandée, limites initiales restaurées |
| Limite de réservation virtuelle | Une réservation sans pages touchées au-delà de la marge est refusée par manque de mémoire |
| Héritage | Les limites soft et hard observées sont identiques après `fork`, puis `exec` du même Python |

Les essais de limites s’exécutent dans des processus jetables, jamais dans le programme principal. Un superviseur impose douze secondes à chaque essai et arrête son groupe de processus en cas de dépassement. La croissance par allocations touchées reste plafonnée par le probe à quelques dizaines de Mio même si le limiteur ne fonctionne pas. Une base virtuelle supérieure à 512 Mio est refusée par ce probe conservateur plutôt que de provoquer une expérience volumineuse.

## Pourquoi `boundedKbzaSearch` reste faux

Le noyau KBZA épinglé ne traite actuellement que Linux et macOS dans sa mesure `_vsize`. Cygwin expose bien [`/proc/self/statm`](https://cygwin.com/cygwin-ug-net/proc.html), mais ajouter son nom de plateforme ne suffit pas à démontrer le contrat du worker.

Le budget KBZA déclare une borne de **croissance de l’espace virtuel**. Une limite Windows Job Object peut concerner la mémoire engagée ; la réservation virtuelle et la mémoire engagée sont deux mesures différentes. Le probe distingue donc `committedAllocation` de `virtualReservation`. Il reproduit la limite soft `base virtuelle + marge`, conserve la limite hard et vérifie la restauration, comme le worker. Il refuse de remplacer cette preuve par une simple mesure du pic mémoire ou un timeout.

Le [journal des versions Cygwin](https://cygwin.com/cygwin-ug-net/ov-new.html) mentionne l’implémentation de `RLIMIT_AS` à partir de la branche 3.4. Un [diagnostic de la mainteneuse en janvier 2026](https://cygwin.com/pipermail/cygwin/2026-January/259306.html) décrit un défaut d’héritage des limites ; le [commit du 11 mars 2026](https://cygwin.com/pipermail/cygwin-cvs/2026q1/017140.html) les réorganise avec des Job Objects distincts. Il faut donc tester la DLL réellement distribuée ; la présence d’une constante Python ou une documentation ancienne ne constitue pas un résultat.

Le probe produit toujours `boundedKbzaSearch:false`. Pour admettre cette capacité, il reste à décider une adaptation upstream conforme au contrat, conserver sa provenance et son hash, puis exécuter le vrai protocole du journal avec budgets temps/mémoire/travail, refus d’identité, réponse trop volumineuse, annulation et reprise. Aucun patch du noyau privé n’est appliqué par cet outil. Les parcours capture/rappel qui n’utilisent pas `search_budget` doivent être qualifiés séparément et annoncés avec leur propre capacité.

## Qualifications encore nécessaires avant livraison

Le JSON liste explicitement ce qu’il ne certifie pas : fonctionnement réel du journal KBZA, capture puis rappel après redémarrage, oubli définitif sans résurrection par l’index vectoriel, refus d’accès par un autre compte Windows, et fermeture complète des dépendances du paquet. L’inventaire des DLL, de la bibliothèque standard, des modules SQLite, des exécutables auxiliaires Git et de leurs licences/sources correspondantes appartient au constructeur du bundle. Les conditions de redistribution de Cygwin sont publiées sur sa [page de licence](https://cygwin.com/licensing.html) ; l’autorisation du paquet privé KBZA est une condition distincte.

## Exécution complète sur un runner Windows privé

`Invoke-Qualification.ps1` relie ces preuves aux vrais tests du pont, du runtime C# et de BGE. Il s’exécute avec **PowerShell 7.4 ou ultérieur, 64 bits, sur un runner Windows administrateur jetable**. Le SDK .NET 10 et tous les paquets d’entrée doivent déjà être disponibles. Aucun modèle de chat n’est lancé et le script ne télécharge aucun composant.

```powershell
pwsh -NoProfile -File tools/kbza/windows/Invoke-Qualification.ps1 `
  -ComponentRoot C:\qualification\kbza `
  -SourceRoot C:\qualification\kbza\upstream `
  -InferenceRoot C:\qualification\application\wad\relais `
  -OutputDirectory C:\qualification\resultat-nouveau
```

`ComponentRoot` est le composant canonique vérifié : pont, 135 fichiers upstream, notice, reçu, manifeste et sous-dossier `cygwin`. `SourceRoot` peut désigner son sous-dossier `upstream`, dont la notice se trouve dans le parent, ou le checkout source épinglé contenant `product/NOTICE`. `InferenceRoot` est le dossier `wad/relais` des binaires Windows d’inférence ; le BGE épinglé doit être présent dans `wad/knowledge/embeddings/bge-m3-q4_k_m.gguf`. Le dossier de sortie doit être **nouveau**, hors des entrées. Des anciens résultats PASS ne sont jamais repris.

Le manifeste runtime admis pour cette construction porte le SHA256 `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33`. Le script lance d’abord `RuntimeSessionChecks --kbza-windows-prepare` pour utiliser exactement la copie privée, le montage et les ACL préparés par l’application. Il utilise les chemins Python/cygpath de ce reçu, convertit les chemins avec ce même `cygpath`, et place les fichiers temporaires POSIX dans `/kbza-home/tmp`, protégé en `0700`. Les processus Cygwin ne reçoivent que le `bin` du runtime et le `System32` Windows dans leur `PATH`.

| Preuve | Exécution et admission |
| --- | --- |
| Primitives POSIX | `probe_runtime.py` avec le Python épinglé ; `runtimePrimitives` doit être vrai. Le résultat des limites virtuelles reste distinct. |
| Dépendances | `check_dependencies.py` vérifie les paquets, sources correspondantes et imports PE dans les emplacements admis. |
| Journal, corrections, oubli | `test_bridge.py` sous Cygwin ; chaque test attendu doit avoir réellement produit `ok`, sans test sauté. |
| Intégration de l’application | `RuntimeSessionChecks --kbza-only` sous Windows, avec `GLPI_KBZA_PACK` ; les quatre cas KBZA doivent passer. |
| BGE et annulation | `KbzaWindowsChecks` génère de vrais vecteurs BGE, rouvre le journal, rappelle les sources, annule un appel et vérifie la reprise ainsi que l’arrêt des enfants Python. |
| ACL entre comptes | Un compte Windows standard temporaire lit et écrit un témoin autorisé, puis doit être refusé pour la liste, la lecture et l’écriture des données privées, la lecture du vrai journal et celle du runtime privé. |
| Composant exact | Le vérificateur `tools/kbza/stage.py` relit l’inventaire complet et le rapport agrégé avant l’admission finale. |

Le compte de l’essai ACL est créé avec un mot de passe aléatoire transmis directement comme `SecureString`, sans mot de passe dans une ligne de commande ou un journal. Il n’est membre d’aucun groupe administrateur. Le script tente systématiquement de le retirer, ainsi que son dossier témoin, et exige cette suppression avant de valider le contrôle. Cette étape utilise les interfaces Microsoft documentées pour [créer un compte local](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.localaccounts/new-localuser?view=powershell-5.1) et [démarrer un processus avec une identité et un mot de passe sécurisé](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.password?view=net-10.0). Elle ne modifie pas les ACL du dossier privé pour obtenir un succès.

Le rapport final se trouve dans `OutputDirectory/qualification.json`. Les preuves brutes figurent dans `probe.json`, `dependencies.json`, `bge.json`, `acl.json` et les fichiers `*.stdout.log`/`*.stderr.log`. Chaque commande exécutée a un code de sortie, une durée, une limite et les SHA256 de ses journaux. Le script arrête l’arbre de processus après un dépassement de délai. Prévoir un délai global de **35 minutes** sur le runner pour les copies privées, les compilations et les contrôles ; le temps dépend du disque et du processeur.

En cas d’échec, le code de sortie est `1`, `windowsQualified` reste faux et le rapport agrégé ne peut pas être admis par `stage.py`. Les preuves partielles restent consultables. `boundedKbzaSearch` reste faux même après réussite complète : ce protocole qualifie le parcours capture/rappel utilisé, pas le worker upstream à budget virtuel encore indisponible sous Cygwin. La réussite ne change pas non plus la notice de redistribution privée du noyau.
