# HistoryScaleChecks

Banc de bout en bout sur données entièrement fictives : un faux GLPI de 180 000 tickets déterministes,
la vraie synchronisation de l'historique, la vraie vectorisation BGE, puis des questions au chat rédigées
par OpenCode et le modèle local du pack public.

- `Corpus.cs` : chaque ticket est une fonction pure de son identifiant. Cas témoins et résultats attendus compris.
- `Portal.cs` : le faux GLPI, servi par interception Playwright. Aucune requête ne sort du runner.
- `Program.cs` : étapes `corpus`, `sync`, `search`, `chat`. Aucune doublure de modèle, de vecteurs, de harnais ni de KBZA.
- `plan.json` : paramètres de l'exécution lancée par `.github/workflows/chaine-180k.yml`.

Ce banc tourne sur GitHub Actions (Windows x64). `GLPI_PILOT_TEST_HISTORY_DELAY_MS` n'abaisse le délai entre deux
requêtes GLPI que dans un profil de test isolé ; un poste réel garde une seconde et la pause par lot.
