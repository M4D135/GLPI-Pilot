# Essai local de GLPI-Pilot sur le HP EliteBook X Flip G2i

Parcours hors connexion pour Windows 11 x64, Core Ultra 5, 32 Go, graphique Intel et NPU. Le guide et le [lot qualité](LOT-QUALITE-20261215.md) décrivent la révision `d70cdf0`. La mise en service reste **à vérifier sur le poste**. Relever la révision réelle du pack avant de comparer les essais.

## 1. Séparer l’essai du travail courant

1. Fermer GLPI-Pilot. Ouvrir une session Windows ordinaire **réservée à l’essai**, habilitée pour le profil Technicien. Vérifier que `%LOCALAPPDATA%\GLPI-Pilot` y est absent avant de commencer. S’il existe, le laisser intact et utiliser un compte vierge. Deux dossiers d’exécutables sous un même compte partagent les données, réglages et sauvegardes. Une seconde ouverture peut simplement rappeler la fenêtre existante.
2. Depuis un support local, extraire le **ZIP privé PROD Windows x64** approuvé pour la révision à essayer. Placer `GLPI-Pilot.exe` et tout son dossier `wad` côte à côte dans le nouveau dossier `%LOCALAPPDATA%\GLPI-Pilot-Essai-W5`. Ne rien superposer à une installation existante. Comparer la provenance et l’empreinte du ZIP au bordereau de livraison. Vérifier la révision dans `source_commit` de `wad\version.json`. Le vérificateur de poste ne valide pas l’archive.
3. Lancer uniquement cet EXE à la demande, sans argument, après les contrôles ci-dessous. Ne créer ni service, ni tâche planifiée, ni lancement automatique, ni écoute réseau, ni règle de pare-feu. Ne pas lancer `llama-server.exe`. Le moteur résident relance l’EXE et communique par ses flux standard. WebView2 utilise les fichiers locaux. Désactiver OpenCode à l’étape 3 avant toute question. Son serveur de modèle, s’il démarre, utilise la boucle locale. L’absence d’écoute exposée et de nouvelle tâche ou service est **à vérifier sur le poste** avant et pendant l’essai, par comparaison dans le Moniteur de ressources, les Services et le Planificateur de tâches.

## 2. Contrôler le poste et déposer les poids

Copier [le vérificateur](../../build-tools/verifier-poste.ps1) séparément du ZIP, dans un sous-dossier local `build-tools`. Depuis le dossier local qui contient `build-tools`, ouvrir Windows PowerShell 64 bits sans élévation. Exécuter la première commande avant la copie des poids. À ce stade, Qwen4 et le reclasseur peuvent manquer. Le pack PROD doit déjà contenir BGE-M3. Le script lit les informations locales et affiche ses constats dans la console. Il n’installe rien, ne lance aucun moteur, ne modifie aucun réglage et n’ouvre aucun port. Pour lire les fichiers, il exige un chemin absolu sur disque fixe et écarte les liens, les jonctions et les fichiers signalés hors ligne ou à rappeler. Pour un autre emplacement, ajouter `-Pack 'D:\Essai\W5'` en désignant le dossier qui contient l’EXE.

```powershell
powershell.exe -NoProfile -File .\build-tools\verifier-poste.ps1
```

| Contrôle | Décision |
| --- | --- |
| Système et volumes | Relever Windows, architecture x64, RAM visible et libre, espace du pack, des données et du répertoire temporaire. Utiliser un SSD local fixe NTFS, privé et accessible en écriture. Le conseil pour le 35B commence à 30 Gio visibles et dépend aussi de la mémoire libre. Garder de la place pour la bibliothèque, l’index, le journal et la copie privée KBZA, volume supplémentaire **à vérifier sur le poste**. |
| Exécution | .NET 10 est embarqué. Aucun SDK à installer. PROD fournit WebView2 fixe. Si son dossier est incomplet, réextraire le pack. PROD-LIGHT dépend d’Evergreen ou d’un composant fixe déjà installé. Le registre ne prouve pas le démarrage. |
| Moteur | Vérifier les fichiers llama.cpp, ggml, OpenMP et `wad\relais\graphics\ggml-vulkan.dll`. En cas de manque, reprendre le pack complet. Les DLL Visual C++ système sont des indices, leur nécessité précise pour cette édition Intel reste **à vérifier sur le poste**. |
| Intel | Relever la carte et la version du pilote graphique, le chargeur Vulkan x64 et les manifestes de pilote déclarés. Une entrée absente ou illisible laisse le diagnostic ouvert. Confirmer le calcul par une génération à l’étape 4. |

Application fermée, créer dans ce compte `%LOCALAPPDATA%\GLPI-Pilot\Relais\models`. Y copier depuis le support approuvé les **deux** fichiers Qwen4 et le reclasseur ci-dessous, sous les noms locaux exacts. La table n-gram reste à côté du premier fichier, sans sous-dossier. Les deux parties occupent **37 298 401 760 octets** (34,74 Gio) sur disque. Le modèle de conversation est fourni séparément.

| Emplacement | Nom du fichier | Octets |
| --- | --- | ---: |
| `Relais\models` du compte | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf` | 15 537 914 144 |
| Même dossier | `qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf` | 21 760 487 616 |
| Même dossier, reclasseur distinct | `bge-reranker-v2-m3-q8_0.gguf` | 635 676 416 |
| Déjà dans le pack, `wad\knowledge\embeddings` | `bge-m3-q4_k_m.gguf` | 437 778 496 |

Après la copie, relancer le script avec le même emplacement du pack et le calcul des empreintes.

```powershell
powershell.exe -NoProfile -File .\build-tools\verifier-poste.ps1 -VerifierEmpreintes
```

Attendre les quatre mentions **SHA-256 conforme** pour reproduire le parcours complet. Une taille correcte seule ne valide pas les octets. En cas d’écart, reprendre une copie saine. Éviter **Vérifier / réparer** hors ligne car cette commande peut télécharger les poids. Le script contrôle les emplacements du tableau. L’application cherche d’abord dans le compte, puis dans le pack, qui accepte aussi `wad\relais\models`. Vérifier en particulier qu’une autre copie de BGE dans le compte ne masque pas celle du pack. Les deux parties de Qwen4 doivent être réunies dans un même dossier.

## 3. Préparer l’Assistant hors connexion

1. Ouvrir l’EXE d’essai, session déverrouillée, profil **Technicien** ou **Administrateur** de l’application, hors démonstration et simulation. Ne pas changer la politique du poste. Si seul le profil Utilisateur est disponible, le journal est indisponible.
2. Dans **Réglages › Assistant**, carte **OpenCode · Recherche et lecture**, cliquer sur **Désactiver** si nécessaire. Laisser NVIDIA désactivé. OpenCode inclus peut prendre en charge les questions avant le chemin local. CUDA activé empêche la sélection Vulkan.
3. Dans **Assistant local › Choisir ou gérer les modèles**, repérer **Qwen4-35B-A3B · GSQ-RCO IQ3_XXS**. Cliquer sur **Utiliser** si nécessaire et vérifier le badge **Utilisé**. Contrôler BGE et le reclasseur puis cocher **Reclasser les souvenirs, tickets et documents**. La case est cochée par défaut sur un profil neuf. Le reclassement nécessite BGE, le reclasseur et le moteur résident.
4. Dans **Puce graphique**, choisir **Automatique**. Dans **Raisonnement et calcul › Réflexion du modèle**, garder **Automatique** et la température recommandée. Pour reconnaître le problème, Qwen4 peut réfléchir sur deux tickets hésitants au plus par question si aucun « oui » assuré ne se dégage. La vérification des passages d’un dossier nommé suit une règle distincte. **Raisonnement** règle séparément la recherche. Le NPU concerne le routeur d’intentions.
5. Utiliser une bibliothèque d’essai autorisée, locale, sans partage ni collecte programmée. Sur le compte vierge, dans **Données**, renseigner l’adresse de recherche correspondant à l’installation de l’export puis choisir **Préparer la collecte pour Relais › Transférer une bibliothèque préparée › Importer une bibliothèque préparée**. Sélectionner le `*.glpilibrary.zip` local, vérifier installation, périmètre et habilitation avant la fusion. Ne pas lancer de collecte. Le paquet est privé et non chiffré.
6. Revenir dans **Réglages › Assistant › Source des réponses**. Choisir **Hors connexion · tickets et documents**, la bonne installation et **Rédiger la réponse hors connexion avec le modèle local**. Attendre les tickets prêts pour une mesure comparable. Si aucune fiche n’apparaît, suspendre l’essai de recherche. Pour limiter les traces, dans **Assistant › Modèle, réflexion et mémoire**, décocher les trois options de mémoire, conservation et apprentissage. Le journal d’essai reste distinct.

## 4. Enregistrer et vérifier le calcul

1. Dans **Assistant**, ouvrir **Nouvelle conversation**, puis **Enregistrer un essai** avant la question. Vérifier **Essai en cours** et le compteur. Poser une demande de dépannage documentée, attendre la réponse entière. Pour la série de référence, viser au moins vingt questions, dont un dossier nommé, une reformulation, un inconnu et une question hors sujet.
2. Sous chaque réponse, cliquer sur **Bonne** pour enregistrer aussitôt ou sur **Incomplète** ou **Fausse** pour préciser le ticket attendu, si connu, puis **Noter cet avis**. Attendre **Avis noté**. Après la dernière réponse, cliquer sur **Arrêter l’essai**, puis **Enregistrer et arrêter** si des avis sont en attente, même après un changement de conversation. La fermeture normale attend les écritures lancées. Pour obtenir la ligne de fin et le bilan, arrêter explicitement l’essai avant de quitter. Après une interruption, utiliser **Relire le dernier**.
3. Sur le poste uniquement, repérer le dossier indiqué par **Page privée** sous `%LOCALAPPDATA%\GLPI-Pilot\Relais\journaux\<date-heure-suffixe>`. Dans son `journal-PRIVE.jsonl`, retrouver la question par son rang `n`. Vérifier `"source":"cache"` puis chercher `"etape":"moteur"` dans cette ligne. Pour chaque génération, relever `ou`, `lus`, `ecrits`, `penses` et `duree` (ms). Le rapport sans texte agrège les durées et omet le périphérique.

| Observation | Conclusion pour une génération effective |
| --- | --- |
| `ou` vaut `puce` | Le résident signale Vulkan0. Rouvrir **Réglages › Assistant › Puce graphique** pour contrôler aussi **La puce graphique est en service**. Pour attribuer Vulkan0 à Intel, vérifier dans le Gestionnaire des tâches que le moteur GPU du processus enfant GLPI-Pilot correspond à la carte Intel pendant le calcul, surtout avec plusieurs cartes. Correspondance **à vérifier sur le poste**. |
| `ou` vaut `processeur` | Calcul CPU. Contrôler le choix et la cause dans la carte graphique. Ce résultat seul ne prouve pas une panne. |
| `cuda`, `non confirmé`, aucune génération ou simple préchauffage | Essai Intel non concluant. Vérifier les réglages, puis refaire une question qui appelle le modèle. Une réponse ou l’affichage du NPU ne suffit pas. |

Au chargement de chaque modèle sur la puce, le moteur vérifie une suite de lettres pour le chat et un rapprochement connu pour chacun des deux modèles de recherche. La mention `puce` d’une génération concerne le modèle de conversation. BGE et le reclasseur peuvent calculer sur le processeur si la place manque sur la puce.

Si la carte de réglage manque, vérifier la DLL Vulkan et la sortie de simulation. En automatique, le moteur exige les unités matricielles annoncées, la taille du premier fichier plus 512 Mio côté graphique et, sur mémoire partagée, sa taille plus 3 Gio libres côté Windows. **Toujours** dispense du critère matriciel uniquement.

## 5. Vérifier et conserver le rapport de l’essai affiché

Vérifier le chemin indiqué par **Page privée**, puis la date et la révision dans le rapport JSON. Si `commit` est vide ou vaut `autre`, retrouver la révision sur le bordereau du pack avant toute comparaison. **Enregistrer le rapport…** écrit toujours un JSON sans texte pour cet essai. Si le presse-papiers reste local, **Copier le rapport sans texte** permet aussi de coller le JSON dans un éditeur local. Attendre **Rapport copié** et vérifier que le JSON est entier. En cas de doute, utiliser le fichier `rapport-a-transmettre.json` du même dossier. L’enregistrement, le rechargement dans le banc et l’effacement ciblent l’essai affiché par son identifiant, même si un autre est plus récent.

Avant de retenir une série, consulter le [protocole du journal](../JOURNAL-ASSISTANT.md) et contrôler le JSON.

- Vérifier `textesInclus` à `false`, les alias T1, T2… et l’absence de question, réponse, commentaire ou référence GLPI en clair. Dans les constats, chaque référence est remplacée en entier.
- Vérifier `complet` à `true`, `lignesIllisibles` à zéro et les effectifs de questions et d’avis. Une ligne de fin peut coexister avec des lignes abîmées. Le dernier avis valide reste pris en compte.
- Sur le poste, consulter les étapes `avis` du journal privé pour comparer les arrêts de lecture et les relectures aux [règles du lot](LOT-QUALITE-20261215.md). Un avis réutilisé ne crée pas une nouvelle lecture. Vérifier les tickets attendus manqués, les citations et les tickets proposés en plus du premier.

Seuls les rapports `rapport-a-transmettre.json` ou `.md` vérifiés sont destinés à sortir du poste. Ne jamais joindre le dossier, les fichiers `PRIVE`, les logs, l’archive de bibliothèque ni une capture des échanges. Séparer la série normale des essais techniques. Relever le nombre de bonnes réponses sur les questions jugées, les inventions et les hors-sujets constatés à la relecture, la durée médiane et le 90e centile.

## 6. Distinguer CPU choisi et reprise automatique

- **Témoin CPU.** Choisir **Jamais, le processeur seul**, refaire la même demande dans une nouvelle conversation et un essai distinct, puis arrêter et vérifier `ou` égal à `processeur`. Remettre **Automatique**. Cette manipulation valide le chemin CPU.
- **Panne au démarrage, à vérifier sur le poste.** Sur la copie d’essai seulement, fermer complètement l’application. Ce test manuel facultatif, distinct du vérificateur, garde la DLL présente mais tente d’en bloquer temporairement la lecture par le résident, sans modifier son contenu ni le pilote. Utiliser une console PowerShell séparée et garder la fenêtre ouverte. Si la prise exclusive échoue, interrompre ce test.

```powershell
$pack = "$env:LOCALAPPDATA\GLPI-Pilot-Essai-W5"
$dll = Join-Path $pack 'wad\relais\graphics\ggml-vulkan.dll'
$verrou = $null
try {
    $verrou = [IO.File]::Open($dll, 'Open', 'Read', 'None')
    Start-Process -FilePath (Join-Path $pack 'GLPI-Pilot.exe') -Wait -ErrorAction Stop
} finally {
    if ($verrou) { $verrou.Dispose() }
}
```

- **Preuve attendue.** Enregistrer une demande, attendre sa réponse sans la relancer et arrêter l’essai. Chercher **Le processeur a pris le relais** dans la carte et la cause horodatée dans `%LOCALAPPDATA%\GLPI-Pilot\Logs\AAAA-MM-JJ.log`. Recouper avec `ou` égal à `processeur`. Si le défaut survient dès le préchauffage, cela prouve au mieux la reprise au démarrage. Seul un échec pendant la demande suivi de son résultat CPU démontre la reprise de cette même demande. Sans cause observée, classer le test comme non concluant.
- **Retour.** Quitter l’EXE, attendre le retour de la commande et rouvrir normalement en **Automatique**. Vérifier de nouveau `puce`. Un échec au démarrage suspend la puce pour la session. Après un arrêt du résident déjà lancé, le délai de reprise est de dix minutes, avec suspension à trois échecs comptabilisés. Un défaut d’allocation signalé pour la recherche impose le délai sans incrémenter le compteur. Une génération réussie sur la puce ou un changement du choix réinitialise cet état. Une annulation ou un délai expiré ne déclenche pas la reprise.

## 7. Retirer l’essai

1. Vérifier que les rapports à garder sont copiés ailleurs. Contrôler le chemin de **Page privée** avant **Effacer cet essai › Effacer**. L’action définitive retire les fichiers connus de cet essai et le dossier seulement s’il est vide. Elle laisse les copies externes et l’historique KBZA en place. Pour retirer un autre essai, utiliser **Relire le dernier** et vérifier à nouveau le chemin.
2. Fermer l’application. Attendre la fin de ses processus et la libération des fichiers, **à vérifier sur le poste**. Supprimer uniquement le dossier d’extraction W5 et les copies locales d’essai du ZIP, du script, des poids sources et du paquet de tickets. Conserver les originaux.
3. **Seulement dans le compte vierge réservé au test**, après vérification de son contenu, enlever le dossier de données créé pour l’essai `%LOCALAPPDATA%\GLPI-Pilot`. Il peut contenir les modèles, la bibliothèque locale par défaut, les journaux, le profil WebView2, `kbza` et `kbza-runtime`. Vérifier les éventuels exports dans Documents, journaux de secours dans `%TEMP%\GLPI-Pilot\Logs`, copies externes et presse-papiers. Ne retirer que les éléments attribuables à l’essai. Ne pas supprimer les caches communs, pilotes, runtimes partagés ou profils Windows. Comparer les services, tâches et écoutes avec le relevé initial. Traces résiduelles **à vérifier sur le poste**.
