# HistoryScaleChecks

Banc de bout en bout sur données entièrement fictives : un faux GLPI de 180 000 tickets déterministes,
la vraie synchronisation de l'historique, la vraie vectorisation BGE, puis des questions au chat rédigées
par OpenCode et le modèle local du pack public.

- `Corpus.cs` : chaque ticket est une fonction pure de son identifiant. Cas témoins et résultats attendus compris.
- `Portal.cs` : le faux GLPI, servi par interception Playwright. Aucune requête ne sort du runner.
- `Program.cs` : étapes `corpus`, `sync`, `search`, `chat`. Aucune doublure de modèle, de vecteurs, de harnais ni de KBZA.
- `Verdicts.cs` : l'arbitre du chat. Il lit le texte visible, ses repères et le corpus, jamais les contrôles de l'application.
  Une rédaction refusée est sûre, mais elle ne répond à rien : elle compte comme un échec. L'arbitre est lui-même contrôlé à chaque exécution.
- `plan.json` : paramètres de l'exécution lancée par `.github/workflows/chaine-180k.yml`.

Ce banc tourne sur GitHub Actions (Windows x64). `GLPI_PILOT_TEST_HISTORY_DELAY_MS` n'abaisse le délai entre deux
requêtes GLPI que dans un profil de test isolé ; un poste réel garde une seconde et la pause par lot.

Une ligne `NON_MESURE` signale ce que le budget de temps n'a pas permis d'atteindre : ni réussite, ni échec.
