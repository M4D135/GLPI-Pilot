# GLPI-AIPilot 5.6.0 · Mémoire de l’assistant et assistant approfondi

En 5.5.0, l’assistant rédigeait une réponse à partir des tickets résolus et des fiches intégrées, sans rien conserver d’une conversation à l’autre et selon un parcours fixe de recherche. La 5.6.0 ajoute deux fonctions : la **mémoire de l’assistant**, pour retenir sur demande des consignes, du vocabulaire et des retours sur les solutions dans un fichier séparé chiffré par le compte Windows, et l’**assistant approfondi** (à l’essai), un composant facultatif qui laisse le modèle local choisir ses recherches, lectures, comptages et rappels en mode **Approfondi**. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache, les modèles installés et le modèle choisi sont conservés.

La mémoire est prête dès la première confirmation dans la conversation ; sans souvenir confirmé, aucun fichier n’est créé et la recherche reste identique. L’assistant approfondi est **désactivé par défaut** et son composant n’est pas inclus dans le pack : il s’installe puis s’active dans **Réglages › Assistant**, et ne sert qu’en mode **Approfondi** (profils Technicien et Administrateur, avec un modèle 4B ou 9B du catalogue).

## Mémoire de l’assistant

- **Rien n’est retenu sans un clic.** Écrire « retiens que … », « note que … », « chez nous, X veut dire Y », « qu’as-tu retenu ? », « oublie … » ou « oublie tout » est reconnu sans modèle et affiche une carte dans la conversation. Le texte reste modifiable avant de cliquer **Retenir** (ou **Ne pas retenir**). Le lien **Poser la question telle quelle** renvoie toujours le message à la recherche ordinaire.
- **Retours sous une réponse.** Sous une réponse appuyée sur des solutions, **Ça a marché**, **Ça n’a pas marché** et **Retenir…** notent un retour ou une consigne liée ou non à une source. Dans une suite de conversation, le retour s’attache à la question de départ du sujet, pas au message de relance.
- **Quatre types et leurs effets sur la recherche.** Un mot de **vocabulaire** élargit la recherche (mots et sens, jusqu’à trois termes par question) dans les deux sens ; une **solution qui a marché** remonte dans le classement ; une **solution qui n’a pas marché** est écartée pour la même question ou une question très proche (une ligne au-dessus de la réponse l’indique) ; jusqu’à trois **consignes** ou **corrections** proches s’affichent datées au-dessus de la réponse.
- **Espaces isolés et droits vérifiés.** Les souvenirs sont séparés par installation GLPI et par profil : en profil Utilisateur, chaque compte GLPI reconnu dispose de son propre espace et ne voit ni numéro de ticket ni nom d’auteur. Un souvenir lié à un ticket n’est rappelé que si ce ticket reste visible : présent dans la bibliothèque locale hors connexion, ou revérifié dans GLPI sous le périmètre courant en direct (quatre vérifications au plus par question).
- **Réglages › Assistant › Mémoire.** Permet d’activer ou de couper l’usage de la mémoire dans la conversation, de filtrer les souvenirs par texte et par type, de confirmer ou d’écarter les propositions en attente, de corriger un souvenir (jusqu’à dix anciennes versions remplacées restent consultables), d’oublier, d’exporter en texte `.txt` (explicitement signalé non chiffré) ou de tout effacer. La capacité est bornée à 500 souvenirs actifs (600 caractères par phrase, 80 caractères pour un mot et autant pour son sens).

## Garde-fous, chiffrement et oubli

- **Fichier séparé, chiffré par le compte Windows.** La mémoire réside dans `%LOCALAPPDATA%\GLPI-Pilot\memoire.sqlite`, à l’écart de la bibliothèque SQLite, des sauvegardes de démarrage, des exports `.relais` et du partage entre postes. Chaque souvenir, chaque vecteur et le sel d’oubli sont chiffrés via Windows DPAPI (`CryptProtectData`) pour le compte Windows courant ; aucun texte ni index en clair n’est écrit sur disque. Au verrouillage de la session Windows, ce qui était ouvert en mémoire vive est libéré. Un fichier chiffré par un autre compte Windows ne peut ni être lu ni complété ; **Tout effacer…** permet d’en ouvrir un neuf.
- **Filtre de secrets.** Sont refusées les phrases qui ressemblent à un mot de passe, un code secret (PIN, PUK, digicode, code d’accès), une clé privée, une clé de récupération BitLocker, une clé de produit, un jeton d’accès ou une clé API, des identifiants dans une adresse ou une commande `net use`, un numéro de carte bancaire, un IBAN ou un numéro de sécurité sociale.
- **Aucune copie de ticket ni de réponse.** La mémoire ne garde que ce qui est tapé par la personne : une phrase qui recopie un passage d’un ticket conservé de l’installation ou d’une réponse affichée est refusée.
- **Oubli en deux temps et vérifié.** Oublier un souvenir ou tout effacer affiche d’abord un aperçu de ce qui part (anciennes versions comprises), puis demande une confirmation. La suppression applique `PRAGMA secure_delete=ON`, compacte le fichier (`VACUUM`), écrase de zéros puis supprime le journal SQLite, et relit le fichier et ses journaux pour vérifier qu’aucun fragment chiffré ne reste. Seule une marque HMAC-SHA256 salée subsiste afin qu’un souvenir oublié ne revienne pas tout seul ; il ne revient que sur un clic explicite **Retenir de nouveau**. **Tout effacer…** écrase de zéros puis supprime le fichier et ses journaux.

## Assistant approfondi (à l’essai)

- **Désactivé par défaut et conditions d’activation.** Le composant facultatif OpenCode 2.4.2 (licence MIT) n’est pas distribué dans le pack. Pour l’utiliser sous Windows x64 : être en profil Technicien ou Administrateur, disposer d’un modèle local compatible (4B ou 9B du catalogue ; ni Qwen3.5-2B, qui cite sans rédiger, ni les modèles 27B marqués lents), télécharger le composant (133 Mo) ou importer son archive publiée dans **Réglages › Assistant › Assistant approfondi (à l’essai)**, cliquer **Activer**, puis choisir **Approfondi** dans **Raisonnement et calcul**. Une réinstallation ou une nouvelle version du composant redemande l’activation.
- **Périmètre.** En mode Approfondi, en direct comme sur les fiches conservées, le modèle local choisit ses lectures et appels d’outils avant d’écrire. En direct, les demandes explicites de liste, de module, d’objet ou d’action directe restent menées par le parcours habituel, tandis qu’un comptage commençant par « combien » est confié au composant.
- **Outils prêtés par l’application.** Le composant dialogue avec l’application par le protocole ACP sur ses flux standard ; toute demande de permission, d’accès fichier ou de terminal est refusée. Il n’a accès qu’à cinq outils MCP servis par l’application via un tube nommé Windows privé (`GLPI-Pilot.exe --relais-mcp`), authentifié par jeton aléatoire, limité aux processus du Job Object du composant et à la session de la question en cours :
  - `chercher_tickets` : chercher des tickets résolus proches d’un problème ;
  - `lire_ticket` : lire un ticket déjà trouvé par une recherche, rappelé par un souvenir ou nommé par la personne ou la réponse précédente ;
  - `compter_tickets` : compter les tickets, avec les dates des périodes calculées par l’application ;
  - `rappeler` : consulter la mémoire de l’assistant en lecture seule ;
  - `preparer_action` : en direct uniquement, préparer l’aperçu d’une action GLPI si et seulement si la personne l’a explicitement demandée dans son message, toujours soumis à confirmation dans l’application.
- **Gardes sur les réponses.** Le texte s’affiche par phrases entières filtrées. Toute réponse citant un numéro de ticket ni montré par un outil ni nommé par la personne est rejetée au profit du parcours habituel ; les tickets réellement cités sont renumérotés vers leurs cartes sources. Toute proposition annonçant une action non faite (ticket fermé, suivi ajouté, consigne enregistrée…) est retirée et signalée, tandis que les faits datés ou attribués d’un ticket et son statut réellement lu sont conservés. Les valeurs absentes des sources restent signalées « à vérifier », un bandeau précise quand aucun ticket n’appuie la réponse, et une modification de fiche ou de périmètre GLPI pendant la réponse l’annule.
- **Bornes, préchauffage, arrêt complet et repli.** L’application applique ses propres bornes : 90 s par question, 45 s avant le premier mot, 20 s de silence pendant l’écriture, 4 appels d’outils, 30 s par outil, 1 reprise moteur et 6 000 caractères au plus. À l’ouverture de la page Assistant en mode Approfondi, un préchauffage interruptible prépare le moteur et lit l’en-tête fixe. Le serveur de modèle dédié (`llama-server.exe`) prend la place du moteur résident habituel : un seul modèle reste en mémoire à la fois. Sous Windows, chaque processus enfant est placé dans un Job Object terminé à la fermeture de l’application, au verrouillage de la session Windows, après 5 minutes d’inactivité, avant une mise à jour, à la désactivation ou au retrait, et les dossiers temporaires sont effacés. En cas d’échec, le parcours habituel répond et le dit ; après trois échecs techniques consécutifs, le composant est suspendu jusqu’à sa relance dans **Réglages › Assistant** ou au redémarrage.

## Composant et moteur épinglés

| Composant | Taille | Empreinte SHA-256 |
| --- | ---: | --- |
| OpenCode 2.4.2 · archive `opencode-windows-x64-baseline.zip` (MIT, téléchargée à la demande) | 132 591 756 octets | `f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db` |
| OpenCode 2.4.2 · unique exécutable extrait `opencode.exe` (revérifié à chaque session) | 278 504 840 octets | `b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6` |
| `llama-server.exe` · llama.cpp b12921 (inclus dans `wad/relais/bin`) | — | `cc13947cef900ed39ef2821888b34bbd0104227232d9a33314d2c43af854e928` |
| `llama-server-impl.dll` · llama.cpp b12921 (inclus dans `wad/relais/bin`) | — | `edc0e5843ee053138edf1ccbb89778c530e7df13458a0199313730d72029e91e` |

L’exécutable vérifié est placé dans `%LOCALAPPDATA%\GLPI-Pilot\Relais\assistant\opencode-2.4.2\`. `llama-server.exe` écoute uniquement `127.0.0.1` sur un port libre avec une clé aléatoire propre au lancement (`--no-webui`, `--offline`, calcul sur processeur `-ngl 0`, contexte de 8 192 tokens). Le téléchargement du composant est reprenable ; un import hors connexion accepte l’archive exacte. Détails de distribution : [Distribution Windows de Relais](Distribuer-Relais.md#assistant-approfondi-composant-facultatif).

## Mesures

Cinq passages des quatre questions de l’essai réel sur un poste Windows équipé d’un Intel Core i5-1335U, calcul sur processeur, avec Qwen3.5-4B, le vrai composant OpenCode 2.4.2 et `llama-server.exe`, outils et tickets factices. La lecture d’un ticket nommé est mesurée sur les deux derniers passages, la mémoire sur un passage.

| Essai | Mesure |
| --- | ---: |
| Préchauffage | 45 s au premier lancement, 33 à 36 s ensuite |
| « bonjour » | premier mot 1,4 à 1,6 s · réponse 3,4 à 3,8 s |
| Question avec recherche (VPN) | premier mot 9,2 à 9,6 s · réponse 12,6 à 16,9 s |
| Lecture d’un ticket nommé | premier mot 8,2 à 8,4 s · réponse 11,5 à 11,9 s |
| Question hors sujet (météo) | refus poli en 8,3 à 8,7 s |
| Composant OpenCode | au plus 497 Mo de mémoire privée, 284 Mo de mémoire vive |
| Moteur `llama-server.exe` | au plus 1,4 Go de mémoire privée, en plus du fichier du modèle (2,6 Go) |

Après chaque passage, aucun processus ni dossier temporaire ne reste, et aucune connexion sortante n’a été relevée pendant les questions.

## Contrôles

Tous rejoués sur des données inventées et un portail synthétique ; le dernier point porte sur les exécutables réels sous Windows.

- **Mémoire (cœur et stockage)** : filtre de secrets, commandes reconnues sans modèle, refus des copies de tickets et de réponses, stockage chiffré sans index, chiffrement réel par le compte Windows (DPAPI), oubli en deux temps avec vérification d’effacement et non-retour, remise à zéro, effets sur la recherche et consignes affichées, isolement hors des sauvegardes et des exports `.relais`.
- **Mémoire (application et GLPI en direct)** : cartes de confirmation, propositions en attente, espaces Technicien et Utilisateur, vérification en direct de la visibilité des tickets et changements de droits, question posée telle quelle, retours sur une solution seule.
- **Assistant approfondi (protocole, outils et hôte)** : configuration et environnement isolés, filtres de texte (états inventés, numéros inventés, valeurs à vérifier), lignes ACP, serveur MCP et tube privé avec jeton et session, validation des paramètres et périodes d’outils, composant épinglé (téléchargement, empreinte, reprise, import, retrait), toutes les pannes mesurées, refus de toute demande hors outils, exclusivité du modèle entre moteurs, bouton Arrêter, repos, préchauffage et Job Object.
- **Assistant approfondi en direct et hors connexion** : parcours sur portail synthétique et bibliothèque locale, changement de périmètre avant et pendant la question, repli sur le parcours habituel, comptage face aux listes.
- **Écrans** : cartes de mémoire, rappels au-dessus de la réponse, boutons sous la réponse, **Réglages › Assistant › Mémoire**, carte **Assistant approfondi (à l’essai)** et bandeau de repli dans Chromium.
- **Diagnostic Windows à la demande (`assistant-approfondi-diagnostic.yml`)** : hors qualification, éprouve le vrai OpenCode 2.4.2 et le vrai `llama-server.exe` sous Windows avec blocage pare-feu vérifié par témoins, contrôle des processus restants et essai optionnel avec un modèle du catalogue.

## Limites et ce qui n’est pas mesuré

- **Seuils de rappel de la mémoire réglés sur phrases inventées.** Les seuils (0,60 / 0,52 pour une consigne, 0,72 pour une solution qui a marché, 0,86 pour une solution qui n’a pas marché) ont été calés avec bge-m3 sur des exemples inventés ; de vrais tickets diront s’il faut les ajuster.
- **Le filtre de secrets ne voit pas tout.** Il reconnaît les formulations usuelles, pas toutes les façons d’écrire un secret : la relecture de la carte avant de cliquer **Retenir** reste nécessaire.
- **Mémoire strictement locale au compte Windows.** Elle n’existe que sous Windows, ne se synchronise pas entre postes ni entre comptes Windows, et un export `.txt` depuis les réglages n’est pas chiffré.
- **Mesures de l’assistant approfondi sur quatre questions et outils factices.** La qualité des réponses et les durées sur une vraie bibliothèque, un vrai portail GLPI ou avec Qwen3.5-9B n’ont pas été mesurées.
- **Page web locale d’OpenCode 2.4.2.** Le composant ouvre sa page web sur un port local du poste sans option pour la couper dans cette version ; ses appels demandent un mot de passe.
- **Stratégies d’exécution Windows.** Si AppLocker ou WDAC interdit de lancer un exécutable placé dans le profil utilisateur (`%LOCALAPPDATA%`), le composant ne démarre pas et le parcours habituel prend le relais.
- **Banc d’essai.** Le banc d’essai interroge le parcours habituel, sans la mémoire ni l’assistant approfondi.
