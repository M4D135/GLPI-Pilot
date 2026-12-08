# Documents dans l’assistant

La bibliothèque documentaire de GLPI Pilot 5.7.0 permet aux profils **Technicien** et **Administrateur** de joindre leurs procédures, notices et tableaux à la recherche de l’assistant. Elle fonctionne sur ce poste, y compris sans collecte GLPI préalable.

## Ajouter et préparer des documents

Dans **Assistant**, ouvrir **Documents**, ou rejoindre **Réglages › Assistant › Documents**. Cliquer sur **Importer des documents…** et choisir un ou plusieurs fichiers.

| Format | Contenu lu et repères conservés |
| --- | --- |
| PDF | Texte extractible, avec numéro de page. |
| DOCX | Paragraphes et tableaux du document Word, avec repères dans le document. |
| MD / Markdown | Texte, titres et listes, avec numéros de lignes. Les liens ne sont pas téléchargés. |
| TXT | Texte, avec numéros de lignes. UTF-8 et encodages Unicode avec marque sont reconnus ; une lecture Windows-1252 est signalée. |
| XLSX | Feuilles, cellules et valeurs enregistrées, avec nom de feuille et références des cellules. |

Le fichier est lu et copié dans la bibliothèque du poste. Les passages d’origine deviennent consultables dès la fin de cet import. Un même fichier réimporté à l’identique est reconnu ; il ne crée pas une seconde copie.

La préparation comporte deux étapes distinctes :

1. **Analyse locale** : le modèle lit les passages par lots et relève les informations utiles avec des extraits d’origine. Les extraits sont vérifiés avant de conserver l’analyse. Celle-ci est une synthèse générée, consultable séparément du texte original.
2. **BGE** : le modèle de recherche calcule les vecteurs des passages originaux. Les passages déjà indexés peuvent servir sans attendre la préparation de tout le document.

La carte de chaque document présente les deux états et leurs compteurs. Un modèle de langage absent empêche l’analyse ; BGE absent empêche l’indexation par le sens. Dans les deux cas, le texte importé reste consultable et la recherche par les mots reste disponible. Après installation des composants, cliquer sur **Préparer**.

## Poser une question et vérifier une réponse

Laisser **Chercher dans les documents** activé et cocher **Utiliser** pour les documents concernés. Une conversation hors connexion peut utiliser les documents seuls, même quand aucune installation GLPI ni aucun ticket n’est encore conservé.

Exemples :

- « Quelle procédure suivre pour réinitialiser ce terminal ? »
- « Quelle est la limite de remboursement indiquée dans le guide RH ? »
- « Quel montant est enregistré pour cette ligne du tableau ? »

L’assistant cherche parmi les passages d’origine par les mots et par le sens. Lorsqu’OpenCode est activé avec un modèle compatible, ses outils autorisés peuvent chercher et lire ces documents. Le bilan de la réponse indique les comparaisons BGE réellement effectuées.

Une source documentaire porte le nom du fichier et son emplacement : page, paragraphe, lignes ou feuille/cellules. L’ouvrir affiche le passage original dans l’application. La synthèse issue de l’analyse n’est jamais utilisée comme une preuve à la place du document. Si un document lu est retiré ou désactivé pendant la rédaction, la réponse ne peut pas conserver sa citation comme une source actuelle.

La recherche retient des passages pertinents et bornés. Elle n’est pas un moteur de calcul de classeur : elle ne recalcule pas les formules et ne garantit pas une somme exhaustive sur des milliers de lignes.

## Arrêt, reprise et priorité aux questions

La préparation fonctionne en arrière-plan. Une question met le travail documentaire en pause et interrompt une génération encore en cours ; le lot inachevé reprend ensuite. **Arrêter la préparation** conserve les passages, analyses et lots BGE déjà terminés. **Reprendre la préparation** continue à partir de ces éléments.

Le verrouillage de Windows et le passage au profil Utilisateur suspendent également ce travail. Changer de modèle ou importer un autre pack moteur arrête la préparation ; relancer ensuite **Préparer** avec le modèle choisi. La fermeture de l’application attend l’arrêt des tâches locales.

Une analyse trop longue ou non vérifiable possède un état d’échec explicite. Elle ne fait pas disparaître le document. L’indexation BGE des passages originaux peut rester utilisable indépendamment de cette analyse.

## Retirer un document

Décocher **Utiliser** exclut le document des prochaines recherches en conservant son contenu pour consultation. **Retirer…** supprime sa copie locale, ses passages, son analyse et ses vecteurs de la bibliothèque de l’assistant. Le fichier choisi à l’origine, hors de cette bibliothèque, reste à son emplacement.

Ces documents ne sont pas présentés au profil Utilisateur et ne sont pas ajoutés aux exports de tickets ni à leur synchronisation. Ils restent dans le dossier de données du compte Windows, dans une base documentaire séparée. Ils ne sont jamais incorporés au ZIP public de l’application.

## Limites de lecture

- Un import accepte au plus **40 fichiers**, chacun de **50 Mio** au maximum.
- La bibliothèque accepte jusqu’à **400 documents**, **1 Gio de fichiers sources** et **32 768 passages** au total.
- Un document accepte jusqu’à **4 millions de caractères** et **10 000 passages** ; les PDF sont limités à **1 000 pages**, les classeurs à **100 feuilles**.
- Les fichiers Office doivent rester sous **128 Mio décompressés**. Les lectures PDF possèdent aussi des limites de taille, de profondeur et de durée.
- Un PDF constitué d’images nécessite une reconnaissance de texte préalable. Aucun OCR n’est exécuté automatiquement. Les pages sans texte extractible sont signalées.
- Une cellule contenant une formule est lue à partir de sa valeur enregistrée. Une formule sans valeur enregistrée est signalée ; aucune valeur n’est inventée. Les macros, connexions et liens externes ne sont pas exécutés.
- Les fichiers chiffrés ou protégés sans texte accessible sont refusés avec une explication.

Les limites déclenchent un refus explicite de l’import concerné ; elles ne rendent pas un document partiellement lu « complet ». Répartir un fichier trop grand en plusieurs fichiers reste possible, dans la capacité totale de la bibliothèque.
