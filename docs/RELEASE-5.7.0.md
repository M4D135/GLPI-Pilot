# GLPI-AIPilot 5.7.0 · BGE, OpenCode et documents dans l’assistant

## Un parcours commun avec le modèle local

Les versions précédentes présentaient BGE comme une ligne du catalogue de modèles et OpenCode comme un composant « approfondi » activable à part. OpenCode pouvait afficher **Activé** sans intervenir en mode Équilibré ou Rapide. La conversation ne permettait pas de savoir si une recherche avait réellement comparé les sources avec BGE.

La 5.7.0 présente les trois rôles ensemble dans **Assistant** et **Réglages › Assistant** :

| Composant | Rôle |
| --- | --- |
| **BGE-M3** | Retrouver et classer les tickets, documents, fiches et souvenirs par proximité de sens, en complément des mots. |
| **OpenCode** | Choisir les recherches et les lectures utiles avec le modèle parmi les outils autorisés par l’application. |
| **Modèle local** | Rédiger la réponse à partir des sources retenues. |

Les cartes **BGE · Recherche par le sens** et **OpenCode · Recherche et lecture** sont placées auprès du modèle. Chaque composant conserve ses commandes d’installation, d’import et de réparation ; les messages de téléchargement restent auprès du composant concerné.

## OpenCode utilisé dans les trois modes

Avec un modèle compatible installé et OpenCode activé, les questions prises en charge peuvent passer par OpenCode en **Rapide**, **Équilibré** et **Approfondi**, en direct et sur les fiches conservées. Il n’est plus nécessaire de sélectionner Approfondi pour utiliser le composant déjà activé.

Les listes, commandes natives, aperçus et confirmations conservent leurs parcours vérifiés. Les salutations et les commandes de mémoire qui n’ont besoin d’aucune recherche ne déclenchent pas de travail artificiel pour allumer un indicateur. OpenCode reste réservé aux profils Technicien et Administrateur et aux modèles compatibles du catalogue : les modèles qui citent seulement et ceux marqués lents ne lui sont pas prêtés.

Le tour OpenCode est borné, après démarrage des processus, à deux appels d’outil et 60 secondes en Rapide, quatre appels et 90 secondes en Équilibré ou Approfondi. Les délais de démarrage, d’inactivité et d’annulation restent contrôlés séparément. Ces limites ne constituent pas une promesse de temps de réponse sur un poste donné. Une panne ou une limite provoque un repli explicite sur le parcours habituel ; **Arrêter** interrompt la question.

Une question arrivée pendant le démarrage du modèle récupère ce démarrage sans attendre la prélecture facultative. Des événements sans progression réelle ne prolongent plus le délai d’inactivité ; le délai total et l’annulation restent vérifiés même si le composant émet continuellement des messages. Les mesures du diagnostic incluent l’attente avant la prise en charge de la question.

L’activation reste un choix du poste. La mise à jour conserve ce choix et ne télécharge aucun composant à l’insu de la personne.

## Un bilan fondé sur le travail réellement effectué

Chaque question possède son propre suivi BGE et OpenCode, affiché pendant le travail et conservé avec la réponse. Les états de la réponse sont distincts de la disponibilité des composants affichée au-dessus de la conversation.

- **BGE utilisé** signifie qu’une comparaison par le sens a effectivement été faite avec des tickets, documents, fiches ou souvenirs. La seule production du vecteur de la question ne suffit pas. Les compteurs distinguent les types de sources comparées ; une panne ultérieure reste signalée même si BGE avait déjà servi.
- **OpenCode utilisé** signifie que sa réponse a été acceptée. Les lectures en cours et les appels d’outil sont visibles. S’il laisse la réponse au parcours habituel, le bilan dit **Repli**, avec la raison.
- **Non sollicité** explique qu’un composant n’a pas servi à cette question. **Interrompu** s’applique au travail encore en cours lors de l’arrêt. Le travail déjà effectué n’est pas effacé de ce bilan.
- Un événement d’une ancienne question ne modifie pas le bilan de la question courante. Une nouvelle conversation ne reprend pas les indicateurs de la précédente.

Le banc d’essai utilise le même routage et conserve le bilan des composants sans ajouter de contenu de ticket au rapport qui n’en exporte pas. Les mesures explicites du moteur natif qui ne correspondent pas au serveur OpenCode restent identifiées.

## Indexation BGE lisible et progressive

Les réglages et la conversation indiquent les tickets prêts et le total connu, avec un état de préparation, de lecture en arrière-plan, de pause, de disponibilité partielle ou d’échec. La préparation se poursuit par lots et s’interrompt quand une question arrive. Une question utilise les sources déjà prêtes ; elle ne lance pas une collecte générale ni une attente de tout l’historique.

Si les poids, le moteur ou l’index nécessaire manquent, la recherche peut continuer par les mots et le bilan de la réponse le précise. Les vecteurs restent dans la base du poste, séparés des exports, et les vérifications d’installation, de visibilité et de fraîcheur des tickets continuent de s’appliquer.

## Bibliothèque documentaire locale

**Assistant › Documents** et **Réglages › Assistant › Documents** acceptent les fichiers **DOCX, PDF, MD, TXT et XLSX**, avec import de plusieurs fichiers, consultation du texte original, activation par document, préparation, arrêt, reprise et retrait.

Le modèle local analyse le contenu par lots et relève des informations accompagnées d’extraits vérifiés. L’extrait affiché est repris du document original, même si le modèle a changé les espaces ou le type d’apostrophe ; les mots et les valeurs doivent correspondre. BGE indexe les passages originaux pour la recherche par le sens. L’analyse et l’indexation possèdent chacune leur état et leur progression ; une erreur de l’une n’efface pas le texte importé. Une question interrompt la préparation en cours, qui reprend après elle.

La conversation peut utiliser les documents seuls sans collecte GLPI préalable. OpenCode dispose d’outils autorisés pour les chercher et les lire ; une réponse peut mêler tickets, fiches intégrées et documents. Les sources documentaires ouvrent le passage exact avec son nom de fichier et sa localisation. Un document désactivé ou retiré est exclu des recherches et ne peut pas demeurer une citation valide après un changement intervenu pendant la rédaction.

Les documents appartiennent à l’espace technique de ce poste. Ils ne sont pas exposés au profil Utilisateur, ni ajoutés aux exports et à la synchronisation des tickets. Les PDF sans texte nécessitent un OCR préalable ; les classeurs utilisent leurs valeurs enregistrées sans exécuter de formule ou de connexion. Les limites de taille et de capacité sont explicites. [Guide des documents](Documents-assistant.md).

## Contrôles

Les contrôles portent sur le routage des trois modes, les parcours en direct et sur la bibliothèque, les replis, l’arrêt, les changements de session, les limites d’outils et la séparation des questions. Les essais BGE parcourent les recherches normales et les outils MCP, avec des vecteurs connus, un index absent, une panne et une interruption. Ils distinguent calcul d’un vecteur et comparaison effective.

Les écrans sont exercés dans Chromium avec des réponses synthétiques, sur une fenêtre de bureau et une fenêtre étroite. Ils vérifient les états des composants, les messages d’installation, les événements retardés et le profil Utilisateur. La qualification Windows complète reste requise avant la publication du pack ; elle éprouve également les processus locaux, le modèle et BGE réels, la collecte, la mise à jour et les autres parcours de l’application. Le diagnostic OpenCode avec son exécutable épinglé reste un contrôle complémentaire distinct.

Les documents sont éprouvés avec des fichiers générés dans chacun des cinq formats, les reprises et l’annulation de préparation, le contrôle des extraits, les citations locales et en direct, les outils OpenCode et les droits des profils. Un essai avec les modèles réels vérifie aussi l’analyse documentaire et les embeddings BGE sur un document synthétique.

Ces contrôles ne mesurent pas la qualité des réponses sur les tickets privés d’une organisation ni les performances du poste de chaque personne.
