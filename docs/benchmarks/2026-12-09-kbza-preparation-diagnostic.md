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

**La cause précise et la réussite des packs corrigés restent à établir par les
exécutions suivantes.** La réussite autonome du composant ne leur est pas attribuée.
