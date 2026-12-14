# Mission 22 — Accès concurrents

Commit relu : `8404b4e179a5ea159b1e4f886d9e13272300a006`. Relecture statique, entrelacements suivis dans le code.

## 1. CERTAIN — Une question peut utiliser le modèle d’un ancien préchauffage

Emplacements : `src/GlpiPilot/Runtime/PilotApplication.RelaisHarness.cs:173,184-185,203-210` ; `src/GlpiPilot/Core/RelaisHarness.cs:151,219,282-288`.
Entrée : deux modèles installés A et B ; préchauffage A retardé, sélection B, puis « Comment rétablir l’impression ? ».
Chemin / effet : la question écrit B et prend `one` ; avant `launch()`, le vieux préchauffage écrit A puis abandonne car `one` est pris ; la question lit A et calcule avec le mauvais modèle. La sélection n’attend pas ce préchauffage (`src/GlpiPilot/Runtime/PilotApplication.RelaisAgent.cs:120-128`).
Correctif minimal : transmettre à chaque question/préchauffage son `RelaisHarnessLaunch` immuable jusqu’à `StartAsync`, au lieu de relire les poids partagés.

## 2. CERTAIN — Le premier réveil de l’index peut traverser la fermeture

Emplacements : `src/GlpiPilot/Runtime/PilotApplication.RelaisMeaning.cs:58-68,74-79` ; `src/GlpiPilot/Runtime/PilotApplication.cs:411`.
Entrée : BGE installé, bibliothèque présente ; fermer les services au premier réveil différé, avant toute création de l’index.
Chemin / effet : le callback passe `_disposed == false`, est suspendu ; la fermeture traite un index encore nul, puis termine ; le callback reprend, crée l’index et le lance avec un jeton indépendant (`src/GlpiPilot/Core/RelaisVectorIndex.cs:35,39`). Indexation et rechargement BGE restent possibles après `DisposeAsync`.
Correctif minimal : revérifier `_disposed` et créer/réveiller l’index sous `_relaisBackground`, le même verrou que sa fermeture.

## 3. CERTAIN — Un préchauffage peut réaffecter OpenCode après sa destruction

Emplacements : `src/GlpiPilot/Core/RelaisHarness.cs:295,323-326,596-601` ; `src/GlpiPilot/Runtime/PilotApplication.RelaisHarness.cs:203-210,233-238`.
Entrée : fermer les services pendant le premier préchauffage, juste après la réussite de `SessionAsync` dans `OpenAsync`.
Chemin / effet : `Dispose` annule et ferme un champ `component` encore nul ; `OpenAsync` reprend et affecte son composant vivant après cette fermeture. `WarmAsync` retourne sur l’annulation sans le détruire et recrée le timer (`src/GlpiPilot/Core/RelaisHarness.cs:234-236,269-276`) ; processus/dossier OpenCode peuvent rester après `DisposeAsync`, tant que le parent vit.
Correctif minimal : conserver les tâches de préchauffage, les annuler et les attendre avant `harness.Dispose()`, puis détruire le timer.
