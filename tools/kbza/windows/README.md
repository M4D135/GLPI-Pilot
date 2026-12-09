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
