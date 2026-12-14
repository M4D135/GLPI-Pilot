# Mission 19 — RelaisLocalModel

Relecture statique du commit `8404b4e179a5ea159b1e4f886d9e13272300a006` ; aucune modification du code.

## 1. CERTAIN — `src/GlpiPilot/Core/RelaisLocalModel.cs:692` — processus court orphelin
Entrée : modèle installé, question « Comment débloquer une impression ? » en repli court ; terminer de force GLPI-Pilot seul après transmission du prompt, pendant le calcul.
Parcours : `Process.Start` (692) sans Job ni surveillance du parent ; l’arrêt dépend du token (696–700) et du `finally` (745–752), qui disparaissent avec le parent ; stdin est déjà fermé normalement (727).
Effet : `llama-completion` peut poursuivre le calcul et conserver RAM/CPU après la disparition de l’application, sans que le délai du parent puisse l’arrêter.
Correctif minimal : rattacher ce processus à un Job Windows `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, détenu uniquement par le parent, en reprenant le mécanisme de `RelaisHarnessChild`.

## 2. CERTAIN — `src/GlpiPilot/Core/RelaisLocalModel.cs:639` — préparation CUDA sans délai
Entrée : même question en repli court, CUDA actif ; attente de `VerifyGate` ou lecture des DLL dépassant `GenerationLimit`.
Parcours : `SelectedAsync(_packRoot, ct)` attend le verrou et les empreintes avec le seul token utilisateur (`RelaisCudaRuntime.cs:94–127`) ; le délai n’est armé qu’ensuite (685–686), alors que le chemin résident l’arme avant cette étape (574–585).
Effet : l’appel conserve `Inference` sans expiration locale pendant cette vérification ; après celle-ci, il dispose encore de 4 ou 12 minutes de génération. L’annulation utilisateur reste possible.
Correctif minimal : armer la limite dans `RunProcessAsync` avant `SelectedAsync`, propager son token jusqu’à la génération et traduire son expiration en `TimeoutException` en préservant l’annulation de l’appelant.
