# KBZA 5.8 : diagnostic de préparation dans le véritable EXE

## Échec reproduit sur le candidat d0cd8cd

Le [run privé 48264228411, tentative 1](https://github.com/M4D135/kbza/actions/runs/48264228411)
construit l’application `d0cd8cd2c99825f01df16f0be57ab0771a55eccf` depuis le workflow privé
`02b369ef3466e62c85bd5739e50b90bd6f22035c`. Les composants et les deux ZIP passent leurs
contrôles structurels. Le premier parcours natif PROD échoue ensuite ; PROD-LIGHT,
le reçu de livraison et la conservation des packs ne sont pas exécutés.

| Observation | Résultat |
| --- | --- |
| Qualification autonome du composant | Réussie : 37 tests Python, scénarios C#, BGE réel, correction/consolidation, oubli et ACL. |
| Préparation autonome | 92,606 secondes, compilation comprise, sous le répertoire de qualification. |
| Construction et vérification des deux ZIP | Réussies, en 14 min 53 s. |
| Profil du premier EXE | Technicien normal, hors démonstration et simulation. |
| Attente de préparation dans le vrai EXE | Échec après 182,495 secondes : le minuteur JavaScript de 180 secondes expire. |
| Budgets globaux du scénario | Ni celui des interactions ni celui du scénario KBZA ne sont épuisés. |
| Conservation et reprise de conversations dans cet EXE | Non exécutées : la préparation n’a pas été confirmée. |

L’artefact synthétique de preuves `16266341330` a été téléchargé et son SHA-256
recalculé : `146342c888a4ad31f32a00445697e432db3e20eb70d10bbe4fd2ff53c389df88`.
Les dix-huit empreintes des journaux stdout/stderr de qualification concordent avec
le rapport du composant. Aucun ZIP applicatif n’a été proposé comme qualifié.

Le texte d’erreur est produit par l’observateur JavaScript ; il ne démontre pas
à lui seul une expiration du préparateur C#. Les journaux ne relevaient ni la
phase interne de préparation ni les événements accumulés lorsque le scénario
échouait. Ils ne permettaient donc pas de départager une copie lente, un verrou,
une exception de fond ou une notification manquée.

## Diagnostic ajouté, sans relâcher les contrôles

`RelaisKbza.Preparation` expose un snapshot immuable de la phase, du temps écoulé,
du nombre de fichiers vérifiés, des octets copiés et du type d’erreur. Il ne
contient aucun chemin, identifiant Windows, texte d’exception ou contenu mémoire.
Le temps terminal est figé. Un deuxième appel ne réinitialise pas la préparation
déjà en cours.

L’appel `relais.kbza.status` avec `diagnostic:true` observe uniquement cet état,
celui de la tâche et celui de la notification. Il ne prépare rien, n’ouvre pas
le journal et ignore `retry`. Toute exception de préparation de fond devient
un état terminal explicite. Le harnais natif conserve une dernière lecture
diagnostique bornée et les événements avant de fermer une page en échec ; cette
lecture ne peut pas transformer un résultat tardif en réussite.

Les limites restent **180 secondes de préparation**, **20 secondes par opération**
et **300 secondes partagées pour la preuve native KBZA**. Les empreintes source et
destination, les protections NTFS et les refus de liens sont conservés.

Le script `tools/kbza/windows/diagnose_native_preparation.cjs` mesure la préparation
dans un vrai hôte Windows single-file, une copie temporaire de l’application et
un profil synthétique isolé. Il conserve des observations et termine ses propres
processus. Il ne construit aucun pack, n’importe aucune mémoire personnelle et
ne produit jamais un reçu de qualification de livraison. Une préparation prête
après la fenêtre d’observation reste un échec du diagnostic.

## Premier diagnostic : pilote interrompu, résultat natif indéterminé

Le [run privé 48272316398, tentative 1](https://github.com/M4D135/kbza/actions/runs/48272316398)
construit le source `368e9be5c107fe06c54f443d7fd4e2d6e60bc4b5` depuis le workflow
`5a518a494855739009fc1274ed89074781183eb4`. Le composant, sa copie et le vrai hôte
single-file sont vérifiés. L’EXE exécuté porte le SHA-256
`633b636d6edfe2193a415d2dd82bf55bce85321556299dacd182dadf3f0869ac` dans les deux reçus.

| Observation | Temps interne | Copie terminée |
| --- | --- | --- |
| Dernier échantillon régulier | 41 158 ms | 7 167 / 7 243 fichiers ; 1 308 260 595 octets |
| Lecture de secours après l’erreur du pilote | 47 287 ms | 7 230 / 7 243 fichiers ; 1 326 102 312 octets |

L’erreur `Diagnostic operation deadline reached` est celle d’une lecture d’état
du pilote, bornée à deux secondes avec une enveloppe de trois secondes. Le dernier
snapshot reste `running / copy`, sans erreur productive ni événement prêt. Les
13 fichiers et 92 802 octets restants ne permettent pas de conclure à la réussite
des phases suivantes. Ce run ne démontre pas une copie dépassant 180 secondes.

Le pilote enregistre `cleanup:false` à 09:45:10 UTC, puis reste actif jusqu’à
la borne CI de huit minutes, à 09:51:19 UTC. Le premier nettoyage ne conservait
que le type `Error` ; une erreur de l’étape d’arrêt pouvait empêcher la fermeture
CDP et la copie des journaux. L’état final du processus n’est donc pas établi.

L’[artefact 16269855301](https://github.com/M4D135/kbza/actions/runs/48272316398/artifacts/16269855301)
contient neuf fichiers, 8 783 octets compressés. Son SHA-256 recalculé,
`411e7101d0f2f9e8efae8d7214a7bbe050b2c6328aacc53045eb966a1d516c85`, correspond au
digest GitHub. Les contextes source/run/tentative, le manifeste et les empreintes
du pilote et du bridge ont été recoupés. Aucun pack n’est qualifié par cet artefact.

Le pilote corrigé traite une lecture momentanément indisponible comme une absence
d’observation. Chaque lecture reste bornée par les 20 secondes prévues pour les
opérations, dans une collecte totale de 200 secondes ; l’acceptation reste limitée
à **180 secondes**, mesurées après réception du statut et du signal prêts. Les
étapes de nettoyage sont indépendantes, détaillées et conservées avant la sortie
explicite du seul pilote. Un arbre de processus ou un nettoyage non confirmé
laisse le verdict en échec.

## Second diagnostic : préparation native réussie

Le [run privé 48276679668, tentative 1](https://github.com/M4D135/kbza/actions/runs/48276679668)
réussit sur l’application `b6d2bdae8ff80d2135a71c3d744651b2a3255273`, depuis le
workflow `ddeecff8cf255d418ba2f4c347ef4362ae43eb9d`. Le runtime atteint
`ready` en **33 161 ms** ; le statut et son signal sont reçus en **35 016 ms**,
dans la fenêtre initiale de 180 secondes. Les **7 243 fichiers** et
**1 326 195 114 octets** sont copiés et vérifiés. Les états de tâche et de
préparation sont terminaux, sans type d’erreur ni erreur de notification.

Le vrai EXE quitte normalement avec le code **0**, sans arrêt forcé. CDP est
déconnecté, les journaux sont conservés et la fixture est supprimée après
vérification de son propriétaire. Le rapport confirme `bootstrapPassed:true`,
`cleanup:true` et `passed:true`, tout en conservant `releasePackQualified:false`.
L’EXE mesuré porte le SHA-256
`123320afea508ac32a3864f08abcaf2e27a942c1a8e0564247337678c675a6f1`.
Le journal confirme WebView2 installé **158.0.4370.45**. PROD conserve son runtime
fixe **154.0.4258.62**, inchangé entre `d0cd8cd` et `b6d2bda` ; son propre parcours
natif reste nécessaire.

L’[artefact 16270339428](https://github.com/M4D135/kbza/actions/runs/48276679668/artifacts/16270339428)
porte le SHA-256 recalculé
`38dabf136d703d6d831606f30ecafbed2436f44c2c46ebc8603afd9854846c0a`.
Ce résultat confirme la préparation du runtime dans l’hôte isolé ; il ne teste
pas la conservation/reprise des conversations et ne remplace pas les deux
parcours natifs exigés dans les ZIP originaux.


## Pack PROD b6d2bdae : timeout mesuré pendant la copie

Le [run privé 48276699961, tentative 1](https://github.com/M4D135/kbza/actions/runs/48276699961)
teste l’application `b6d2bdae8ff80d2135a71c3d744651b2a3255273` depuis le workflow
`87289639339625fe455065612f5b2c398cf6a3ad`. La qualification autonome, l’assemblage
et les contrôles structurels des deux ZIP réussissent. Le vrai EXE PROD échoue
ensuite avant de pouvoir conserver ou relire une conversation.

Le snapshot final établit un **timeout productif dans la phase de copie** :
`state:timeout`, `phase:copy`, **5 148 / 7 243 fichiers**,
**1 237 631 266 octets** et **182 257 ms**, nettoyage de la préparation compris.
La tâche indique `TimeoutException`, le préparateur `TaskCanceledException`,
et le runtime n’est pas prêt. Le délai de préparation reste fixé à 180 secondes.

Pendant cette copie, les opérations de l’interface continuent de répondre.
L’événement `ready:false` est bien enregistré et la lecture diagnostique est
servie en une milliseconde. Les budgets globaux ne sont pas épuisés :
183,167 secondes pour le scénario KBZA, 17,295 secondes d’interactions et
3,404 secondes de nettoyage du harnais. La preuve situe le coût dans la copie ;
elle n’isole pas la raison de son ralentissement par rapport au diagnostic
minimal, ni un effet causal de la version WebView2.

L’[artefact 16272590710](https://github.com/M4D135/kbza/actions/runs/48276699961/artifacts/16272590710)
fait 23 840 octets et son SHA-256 recalculé correspond au digest GitHub :
`3f780a63b7e4cf3143642c474d4cf413d95a00d298175ea00a4e5465c46c9c83`.
Les neuf étapes autonomes réussissent et les dix-huit empreintes de leurs
journaux concordent. Les échanges natifs, le redémarrage avec reprise,
PROD-LIGHT et le reçu de livraison ne sont pas validés ; aucun ZIP n’est conservé
comme livrable par ce run.

### Réduction du travail de copie, qualification encore requise

La préparation calcule désormais l’empreinte source pendant le flux de copie,
puis relit indépendamment la destination pour vérifier sa propre empreinte.
Elle supprime ainsi une lecture complète de chaque source. Au maximum quatre
fichiers sont traités à la fois ; les workers sont joints avant publication
ou suppression du stage. Le verrou, le manifeste épinglé, les contrôles de liens,
les ACL NTFS et la création exclusive restent en place. Une annulation est
revérifiée avant le déplacement atomique du stage. La limite de 180 secondes
et toutes les assertions natives restent inchangées.

Quatre contrôles portables ciblés passent : copie multibloc et fichier vide
exacts, source altérée refusée, destination existante préservée et préannulation
sans création. La revue indépendante confirme la jonction et les deux empreintes.
Ces contrôles n’établissent pas le gain Windows : seule la prochaine qualification
des packs pourra confirmer que leur préparation termine dans le délai prévu.


## Mesure de la copie optimisée et contrats Windows

Le [diagnostic 48282348488, tentative 1](https://github.com/M4D135/kbza/actions/runs/48282348488)
réussit sur `62df4363fc789d285746614bc8f7820b26bcaa5c`, workflow
`a759bdcce802a6f7eef94d6aa25746e374836380`. Les 7 243 fichiers et
1 326 195 114 octets sont vérifiés. La préparation interne termine en
**22 315 ms**, et le statut avec son événement prêt sont confirmés en
**23 162 ms**. La sortie normale du processus, la déconnexion, la conservation
des logs et la suppression de la fixture sont confirmées.

Le pilote de mesure et le bridge sont identiques à ceux du diagnostic précédent,
avec le même WebView2 installé 158.0.4370.45. Les deux exécutions mesurent
33 161 puis 22 315 ms : c’est une baisse ponctuelle de 10 846 ms (32,7 %),
sans garantie de gain identique sur un autre poste ou dans le pack complet.
L’EXE mesuré a le SHA-256
`8d1f404922ceb468e5ec40638c5a0101ef798ec1b0a2c25f0e390fc91d9f4258`.
L’[artefact 16272909225](https://github.com/M4D135/kbza/actions/runs/48282348488/artifacts/16272909225),
9 894 octets, correspond au digest GitHub recalculé :
`b4757ba1969fc6c06102cc766f482c0b6af5f76e70abd65f53ac55ed4cbe7629`.

Les quatre contrôles de copie sont également exécutés sous Windows par le
[run 48283464634, tentative 1](https://github.com/M4D135/kbza/actions/runs/48283464634),
workflow `1017602accf733593623fd4ec44472b79c099073`, sur le même source
`62df4363`. Windows 10.0.26100 et le SDK effectif 10.0.404 sont consignés.
Le journal contient exactement **4/4 réussites**, avec code de sortie 0.
Les empreintes du helper et des trois fichiers de test concordent avec
`git show` au SHA exact ; l’empreinte stdout/stderr concorde avec le reçu.

L’[artefact des contrats 16272333068](https://github.com/M4D135/kbza/actions/runs/48283464634/artifacts/16272333068)
fait 1 792 octets ; son digest vérifié est
`f9e68b826cbccd916242d96dc04420a3d1c86b0666e36f2933afdab102aa295d`.
Ces contrôles couvrent les octets exacts, le refus d’une source altérée,
la préservation d’une destination existante et la préannulation sans création.
Ils ne contiennent pas de source KBZA privée et ne qualifient pas les ZIP.


### La qualification complète optimisée ne passe pas encore

Le [run 48282330422, tentative 1](https://github.com/M4D135/kbza/actions/runs/48282330422)
porte le même source applicatif `62df4363fc789d285746614bc8f7820b26bcaa5c`,
workflow `cdc8c86fb56dd77e73192df94edc565058abaea6`. Le contrôle du vrai
PROD atteint encore la limite de 180 secondes. Le snapshot à l'échec situe la
préparation en phase `copy`, état **`running`**, à 180 623 ms :
4 974 / 7 243 fichiers et 811 970 984 octets copiés et vérifiés.
`runtimeReady` est faux, `taskStatus=WaitingForActivation`, sans type d'erreur
ni erreur de notification. Ce snapshot n'est pas terminal : le harnais expire
avant qu'une fin de la tâche soit observée.

Le premier statut est servi en 89 ms et la lecture diagnostique finale en 57 ms ;
les opérations d'interface continuent. Aucun événement `kbza-ready` n'est
observé dans le relevé, sans événement abandonné. Les budgets cumulés KBZA et
interactions ne sont pas épuisés. Les neuf étapes autonomes restent vertes,
avec dix-huit empreintes de journaux vérifiées ; leur préparation de 71,180 s
inclut une compilation et ne qualifie pas le démarrage natif.

Les neuf premières assertions natives passent, puis les échanges persistés et
le redémarrage ne sont pas atteints. PROD-LIGHT, le reçu final et la conservation
des ZIP de distribution sont sautés. L'[artefact de preuves 16273323293](https://github.com/M4D135/kbza/actions/runs/48282330422/artifacts/16273323293)
fait 23 701 octets, digest vérifié
`c384a3804cd77a309156794066cb3e1de33da571162214e78783568f13786338`.

Le diagnostic ciblé à 23,162 s et les quatre contrats Windows ne résolvent donc
pas l'écart avec ce pack. Aucune cause environnementale, version WebView2 ou
protection antivirus n'est déduite de ces seules mesures ; leur comparaison
reste nécessaire avant une nouvelle correction.


## Vérifications complémentaires

Le filtre du profil Utilisateur omettait `relais.kbza.ready`, alors que son
historique s’abonne à ce signal pour se rafraîchir. L’autoriser rétablit ce flux ;
un contrôle ciblé exige les deux fins, prête et en échec, et maintient le filtrage
des événements techniques. Ce défaut concerne le profil Utilisateur ; le premier
échec natif était observé sous le profil Technicien.

La [CI publique du chatbot 48272260525](https://github.com/M4D135/GLPI-Pilot/actions/runs/48272260525)
passe sur `368e9be`. La [CI d’interface 48272260765](https://github.com/M4D135/GLPI-Pilot/actions/runs/48272260765)
échoue dans un seul cas documentaire : l’attente de 15 secondes du fixture expire,
avec analyse et vecteurs factices. Les quatre cas documentaires suivants et les
quatre autres jobs passent. La prochaine exécution conservera, en cas de récidive,
l’état du travail, ses compteurs et ses motifs de pause avant disposition. Aucune
limite ni assertion n’est modifiée ; la cause de cette expiration reste inconnue.

Sur `b6d2bdae`, les [contrats et interfaces du chatbot 48276662431](https://github.com/M4D135/GLPI-Pilot/actions/runs/48276662431)
et les [cinq jobs d’interface 48276662448](https://github.com/M4D135/GLPI-Pilot/actions/runs/48276662448)
réussissent à leur première tentative. Le contrat Utilisateur fait partie des
82/82 contrôles du protocole maître. Les cinq scénarios documentaires passent,
y compris le premier import ; aucune trace de timeout documentaire n’est émise.
L’expiration précédente n’est pas reproduite et sa cause n’est pas attribuée à
une modification du traitement documentaire.

### Harnais public : scénario de longueur rendu déterministe

Sur `62df4363`, les [cinq jobs d’interface 48282306368](https://github.com/M4D135/GLPI-Pilot/actions/runs/48282306368)
réussissent, avec 76/76 contrôles de résolution et cinq scénarios documentaires.
Le [job chatbot initial](https://github.com/M4D135/GLPI-Pilot/actions/runs/48282306339/job/148227804607)
réussit les 82 contrôles maîtres et les 134 assertions de génération, puis
échoue à 20/21 dans le harnais : le fake `sans-fin` reçoit `Frozen` au lieu
d’`Incomplete`, alors que le même cas passe dans le job d’interface.

Ce contrôle de longueur attendait 251 fragments de six caractères, séparés par
des réveils de cinq millisecondes, pour dépasser sa limite de 1 500 caractères.
Le garde d’absence de progrès pouvait donc intervenir avant le dépassement de
longueur. Le journal ne permet pas d’attribuer la pause au producteur, au lecteur
ou à l’ordonnancement. Il n’y a pas deux échéances fixes identiques ; l’attente
d’annulation de 800 ms vient après le verdict.

Une seule relance du job, [tentative 2](https://github.com/M4D135/GLPI-Pilot/actions/runs/48282306339/attempts/2),
réussit sur le **même SHA 62df4363** : 82/82 contrôles maîtres, 21/21 harnais,
3/3 harnais Utilisateur, 10/10 mémoire/runtime, pagination 180 000 titres,
interfaces et contrats de pack. L’échec de la première tentative est conservé ;
la fixture corrigée n’est pas incluse dans cette seconde tentative.

La fixture de longueur utilise ensuite `trop-long` : un seul fragment de
2 000 caractères, requête laissée ouverte jusqu’au vrai `session/cancel`,
puis `End("cancelled")`. Le garde local fixe toujours l’unique verdict attendu
`Incomplete` ; aucune fin distante `max_tokens` ne peut le simuler. Le scénario
`sans-fin` reste présent pour la limite de durée totale. Les délais et le code
productif ne changent pas.

La compilation et le protocole stdin/stdout du nouveau fake sont vérifiés
localement : fragment unique exact, pas de fin avant annulation, un seul arrêt
reçu et sortie 0. Le harnais local complet n’est pas compté comme réussi :
les pipes nommés sont refusés par cet environnement avant le nouveau cas.
L'intégration est ensuite confirmée sur `93ba33c5458289b366237b6317e79ccaac0c88c7`,
à la première tentative : [Chatbot 48286781153](https://github.com/M4D135/GLPI-Pilot/actions/runs/48286781153)
réussit 21/21 contrôles du harnais et [Interface 48286781186](https://github.com/M4D135/GLPI-Pilot/actions/runs/48286781186)
réussit ses cinq jobs, dont 76/76 contrôles de résolution. Le scénario de longueur
corrigé passe dans les deux jobs. Les cinq scénarios documentaires passent sans
trace de timeout. Ce commit ne change aucun code applicatif ni entrée de build ;
les résultats publics ne qualifient pas les packs privés issus de `62df4363`.


## Concurrence avec l'indexation BGE au premier démarrage

L'EXE du diagnostic réussi et celui des packs `62df4363` ont la même empreinte
`8d1f404922ceb468e5ec40638c5a0101ef798ec1b0a2c25f0e390fc91d9f4258`.
Une différence productive apparaît dans le contenu installé : le diagnostic
minimal ne fournit que l'hôte et KBZA ; le pack complet fournit aussi BGE et
le moteur d'inférence.

La chaîne suivante est établie dans les sources du même commit :

1. `PilotApplication.RelaisMeaning.cs` programme un réveil de l'index après
   20 secondes. Il agit si BGE est installé et si la base locale existe.
2. Le premier `relais.kbza.status` lit les installations par `TicketLibrary` ;
   `ReadSourcesAsync`, `Run` et `EnsureInitialized` créent cette base, même vide.
3. `RelaisVectorIndex.PassAsync` prépare les vecteurs des **213 fiches intégrées**
   avant ceux des tickets, par lots de huit. Un compteur de zéro ticket ne signifie
   donc pas qu'aucun calcul d'indexation ne s'exécute.
4. `VectorsAsync(background: true)` lance le même EXE comme worker local avec
   `--relais-llama-worker`, charge BGE et calcule sur CPU. Ce travail interne
   n'est pas une opération du bridge et ne figure pas dans leur relevé.

Le pack complet peut donc commencer ce calcul pendant la copie privée KBZA.
Cela établit une concurrence possible que le diagnostic minimal n'exerçait pas ;
les preuves enregistrées jusqu'ici ne suffisent pas à lui attribuer à elle seule
le dépassement de 180 secondes.

La préparation KBZA tient désormais la pause existante `QuietRelais` pendant
`PrepareRuntimeAsync`. L'index et la préparation documentaire sont suspendus
comme pour une question active ; la libération de la pause permet au travail
attendu de reprendre, y compris après échec. La pause est comptée : une question
concurrente conserve sa propre pause jusqu'à sa fin. La pause reste coopérative : un lot déjà commencé achève son annulation ou
son écriture atomique, sans démarrer le lot suivant. Une question explicite
peut toujours demander son propre calcul. Les composants épinglés, leurs
empreintes, les limites productives et les assertions natives ne changent pas.

Le scénario Windows de bootstrap est enrichi sans changer ses quatre cas :
un réveil de l'index doit rester sans calcul pendant le vrai verrou de préparation,
une pause de question imbriquée doit rester indépendante, puis le lot attendu
doit reprendre après succès. Deux petites fixtures exercent l'absence réelle de
fichiers runtime et l'annulation par fermeture ; elles vérifient la libération de
la seule pause KBZA et l'absence de worker après fermeture. L'application et
`RuntimeSessionChecks` compilent sans avertissement ni erreur. Le contrôle
portable existant de pause/reprise passe (1/1) ; les nouvelles branches de
bootstrap attendent leur exécution Windows et ne sont pas comptées comme
réussies sur l'hôte Linux.

Le prochain diagnostic inclut les vrais poids BGE et le moteur, avec des profils
neufs et des mesures passives de CPU, mémoire et I/O. La qualification complète
exécutera les deux éditions, même si le premier essai natif échoue ; aucun reçu
ne pourra être produit sans leurs deux succès. En cas d'échec, les ZIP originaux
seront retenus séparément comme pièces de diagnostic privées, sans qualification
ni publication.

À cette étape, le dernier pack effectivement testé (`62df4363`) échouait encore
dans la copie. Les résultats suivants qualifient séparément la correction de
préparation et les parties exécutées du parcours complet.

## Résultats du candidat d07de17 avec les vrais composants

Le source applicatif est exactement `d07de17bf6efefff507a16b94248641facbdd4b6`.
Les CI publiques [Chatbot](https://github.com/M4D135/GLPI-Pilot/actions/runs/48289861753)
et [Interface](https://github.com/M4D135/GLPI-Pilot/actions/runs/48289862645)
réussissent à leur première tentative. L'EXE Windows porte le SHA-256
`7feb8f6266d3d9bd212bf5f3700ecdedf7747d155bf4eced98e6c46882f5cd02`.

### Comparaison ciblée avec BGE installé

Le [run privé A/B 48292132222](https://github.com/M4D135/kbza/actions/runs/48292132222),
tentative 1, exécute la baseline `62df4363` puis `d07de17` sur la même VM à deux
processeurs logiques, avec les mêmes composants et Evergreen `158.0.4370.45`.
La baseline termine ses 7 243 copies, mais expire pendant `identity` à
180 102 ms ; le candidat devient prêt à 41 283 ms, avec statut et événement
confirmés à 42 159 ms. Les deux nettoyages sont confirmés.

Un enfant GLPI apparaît environ 21,287 secondes après l'hôte de la baseline
et consomme 114,21875 secondes CPU sur 162,400675 secondes observées.
Aucun enfant GLPI n'est observé dans les seize relevés du candidat. Cette
différence étaye la concurrence BGE ; l'ordre des passages, les caches possibles
et la cadence d'environ cinq secondes empêchent d'isoler entièrement sa part.
Le run est rouge parce que la baseline échoue ; son étape candidat réussit.
L'artefact de preuves `16279617682` a pour SHA-256 recalculé
`ecd38a0b626e18df07840754fdb1bfb478f25e31f5e3af340fefe4cd2837b4ba`.

### Les deux ZIP passent KBZA, puis dépassent le budget UI

Le [run complet 48290157473](https://github.com/M4D135/kbza/actions/runs/48290157473),
tentative 1, utilise le workflow `8d7c68a25c786407e79fadb58d60b7399bdc8a48`.
Ses neuf étapes autonomes réussissent, les dix-huit empreintes stdout/stderr
correspondent et les quatre scénarios KBZA sont explicitement réussis.
Les nouvelles branches Windows de verrou, de pauses imbriquées, de reprise
après succès ou échec et d'annulation sont ainsi exécutées.

| Preuve native | PROD | PROD-LIGHT |
| --- | ---: | ---: |
| Runtime prêt et statut du journal, premier lancement | 49,896 s | 42,990 s |
| Runtime prêt et statut du journal, redémarrage | 28,956 s | 21,466 s |
| Deux parcours KBZA cumulés | 162,218 s | 156,558 s |
| Appel KBZA le plus long | 15,822 s | 18,837 s |
| Assertions réussies avant l'échec UI | 44 | 62 |

Les deux éditions conservent les échanges « Bonjour » puis « Merci », trouvent
le message original et rouvrent les quatre messages après redémarrage avec les
mêmes contenus, identités, dates, ordre et révisions. Les durées « runtime prêt »
incluent les appels de statut du journal et ne mesurent pas seulement la copie.
Les limites KBZA de 180 secondes, 20 secondes par opération et 300 secondes
cumulées ne sont pas atteintes.

L'échec commun est `OperationCanceledException`, avec
`interactionDeadlineReached=true` et `kbzaDeadlineReached=false` :
PROD atteint 423 301 ms d'interactions au contrôle de préparation terrain,
PROD-LIGHT 420 915 ms au contrôle du troisième lancement. Les diagnostics
ultérieurs de préparation réussissent sur chacun des deux ZIP, mais ne changent
pas ces verdicts. Le reçu de livraison et les artefacts qualifiés sont absents.
Les originaux sont conservés pour diagnostic dans l'artefact privé `16281332237`.
L'artefact de petites preuves `16281062284`, 2 322 135 octets, a pour SHA-256
recalculé `4cbea4ec95311d5fe853b5ad09dc918c7a7179fc3456fe5baf7b16a25c74a1d6`.

### Travail du profil normal pendant la démonstration

Les visites de routes cumulent 321,104 secondes dans PROD et 274,278 dans LIGHT.
Pendant la démonstration, les deux enfants GLPI longs compatibles avec l’index BGE
consomment respectivement 106,171875 et 101,421875 secondes CPU mesurées.
Dans PROD, un troisième enfant bref ajoute 0,171875 seconde CPU : le total des
enfants mesurables est 106,34375 secondes. Dans LIGHT, un troisième enfant n’est
observé qu’une fois et son delta CPU ne peut pas être calculé. Le nom du processus
ne suffit pas à lui attribuer un rôle.
Le code empêchait le démarrage de l'index propre à une instance de simulation,
mais laissait celui du profil normal actif derrière cette instance.

Cette activité n'explique pas seule les lenteurs. La route `planning` PROD dure
52,157 secondes ; sur 48,185 secondes couvertes, un processus WebView consomme
46,703 secondes CPU, contre 2,375 pour l’enfant GLPI long observé. Deux collectes de processus
manquent dans cette fenêtre. Les compteurs bornent les observations et ne
permettent pas d'attribuer toute la différence entre éditions à un seul moteur.

La correction intégrée ensuite à `22ede4261822513b9a16ff70dc913fe04f31260c`
tient une pause du profil normal pendant la préparation
et toute la durée de la simulation. Le remplacement d'une simulation garde les
pauses imbriquées ; une entrée échouée libère seulement sa propre pause. La sortie
rend le travail attendu au profil normal et la fermeture libère la pause après
avoir fermé l'index. Les composants, les contrôles et leurs budgets restent
inchangés. **Cette correction de simulation attend sa qualification native dans
les deux ZIP ; les packs d07de17 restent non qualifiés pour la livraison.**

La compilation applicative réussit sans avertissement ni erreur. Le groupe
portable `--relais-background-only` passe 3/3 : entrée réelle dans la démo,
remplacement, remplacement annulé, pauses indépendantes, reprise d'un seul lot
après la dernière libération et fermeture sans reprise. Ces contrôles utilisent
une fiche et des vecteurs factices ; ils ne mesurent pas le gain de durée du
parcours Windows avec BGE réel.

## Candidat 22ede42 : préparation réussie, recherches natives interrompues

Le [run privé 48301136929](https://github.com/M4D135/kbza/actions/runs/48301136929),
tentative 1, porte sur le source applicatif
`22ede4261822513b9a16ff70dc913fe04f31260c`, arbre
`b2704d3b79c5de803c75afb3c05580d8b536e347`. Le workflow privé est épinglé à
`0b869ef842b9a8214bc524f3e256aba9bb178151`. Les CI publiques
[Chatbot 48301084175](https://github.com/M4D135/GLPI-Pilot/actions/runs/48301084175)
et [Interface 48301084264](https://github.com/M4D135/GLPI-Pilot/actions/runs/48301084264)
sont vertes à la première tentative sur ce même source, dont les 21 contrôles du
harnais, les 76 contrôles de résolution et les 3 contrôles de pause du travail de fond.

La qualification autonome privée passe **9/9 étapes**, avec 18 empreintes de
journaux revérifiées, et **4/4 cas KBZA** avec le vrai Python isolé. Ces cas couvrent
les périmètres et propriétaires, l’historique exact sans modèle, sa stabilité entre
chats éphémères et la revalidation des sources et droits. Les étapes distinctes
BGE réel, annulation et ACL du second compte réussissent également. Elles ne
changent pas le verdict des essais natifs suivants.

| Preuve du vrai EXE | PROD | PROD-LIGHT |
| --- | ---: | ---: |
| Runtime prêt et statut du journal, premier lancement | 52,642 s | 46,665 s |
| Runtime prêt et statut du journal, redémarrage | 28,403 s | Non exécuté |
| Assertions réussies avant l’arrêt | 33 | 15 |
| Recherche interrompue | Après redémarrage, environ 20,165 s | Première recherche, 20,220 s |
| Démonstration atteinte | Non | Non |

PROD conserve les échanges « Bonjour » et « Merci », puis restaure exactement
les quatre messages au redémarrage avant d’échouer sur la recherche.
PROD-LIGHT conserve le premier échange de deux messages, puis échoue à sa
première recherche ; le second échange et la reprise ne sont donc pas
validées dans cette édition. Les durées « runtime prêt » incluent les appels de
statut du journal. Le diagnostic terminal indique `runtimeReady=true` et une tâche
de préparation terminée avec succès dans les deux cas.

Les deux erreurs sont `AbortError: Opération annulée` dans
`CheckNativeKbzaSearchAsync` / `NativeKbzaCallAsync`, pour
`relais.kbza.operation` avec `glpi-conversation-search`. Le plafond de 20 secondes
par opération reste inchangé. Les indicateurs de dépassement global KBZA et
interface sont tous deux faux ; il ne s’agit pas des échecs de préparation à
180 secondes ni du budget d’interface de 420 secondes des candidats précédents.
Le harnais natif et ses budgets sont inchangés depuis `d07de17`.

L’artefact final de petites preuves `16285654882` compte 356 628 octets ; son
SHA-256 recalculé est
`6524c02820698c1204ae1f3de039723cc0f1aa30c1b8c5a091f022b45462548d`.
Les journaux natifs intermédiaires concordent avec ceux de cet artefact final.
Les gros ZIP conservés pour diagnostic n’ont pas été retéléchargés : leurs
empreintes sont celles des rapports du runner, pas un nouveau calcul local.
**Le reçu de livraison est absent et les deux étapes de dépôt des packs qualifiés
sont ignorées. Aucun ZIP de ce run n’est qualifié pour la livraison.**
La simulation n’ayant jamais été atteinte, ce run ne mesure pas l’effet de sa
pause d’indexation introduite dans `22ede42`.

### Deux correctifs préparés après 22ede42, sans qualification native

Les modifications de travail du prochain candidat donnent à chaque appel KBZA
au premier plan une pause `QuietRelais()` sur l’index normal et les documents,
conservée jusqu’à la fin de l’appel et libérée aussi sur erreur ou annulation.
Les pauses détenues par une autre opération restent indépendantes.
Les projections KBZA de fond gardent leur chemin `background: true` : cette
correction ne les préempte pas. Un calcul déjà engagé peut encore occuper le
verrou partagé d’inférence ; aucun interblocage recherche/projection n’est
démontré par les preuves présentes. Il reste à mesurer la recherche dans le vrai
pack avec ses composants, sans modifier son plafond de 20 secondes.

Le contrôle local `RuntimeSessionChecks --kbza-only` passe 4/4 avec un interpréteur
Python local et une fixture de 134 fichiers upstream épinglés, avec des vecteurs
synthétiques, y compris les
priorités, refus et annulations ajoutés. La compilation de ce projet termine sans
erreur ni avertissement. Ce contrôle local ne remplace pas BGE réel dans l’EXE.

Une règle de `web/css/home.css` suspend le décor d’Accueil lorsque
`#app[data-busy=true]` est actif : orbes, lumières, icônes des compteurs, anneau et
accent du titre. Le contrôle ciblé en Chromium 151 sous Linux passe **9/9** :
les sept animations observées avancent avant l’opération, leur `currentTime`
reste stable pendant la pause et reprend après, sans recréer les animations.
La barre de progression reste visible et animée. Le test utilise les vrais modules
et CSS de la page avec une API et un état d’opération synthétiques ; il n’exécute
ni le pont C# ni l’EXE Windows. **Aucun gain CPU Windows n’est encore mesuré.**
Ces deux modifications sont préparées après le source `22ede42` ; elles ne sont
pas encore rattachées à un nouveau pack qualifié.

### Parcours User 9B/OpenCode : repli à froid et préchauffage non concluant

Le [run à froid 48304420285](https://github.com/M4D135/GLPI-Pilot/actions/runs/48304420285)
exécute le produit `22ede42` avec le pilote
`a7a66d93d9054262f24fad73c1370b400ea21f51`, le vrai Qwen3.5-9B et OpenCode,
sur une FAQ synthétique. Les deux questions effectuent leurs deux appels d’outils
autorisés, puis atteignent le plafond de 60 secondes avant la réponse OpenCode.
Elles terminent en repli sur les bons extraits FAQ, après 139,481 et 134,751 secondes
au total. L’opération technique fabriquée est refusée ; aucun accès interdit ni
article non publié n’est observé. Le nettoyage interne et le contrôle CIM
réussissent. Ce sont **deux échecs du parcours OpenCode attendu**, malgré le repli
sûr. Le pilote froid n’appelait pas `relais.warm`, contrairement à l’ouverture de
la page Assistant.

Le [run avec préchauffage 48308220292](https://github.com/M4D135/GLPI-Pilot/actions/runs/48308220292)
conserve le même produit et utilise le pilote
`ff93b08b6536dc87d641deef3da20f393d5788d4`. Il appelle réellement `relais.warm`,
puis attend séparément un groupe natif cohérent de mesures `Prompt`, `Generate`
et `Total` à la question zéro. Cette barrière expire après **187,520 secondes**,
sur un budget d’observation de 187 secondes : **aucune question n’est exécutée**.
Les mesures reçues montrent la progression du prompt jusqu’à 1 723 tokens et
`progress=1`, sans mesure `Prompt`, `Generate` ou `Total` complète observée.
Elles n’établissent donc pas une prélecture suivie de génération achevée.
Le nettoyage réussit et aucun accès interdit n’est observé ; aucune réponse ni
citation User ne peut être qualifiée. Le préchauffage normal peut annuler son
tour dès le premier fragment ; l’absence de ces trois mesures ne prouve donc pas
une panne du produit. Les événements `Trace` n’ont pas été collectés et
`progress=1` ne prouve pas la fin exacte de l’opération. Le run est en échec,
mais son résultat reste **non concluant sur le préchauffage**. La limite de
60 secondes par question n’a pas été augmentée.

Ces diagnostics ne réattribuent pas à `22ede42` le benchmark technique 9B réussi
sur `a8195c64aa7c4693e2e7acde281448e3f2420639`, et ne qualifient ni Qwen4-35B,
ni une session GLPI réelle, ni les deux packs complets. Le blocage de publication
du composant KBZA privé et les limites de migration automatique restent ceux de
l’[audit de distribution](../RELEASE-5.8-PUBLICATION-AUDIT.md).
