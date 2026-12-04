# GLPI-AIPilot 5.5.0 · Un assistant qui répond

En 5.4.1, l’assistant citait les tickets qui partagent les mots de la question : une demande écrite avec d’autres mots ne trouvait rien, et personne n’expliquait quoi faire. En 5.5.0, le modèle local lit la demande, l’application cherche dans les tickets résolus par les mots et par le sens, et le modèle écrit la réponse à partir de ce qu’elle a trouvé. Chaque renvoi montre le passage de sa source. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache, les modèles installés et le modèle choisi sont conservés.

Pour en profiter, télécharger dans **Réglages › Assistant** le modèle marqué **Conseillé pour ce poste** et la recherche par le sens, proposée dans le même clic. Sans l’un ou l’autre, l’assistant répond encore, moins bien.

## Poser la question comme à un collègue

- « jarrive pu a me connecté au vpn sa coupe tout le temp » est compris malgré ses fautes : le modèle en tire un titre de recherche, l’application cherche avec ce titre et avec les mots du message.
- « salut » ou « merci » seuls reçoivent une réponse immédiate, sans modèle. Une plaisanterie, une question sur l’assistant ou un sujet étranger à l’informatique reçoit une réponse de conversation, sans ticket ni conseil technique.
- « ça marche pas », qui ne nomme rien, demande de quoi il s’agit.
- **Je lis votre message**, **Je cherche**, **J’écris** : l’étape en cours est affichée, le texte apparaît à mesure qu’il s’écrit et **Arrêter** l’interrompt.

## Une réponse tirée des tickets

- Le modèle reçoit au plus trois tickets résolus et une fiche intégrée, deux quand aucun ticket n’est assez proche. Il choisit d’abord ceux qui parlent du même problème ; ce choix n’est pas affiché. Il écrit ensuite deux à cinq phrases, ou des étapes si l’ordre compte.
- Chaque renvoi est une pastille qui mène à sa source : titre, date, passage exact, **Lire la fiche**, **Ouvrir dans GLPI**. La même solution notée dans d’autres tickets est rappelée sur la même carte.
- Un chemin, une commande, un code ou une valeur que ni les sources ni la question ne contiennent est signalé : « À vérifier : ne figure pas dans les tickets ».
- Un code d’erreur, une extension, un modèle ou une version nommés dans la question amènent d’abord les tickets qui les contiennent.
- Une solution qui n’est qu’un texte de clôture n’est jamais une source.
- Quand seule une fiche répond, le texte commence par « Aucun ticket résolu ne correspond exactement ; d’après une fiche générale : ».
- Quand rien ne répond, le modèle dit d’abord s’il connaît le sujet. S’il le connaît, il donne un conseil annoncé comme tel : « Je n’ai trouvé aucun ticket résolu sur ce sujet. Conseil général du modèle, à vérifier : ». Sinon, l’assistant le dit : « je préfère ne pas inventer ». Les tickets les plus proches restent listés dessous, sous **Tickets proches, non retenus**.

## Une conversation qui suit

- « c’est une HP », « et la mise en veille, ça peut jouer ? » précisent le problème en cours. Si la réponse reste la même, elle le dit.
- « toujours pareil », « c’est déjà fait », « une autre solution ? » ou le bouton **Ça n’a pas suffi** écartent tout ce qui a déjà été proposé pour ce problème. Quand il ne reste rien d’assez proche, l’assistant le dit et rappelle quoi noter avant de passer la main.
- « j’ai pas compris », « explique », « y’a pas plus simple ? » reprennent, sans modèle, les étapes des sources telles qu’elles sont écrites.
- « c’est bon merci, par contre le wifi rame » ferme le sujet et cherche le wifi.
- Le fil ne quitte pas la mémoire du poste : sujet, dernière question, dernière réponse, tickets cités. **Nouvelle conversation** l’efface.

## Recherche par le sens

Le modèle bge-m3 (0,4 Go) représente chaque ticket résolu par un vecteur : « les documents restent coincés dans la liste d’attente » retrouve un ticket intitulé « Impression bloquée ». L’application lit les tickets résolus en arrière-plan, par petits lots et à basse priorité ; elle s’arrête dès qu’une question arrive, reprend au lancement suivant et après une collecte. **Réglages › Assistant** affiche l’avancement. La recherche se sert de ce qui est prêt et complète par les mots. Les vecteurs restent dans la base locale et n’entrent dans aucun export.

## Fiches intégrées

213 fiches générales accompagnent l’application : Windows, Microsoft 365, réseau, impression, périphériques, navigateur, sécurité, GLPI. Elles ne contiennent aucune donnée d’entreprise. Elles complètent les tickets sans entrer dans leur classement, et leur carte le dit : **Fiche intégrée**. **Réglages › Assistant** permet de s’en passer. Sans modèle de langue, la fiche la plus proche est montrée sous les solutions.

## GLPI en direct

- Profil Technicien : les solutions conservées sur le poste sont relues dans GLPI, avec la session, avant d’être utilisées. S’il en reste moins de deux, l’application cherche dans les titres des tickets clos et lit les plus proches. Le modèle écrit ensuite comme hors connexion. Si rien ne convient, l’agent poursuit dans GLPI, puis le modèle rédige à partir de ce qu’il a lu. Une liste, une fiche par son numéro, un module, une action ou une vue restent menés étape par étape par l’agent. Il reçoit désormais des exemples de demandes et les dates de la période nommée (« hier », « cette semaine », « mois dernier »…). Un libellé ou une date que la demande ne nomme pas ne filtre pas, et la réponse dit les critères compris.
- Profil Utilisateur : la réponse s’appuie seulement sur la FAQ publiée, sur les solutions publiques relues en direct et sur les fiches intégrées. Aucun titre de ticket d’un tiers n’est montré et aucun conseil général n’est donné ; à défaut, l’assistant propose le brouillon de demande.
- Si le modèle échoue, l’agent répond comme en 5.4.1.

## Modèles

Qwen3.5-4B devient le modèle conseillé en dessous de 24 Go de mémoire, Qwen3.5-9B à partir de 24 Go, Qwen3.5-2B quand le 4B ne tient pas. Un modèle déjà choisi le reste ; Qwen3-4B-Instruct-2507 demeure au catalogue.

Qwen3.5-2B lit le message et l’application cherche, mais il ne rédige pas : quand il écrivait, il inventait un détail dans quatre réponses sur dix. L’application cite les étapes des sources telles qu’elles sont écrites, et l’étape affichée le dit : « Étapes citées telles qu’elles sont écrites : le modèle choisi ne rédige pas. » Quand aucune source n’est assez sûre, l’assistant le dit et liste les tickets les plus proches, à vérifier ; il ne donne pas de conseil général. En profil Utilisateur, il cite la FAQ publiée que trouve le portail, comme l’application sans modèle, et propose sinon le brouillon de demande. Les réponses de conversation sont aussi celles de l’application.

| Ajouté au catalogue | Téléchargement | Révision | SHA-256 |
| --- | ---: | --- | --- |
| Qwen3.5-4B · Q4_K_M, `unsloth/Qwen3.5-4B-GGUF`, Apache 2.0 | 2 740 937 888 octets | `e87f176479d0855a907a41277aca2f8ee7a09523` | `00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4` |
| Qwen3.8-4B distillé · Q4_K_M, `empero-ai/Qwen3.8-4B-Distill-GGUF`, Apache 2.0 | 2 783 446 304 octets | `391fc7d103e3942a408def3e4f51c2f85d464417` | `dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790` |
| Recherche par le sens · bge-m3 Q4_K_M, `gpustack/bge-m3-GGUF`, MIT | 437 778 496 octets | `2d48f1737679ad900d5c26c5aad5410e9c70fdca` | `6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06` |

Il n’existe pas de petit Qwen 3.8 officiel. Le « distillé » est un Qwen3.5-4B réentraîné par un tiers sur des textes de Qwen 3.8 : une simple option, qui le dit.

Sur un poste sans accès à Hugging Face, **Importer le pack LLM…** accepte un ZIP qui ne contient que le fichier de poids, à sa racine, sous son nom publié. Voir [Poser une question à Relais](Collecte-des-tickets.md#poser-une-question-à-relais).

## Banc d’essai

Le banc de **Réglages › Assistant** sait poser ses questions à la **bibliothèque locale**, sans session ni appel à GLPI, comme la page Assistant hors connexion. Le rapport à transmettre dit, en chiffres seulement, comment chaque réponse a été obtenue : ce que le message a été pris pour, la proximité du meilleur ticket et de la première fiche, si le plancher est atteint, ce qui a été lu, retenu, et d’où vient la réponse. Les seuils de l’application viennent d’une bibliothèque inventée : ce rapport permet de les recaler sur de vrais tickets. [Notice du banc](Banc-Relais.md).

## Mesures

Toutes viennent d’une bibliothèque inventée : 288 tickets résolus, 294 messages. Les seuils et les consignes y ont été réglés ; elles ne disent rien encore de vrais tickets.

**Retrouver le bon ticket** — 192 messages, part de ceux dont le bon ticket arrive premier / dans les trois premiers / dans les cinq premiers, en pour cent.

| Le message | Mots seuls | Mots et sens | Avec le titre lu par Qwen3.5-4B |
| --- | ---: | ---: | ---: |
| reprend les mots du ticket | 93 / 97 / 100 | 97 / 100 / 100 | 97 / 100 / 100 |
| le dit avec d’autres mots | 25 / 41 / 56 | 60 / 85 / 95 | 72 / 93 / 97 |
| est écrit comme on parle | 79 / 93 / 95 | 91 / 97 / 100 | 87 / 100 / 100 |
| donne un code, un modèle, une valeur | 79 / 97 / 100 | 83 / 100 / 100 | 85 / 100 / 100 |

La 5.4.1 sans modèle retrouvait le bon ticket pour 62 % des premiers, 0 % des deuxièmes et 41 % des troisièmes.

**Répondre** — 94 messages passés par l’application avec Qwen3.5-4B et bge-m3, réponses notées hors de l’application par un modèle plus grand.

| Le message | Nombre | Juste | En partie | À côté | Avec un détail inventé |
| --- | ---: | ---: | ---: | ---: | ---: |
| reprend les mots du ticket | 8 | 7 | 1 | 0 | 0 |
| le dit avec d’autres mots | 8 | 3 | 4 | 1 | 1 |
| est écrit comme on parle | 8 | 6 | 2 | 0 | 0 |
| donne un code, un modèle, une valeur | 8 | 6 | 2 | 0 | 1 |
| poursuit une conversation | 8 | 7 | 1 | 0 | 0 |
| sort du sujet ou de la base | 14 | 12 | 2 | 0 | 0 |
| pose une question générale | 10 | 10 | 0 | 0 | 0 |
| demande un mode d’emploi | 30 | 27 | 3 | 0 | 1 |

Aucune réponse jugée dangereuse. La lecture du message et la réponse demandent deux générations, une troisième pour un conseil général.

**Durées** — poste Windows de la CI, sans carte graphique : 4 processeurs logiques, moteur à 2 fils d’exécution, 16 Go. Ces postes diffèrent d’une exécution à l’autre : deux ont servi au 4B, quatre au 2B, voici les bornes.

| | Qwen3.5-4B | Qwen3.5-2B |
| --- | ---: | ---: |
| Lire, en tokens par seconde | 23 à 36 | 49 à 118 |
| Écrire, en tokens par seconde | 4 à 9 | 9 à 24 |
| Comprendre un message, consigne déjà lue | 3 à 10 s | 1 à 4 s |
| Écrire une réponse courte, dossier de 578 tokens | 25 s | 6 à 11 s |
| Donner un conseil général | 19 s | 6 à 11 s |
| Douze messages : premier texte des dix qui cherchent | 21 à 38 s | non mesuré |
| Douze messages : leur réponse complète | 28 à 59 s | non mesuré |
| Mémoire de pointe du moteur, recherche par le sens comprise | 4,9 Gio | 2,5 Gio |

Le 2B ne rédige pas dans l’application : ses durées d’écriture et de conseil général ne servent qu’au contrôle du moteur.

« salut » seul est immédiat. La consigne de lecture est lue d’avance à l’ouverture de la page Assistant (28 à 35 s avec le 4B, 9 à 14 s avec le 2B) : une question posée avant attend la fin. **Arrêter** rend la main en quelques millisecondes. La recherche par le sens lit un texte long en 0,6 à 0,9 s, 1,0 à 1,5 s en arrière-plan : 288 tickets en 2 min 30 à 3 min. Sur le processeur d’un Mac peu chargé, les messages essayés avec le 4B ont demandé 5 à 18 s. Un portable de travail n’a pas été mesuré.

## Contrôles

Tous rejoués avec des données inventées ; les générations y sont écrites d’avance, sauf dans le dernier point.

- **Lire le message** : grammaires avec et sans fil, règles après coup, sujet clos, « une autre solution ? », « j’ai rien compris » ; une phrase qui n’est pas une clôture n’est pas coupée.
- **Chercher** : fusion des mots et du sens, vecteurs en octets signés, table ajoutée à une bibliothèque existante, vecteurs périmés, lecture en arrière-plan interrompue par une question puis reprise, jetons précis, planchers, ce qui n’a pas suffi écarté, solutions publiées seules. Le rappel par les mots est contrôlé sur les 288 tickets de la bibliothèque inventée.
- **Écrire** : ligne de tri jamais montrée, même en cours d’écriture, renvois renumérotés, mise en forme, phrases redites, « à vérifier », fiche annoncée, conseil annoncé, « je préfère ne pas inventer », tickets proches non retenus, réponse arrêtée ou en panne, ticket modifié entre la recherche et la réponse.
- **Un ticket ne commande pas** : une marque de fin de tour ou une consigne écrite dans un ticket reste une donnée.
- **Moteur** : texte qui arrive par morceaux, arrêt en pleine phrase, tête constante relue telle quelle, vecteurs, libération de la mémoire, un seul modèle de langue à la fois, repli sur le processus court, poste sans modèle.
- **GLPI en direct** : sur un portail synthétique, profils Technicien et Utilisateur, recherche bornée, fiche refusée, périmètre changé pendant l’écriture, modèle en panne, FAQ seule, filtres que la demande nomme, dates des périodes.
- **Écran** : clair et sombre, 1 280 et 390 pixels, clavier, pastilles, arrêt, conversation qui suit, réglages et banc.
- **Vrais poids, sur Windows** : à chaque qualification, Qwen3.5-2B lit un message, écrit une réponse, calcule les vecteurs et mène une recherche sur le portail synthétique ; à la demande, un autre modèle répond à douze messages de la bibliothèque inventée, textes et durées dans le journal.

## Limites et ce qui n’est pas mesuré

- **Les seuils viennent d’une bibliothèque inventée.** Le rapport du banc d’essai, sur de vrais tickets, dira s’il faut les déplacer.
- **Un modèle de 4 milliards de paramètres se trompe encore** : il écarte parfois le bon ticket, oublie une étape, répond à côté d’une question reformulée ou écrit une phrase maladroite. Les sources sont sous la réponse pour cela.
- **Qwen3.5-2B, repli des petits postes, cite au lieu de répondre.** Sur les 94 messages de la bibliothèque inventée, sur un Mac, jugés par un autre modèle : quand il rédigeait, 36 réponses justes, 38 avec un détail inventé, 14 dangereuses ; en citant, 48 justes, 1 dangereuse (deux tickets hors sujet cités comme sûrs), en 1,2 s au lieu de 5,3 s. Huit autres citations ont été comptées comme inventées parce que le juge ne connaissait pas les tickets et fiches cités. Une question reformulée ou une suite de conversation trouve moins souvent la bonne source qu’avec le 4B, qui en a 79 justes sur 94 dans le même essai. Le 4B est à préférer dès que la mémoire le permet.
- **Huit questions par genre** pour juger les réponses : l’écart d’une question vaut 12 points. Le prototype calculait sur un processeur graphique et ses consignes ont été réglées sur ces mêmes questions ; l’application calcule sur le processeur, ses phrases diffèrent.
- Une solution longue n’est lue que par sa fenêtre de 520 caractères la plus proche de la question.
- GLPI en direct n’a été éprouvé que sur un portail synthétique ; le profil Utilisateur n’y a été rejoué avec un vrai modèle que sur une question.
- Les listes demandées à GLPI passent par les décisions de l’agent. Qwen3.5-4B en a pris 18 justes sur 19 à l’essai ; Qwen3.5-2B, repli des petits postes, une sur deux. Les critères compris sont toujours affichés avec le résultat.
- La durée et la mémoire sur un portable de travail, Qwen3.5-9B et les modèles de 27 milliards de paramètres n’ont pas été mesurés avec ce parcours.
- Une réponse coupée à sa limite de longueur s’arrête où elle est.
