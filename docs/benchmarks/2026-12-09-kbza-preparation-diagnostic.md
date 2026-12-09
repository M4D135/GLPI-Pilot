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

**Le coût de la copie est mesuré dans le dernier pack PROD. La version optimisée
doit encore réussir les deux parcours natifs et l’inspection des ZIP originaux.**
Ni les observations partielles ni les succès des composants ne leur sont attribués.
