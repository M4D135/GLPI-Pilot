# GLPI-AIPilot 5.6.1 · Téléchargement et réparation des modèles

## Problèmes corrigés

Dans **Réglages › Assistant**, un état de téléchargement lu avant un événement de fin pouvait être réaffiché après cet événement, particulièrement si la lecture de la bibliothèque tardait. Les boutons restaient alors désactivés pour une tâche déjà terminée. Une relecture déclenchée par l’installation d’un modèle pouvait aussi arriver après l’échec du téléchargement suivant et en masquer le message.

La détection des poids se limitait à l’existence du fichier et à sa taille. Un fichier rempli de zéros de la taille attendue pouvait être présenté comme installé, et le modèle utilisé n’offrait aucune commande pour vérifier cette détection ou réparer son fichier.

## Ce qui change

- **Réglages disponibles dès leur propre réponse.** La lecture de la bibliothèque ne retarde plus l’affichage des modèles. Les événements reçus pendant une relecture restent prioritaires et les réponses anciennes ne remplacent pas une réponse plus récente.
- **État des fichiers contrôlé.** Un fichier tronqué, illisible ou dont l’en-tête GGUF est invalide ne compte plus comme installé. La ligne explique le problème et propose **Réparer**.
- **Vérifier / réparer sur tous les modèles installés.** Le bouton reste présent sur le modèle utilisé, dont Qwen3.5-2B, et sur la recherche par le sens. Il vérifie le SHA-256 complet ; les poids corrects sont conservés sans téléchargement supplémentaire. Vérifier un modèle seul n’installe pas automatiquement la recherche par le sens.
- **Réparation avec conservation.** Les nouveaux poids sont téléchargés ou importés dans un fichier temporaire, puis intégralement vérifiés. Une ancienne copie utilisateur incorrecte est conservée sous un nom terminé par `.invalid.<identifiant>` avant le remplacement atomique. Un échec de réception, un mauvais SHA-256 ou une annulation laisse l’ancienne copie en place. Un fichier incorrect dans le dossier du pack ne masque plus une copie valide installée dans les données utilisateur.
- **Retour visible dès le début.** Le panneau signale la préparation et la vérification des fichiers avant l’arrivée du premier octet. Les erreurs HTTP 401/403/404/407/429, les autres codes HTTP, le DNS, le proxy et les certificats sont distingués sans afficher l’adresse signée du téléchargement ni les détails privés d’une réponse. Le message est conservé dans le journal technique et reste consultable après réouverture des réglages.

## Contrôles

Les suites ciblées s’exécutent sans télécharger de modèle réel : elles utilisent des fichiers synthétiques, des réponses HTTP contrôlées et les modules d’interface de production.

```sh
dotnet run --project tests/TicketResolutionChecks -c Release -- --relais-downloads-only
dotnet run --project tests/RuntimeSessionChecks -c Release -- --relais-downloads-only
node --experimental-vm-modules tests/TicketResolutionChecks/relais-download-state.cjs
```

Le parcours Chromium `tests/TicketResolutionChecks/relais-ui.cjs` couvre les boutons, leur confirmation, les événements reçus pendant l’ouverture des réglages, les relectures hors ordre et la réparation. Le workflow **Interface - contrôle court des PR** comprend désormais un job Windows dédié à ces contrôles, avec le navigateur Edge du runner et conservation des journaux. Les qualifications générales existantes restent en place ; ce job ne publie aucun pack.

Le contrôle des états en mémoire exécute le vrai module des réglages avec une interface DOM minimale et des réponses différées. Son scénario de téléchargement terminé pendant l’ouverture d’une bibliothèque lente échoue sur le code 5.6.0 et passe avec le correctif. Il complète le parcours Chromium ; il ne valide pas le rendu ni le focus.

## Portée

Le contrôle rapide de l’inventaire vérifie la taille et les 24 premiers octets de structure GGUF. Il ne prouve pas l’intégrité de tous les poids : **Vérifier / réparer**, le téléchargement et l’import comparent leur SHA-256 intégral au catalogue. Une corruption découverte par la vérification complète est retenue pour le fichier inchangé pendant la session.

Les contrôles sur fichiers et réponses synthétiques ne démontrent pas à eux seuls l’accès à Hugging Face depuis un réseau d’entreprise. Les nouveaux messages permettent de distinguer les causes d’un refus sur le poste concerné. Cette branche prépare le correctif ; la publication d’un pack reste soumise à la qualification Windows complète et à l’inspection de l’archive prévues par le dépôt.
