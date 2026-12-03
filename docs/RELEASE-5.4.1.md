# GLPI-AIPilot 5.4.1 · Un assistant qui converse

En 5.4.0, l’assistant cherchait dans les tickets à chaque message, même pour « salut », et pouvait montrer un ticket sans rapport avec la question. La 5.4.1 lit d’abord le message : la politesse reçoit une réponse, une question sur la réponse précédente est expliquée à partir de la conversation, et seule une demande qui nomme un problème lance une recherche. L’installation ne change pas : extraire le pack **GLPI-Pilot PROD-LIGHT Windows x64** dans un nouveau dossier et ouvrir `GLPI-Pilot.exe`. Le profil, le cache, les modèles installés et le modèle choisi sont conservés.

## Converser avant de chercher

- « salut », « bonjour », « merci pour ta réponse », « ça a marché », « ça va ? », « tu es là ? », « tu fais quoi ? », « ok » ou « au revoir » reçoivent une réponse de conversation : aucune recherche, aucune source, et **Ce que j’ai fait** ne montre aucune étape de recherche.
- Avec le modèle local, la réponse est rédigée par le modèle, courte et en français, et porte la mention « Réponse du modèle local, sans consulter les tickets. ». Sans modèle, l’application répond avec un texte prévu.
- La politesse autour d’une demande est retirée avant la recherche : « salut, mon vpn ne marche plus » cherche « mon vpn ne marche plus ». « Bonjour, #42 ne s’ouvre plus, merci » garde « #42 ne s’ouvre plus ». « Pouvez-vous s’il vous plaît vérifier mon VPN ? » cherche « vérifier VPN ».
- Un message qui ne nomme rien, comme « ça ne marche pas », demande de décrire le problème : l’appareil ou le logiciel, le message affiché, depuis quand. Les sujets fréquents des fiches conservées sont proposés en exemples.

La décision se prend avant toute lecture de ticket, sans seuil ni score : des listes fermées de formules, puis les termes distinctifs du message. Les formules de politesse sont reconnues même sur une bibliothèque vide. Hors connexion, un mot présent dans plus de la moitié des tickets résolus d’une installation (au moins 20 tickets), comme un nom de site ou une signature, n’est pas un terme distinctif : il est appris des fiches conservées de cette installation. En direct, les listes fermées décident seules. Un symptôme seul, comme « panne » ou « bloqué », demande une description. En début de conversation, il suffit d’un terme distinctif pour que le message soit une recherche.

Après une réponse, un appareil ou un logiciel absent de la conversation, ou un numéro de ticket, relance toujours une recherche. Une question sur la réponse (« explique… », « comment… », « et si… ») reste une question sur la réponse si elle ne nomme rien de nouveau : « explique l’étape 2 » se répond depuis la conversation, « explique la procédure BitLocker » est cherché. « C’est quoi un certificat ? » peut nommer le mot à expliquer. Un message qui ne nomme rien de nouveau, comme « j’ai essayé, ça ne marche pas », porte sur la réponse hors connexion et revient à l’agent en direct, qui garde la conversation.

## Aucun ticket sans rapport

Un ticket n’est montré que si son titre ou le passage cité nomme le sujet de la question et au moins la moitié de ses termes précis. Quand le titre ne nomme pas le sujet, la solution et le passage qui le nomment sont cités de préférence. Si rien ne correspond, l’assistant le dit : « Aucun ticket résolu ou clos des fiches conservées ne correspond à « webcam ». » **Ce que j’ai fait** indique combien de tickets ont été écartés et pourquoi. Les mots de politesse et les mots présents dans la plupart des tickets ne suffisent jamais à rapprocher un ticket d’une question.

## Parler de la réponse

« Explique l’étape 2 », « c’est quoi un galet ? » ou « et si ça ne marche pas ? » reçoivent une réponse du modèle local tirée de la conversation, sans nouvelle recherche. Cette réponse ne cite aucun ticket et porte la mention « Conseil général du modèle local, non tiré des tickets : à vérifier avant de l’appliquer. ». Une réponse qui donne un numéro de ticket que la conversation n’a jamais montré est écartée. Sans modèle, l’assistant indique comment l’activer.

## Conseil général, sur demande

Quand aucune solution n’est documentée ou qu’aucun ticket ne correspond, la suggestion **Demander un conseil général** propose des vérifications générales et prudentes rédigées par le modèle local. Ce conseil n’est jamais donné sans ce clic. Il porte la même mention, ne cite rien et ne prépare aucune action dans GLPI.

## Ce qui ne change pas

- Le profil Utilisateur garde ses droits et ses garde-fous : le modèle peut répondre à sa politesse, mais ni l’explication ni le conseil général ne sont rédigés par le modèle pour lui. Le vocabulaire appris des fiches du service ne change pas la lecture de ses messages.
- La conversation ne quitte pas le poste. La fin du fil, 1 500 caractères au plus, n’est transmise qu’au moteur local, qui garde le modèle chargé et ne relit qu’une fois la partie constante des demandes de conversation.

## Qwen 3.8

**Réglages › Assistant** indique la génération Qwen de chaque modèle. Les Qwen 3.5 restent la gamme rapide, conseillée selon la mémoire du poste.

- **Ternary-Bonsai-2.5-27B · Q2_0** est proposé à titre d’essai sur un poste de 16 Go : trop lent pour converser, plusieurs minutes par réponse. PrismML le publie sous licence Apache 2.0 et déclare Qwen3.8-27B comme modèle de base. Ses poids ternaires tiennent dans un fichier de 7 673 194 848 octets, téléchargé à la révision `28a7093cc25bc151cc2b284c5570f12ce343fdcf` et vérifié par son empreinte SHA-256 `84496171ca79d4d33fb45612a2afd8303ec494baf916281023b7dc9cb3b3b9fa`. Ce fichier demande llama.cpp b11556 ou plus récent ; le moteur livré est en b12921. Sur le runner Windows de la CI (4 processeurs logiques), il lit 3,7 tokens par seconde et en génère 2,5 ; le plan d’une question y prend environ 3 min 40 s et « salut » 91 s. Le moteur résident y a occupé 7,4 Gio au plus. Sa réflexion reste coupée, il n’est jamais conseillé et sa ligne porte la mention **Lent**.
- **Qwen3.8-27B · UD-IQ3_XXS** reste le choix expert d’un poste de 32 Go, jamais conseillé d’office.
- Une génération des deux modèles 27B peut durer 12 minutes. Les autres modèles gardent leur limite de 4 minutes.
- Une mémoire vive qui n’a pas été mesurée porte la mention « estimation ».

## Contrôles

- Bibliothèque synthétique de tickets inventés, dont certains contiennent « salut », « bonjour » ou « merci » : la politesse ne trouve aucun ticket, la demande qui suit une salutation est cherchée sans elle, un ticket sans rapport n’est jamais montré, une question sur la réponse ne relance pas la recherche, le conseil général est marqué et sans citation.
- Agent en direct avec un modèle scripté : « salut », « merci » et une question sur la réponse n’appellent pas GLPI ; le profil Utilisateur n’obtient ni explication ni conseil rédigés par le modèle.
- Interface : salutation, demande de description, aucun ticket correspondant, question sur la réponse, conseil général, générations et mention **Lent** dans **Réglages › Assistant**, rejoués dans un navigateur avec des données fictives.
- Sur le runner Windows de la CI, avec les vrais poids de Qwen3.5-2B : « salut » reçoit une réponse de conversation, sans ticket ni source, et sa durée est écrite dans le journal. Les vrais poids du Ternary-Bonsai-2.5-27B y ont été essayés à part : plan JSON par le processus court puis par le moteur résident, synthèse avec citation exacte et « salut » par le moteur résident.

## Limites et ce qui n’est pas mesuré

- La recherche reste une recherche par mots : une question qui reformule le problème sans reprendre les mots du ticket peut ne rien trouver.
- Les listes fermées ne connaissent pas toutes les tournures : une formule de politesse absente des listes est encore cherchée comme une demande, et une question sur la réponse qui nomme un mot nouveau relance une recherche.
- La pertinence sur un historique réel : vocabulaire et formules propres à chaque équipe.
- La qualité des réponses du modèle local à une question sur la réponse ou à une demande de conseil, au-delà de leur forme et de leur mention.
- La vitesse et la mémoire des modèles Qwen 3.8 sur un portable : le Bonsai n’a tourné que sur le runner de la CI, le Qwen3.8-27B n’a pas été essayé.
