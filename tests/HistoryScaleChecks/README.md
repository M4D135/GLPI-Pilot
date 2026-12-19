# HistoryScaleChecks

Banc de bout en bout sur données entièrement fictives : un faux GLPI de 180 000 tickets déterministes,
la vraie synchronisation de l'historique, la vraie vectorisation BGE, puis des questions au chat rédigées
par OpenCode et le modèle local du pack public.

- `Corpus.cs` : chaque ticket est une fonction pure de son identifiant. Cas témoins et résultats attendus compris.
  Les noms des cas témoins (Navia, Orchis, copieur Tessel…) n'existent dans aucun autre ticket.
- `Portal.cs` : le faux GLPI, servi par interception Playwright. Aucune requête ne sort du runner.
- `Program.cs` : étapes `corpus`, `sync`, `search`, `chat`. Aucune doublure de modèle, de vecteurs, de harnais ni de KBZA.
- `Verdicts.cs` : l'arbitre du chat. Il lit le texte visible, ses repères et le corpus, jamais les contrôles de l'application.
  Une rédaction refusée est sûre, mais elle ne répond à rien : elle compte comme un échec. L'arbitre est lui-même contrôlé à chaque exécution.
  Après une demande courante, « Ça n'a pas suffi. » doit apporter un autre geste documenté : le même geste tiré d'un autre ticket compte
  comme une répétition.
  Après chaque question, `BASE_LOCALE` dit ce que la base locale a lu : opération, nombre d'appels, secondes et mégaoctets.
- `Window.cs` et `Screens.cs` : avec `--window`, les questions passent par l'interface livrée, ouverte dans Edge sur le pont de
  l'application. La question est tapée dans la page, la réponse, ses repères et ses fiches sont relus à l'écran, puis capturés.
  C'est alors ce texte affiché que l'arbitre juge. `--cancel-first` arrête une première réponse avec le bouton de la page,
  `--save-between` enregistre un réglage au milieu d'une conversation, `--collect-on-opening` laisse la collecte d'ouverture se lancer.
- `Resilience.cs` : étapes `resilience` (arrêt brutal, reprise, total variable, ticket restauré, page en panne, fiches refusées à la suite,
  coupure du réseau, mise à jour des seuls changements, autres écritures pendant la préparation d'un grand cache), `incremental` (les mêmes idées avec de vrais vecteurs, puis le chat sans GLPI) et `horsligne`
  (demandes courantes et relances posées sans GLPI, sur l'index de la session en cours, jusqu'à celui des 180 000 tickets).
  Les contrôles lisent les requêtes reçues par le faux GLPI et les lignes du cache.
- `Lots.cs` : étapes `lot`, `fusion`, `contenus` et `balayage`. Un lot est l'application complète sur 5 000 tickets du même corpus,
  exportée par son propre pack privé. `fusion` assemble les packs ligne à ligne et vérifie les 180 000 identifiants, un par un.
  L'application importe ensuite le résultat, relit tout l'inventaire et refuse tout vecteur qui ne correspond pas au texte de sa fiche.
  `contenus` compare chaque fiche en cache au corpus, mot pour mot. `redemarrage` ferme puis rouvre l'application sur cet index :
  la recherche doit répondre, et rien ne doit être relu ni vectorisé de nouveau. `PREMIERE_OUVERTURE` donne la durée de la première
  ouverture après une mise à jour, quand l'index des statuts est encore à créer. Deux fiches changent ensuite et un ticket est créé :
  seules ces trois fiches sont ouvertes, seuls leurs passages nouveaux sont vectorisés. `balayage` est une simulation, annoncée comme telle :
  les 180 000 titres sont inventoriés, mais les vecteurs sont aléatoires. Elle ne mesure que la durée d'une recherche à l'échelle.
- `Drafts.cs` : étape `redaction`. Les extraits fictifs de `redaction.json` sont rédigés plusieurs fois par le vrai OpenCode et le vrai
  modèle du pack. Elle sert à comparer deux versions des consignes sur assez de tirages (acceptés du premier coup, refus, geste dit,
  jetons lus), ou deux réglages du modèle : `--profile 0.3/0.9/0` donne une température, un top-p et une pénalité de présence.
  Elle ne cherche rien : les questions posées à toute la chaîne restent la référence. `mots` liste ce que la réponse doit contenir quand
  la manœuvre attendue (ouvrir un port, libérer de la place, décocher une option…) n'a pas de famille de verbes dans le contrôle ;
  « a|b » accepte l'un ou l'autre.
- `Exchanges.cs` : étape `memoire`. Les échanges d'une même conversation sont conservés par le vrai moteur KBZA du pack, sans modèle ni
  portail, jusqu'à la limite de son journal, pour lire le temps de chaque relecture à mesure que la conversation s'allonge.
  Des rappels sont ensuite posés pendant que KBZA prépare l'échange précédent : chacun doit obtenir sa réponse. Les vecteurs de cette
  partie sont inventés, elle ne mesure que la concurrence entre lectures et écritures du journal. `COURSES_KBZA` donne les refus passagers.
  `.github/workflows/chaine-180k-memoire.yml` la lance, puis compare la suite `--kbza-only` de `RuntimeSessionChecks` à celle de `main`.
- `Proximity.cs` : étape `proximite`. Le reclasseur et BGE lisent quelques fiches de chaque famille devant les demandes courantes, puis
  devant les mêmes pannes dites avec d'autres mots. Elle mesure quelles familles passent le score au-dessus duquel une relance garde une
  fiche qui ne reprend pas les mots de la question.
- `plan.json` : paramètres de l'exécution lancée par `.github/workflows/chaine-180k.yml`. Un groupe peut avoir ses propres `etapes`.
- `lots.json` : lots, reprise et questions de l'exécution lancée par `.github/workflows/chaine-180k-lots.yml`.
- `preparer-pile.ps1` : reçoit, vérifie et pose la pile du pack public à côté de l'hôte de test.
  `preparer-runner.ps1` et `relever-journaux.ps1` isolent le profil de test, puis relèvent les journaux et retirent les poids.

Reprendre des lots incomplets : mettre le numéro de l'exécution précédente dans `reprise` de `lots.json`. Un lot complet est repris
tel quel ; un lot partiel est importé par l'application, qui ne lit que les fiches manquantes. Avec une liste `lots` vide, la fusion
prend directement les lots de cette exécution ; `complet` à `false` accepte qu'il en manque, pour une répétition à l'échelle.

Ce banc tourne sur GitHub Actions (Windows x64). `GLPI_PILOT_TEST_HISTORY_DELAY_MS` n'abaisse le délai entre deux
requêtes GLPI que dans un profil de test isolé ; un poste réel garde une seconde et la pause par lot.
`DOTNET_PROCESSOR_COUNT` double les fils de vectorisation des lots : c'est aussi une accélération du banc, pas un réglage du produit.

Une ligne `NON_MESURE` signale ce que le budget de temps n'a pas permis d'atteindre : ni réussite, ni échec.
