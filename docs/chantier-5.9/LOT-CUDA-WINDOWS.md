# Moteur NVIDIA facultatif pour Windows x64

Le processeur reste le choix initial. Dans Réglages › Assistant › Moteur de génération NVIDIA, l’installation prépare les fichiers. « Essayer CUDA0 » vérifie les empreintes puis demande au vrai `llama-completion.exe --list-devices` de détecter le premier périphérique NVIDIA. Les modèles de chat se choisissent et s’installent séparément.

## Archives et dépendances

Les quatre archives x64 de llama.cpp b13077 ont été téléchargées sur le Mac. Les tailles et SHA-256 recalculés correspondent aux métadonnées publiées. [Release officielle b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077)

| Archive | Octets | SHA-256 |
| --- | ---: | --- |
| llama-b13077-bin-win-cuda-13.5-x64.zip | 235293162 | `553194b3c8a9206aa686b2afe26b7f1ee8fe77194cd5ab6fb71888bcd37c4e09` |
| cudart-llama-bin-win-cuda-13.5-x64.zip | 426314199 | `c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba` |
| llama-b13077-bin-win-cuda-12.4-x64.zip | 376888367 | `cf3d879314bff2e8155b2f5544d9cfccb683b2b79b704bda936d2966a25677d6` |
| cudart-llama-bin-win-cuda-12.4-x64.zip | 391443627 | `8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6` |

Les deux distributions llama comptent chacune 53 membres. Chaque archive cudart contient trois DLL. Le lot retient une seule paire pour le premier essai matériel. La paire 13.5 demande 661 607 361 octets de téléchargement, la paire 12.4 en demande 768 331 994. Ce choix réduit le téléchargement. La compatibilité avec un poste dépend de son pilote et de la détection réelle.

L’installateur extrait 29 fichiers dont le nom, la taille et le SHA-256 sont inscrits dans `RelaisCudaRuntime.Files.cs`. Ils occupent 830 945 389 octets. L’inspection des imports PE de la variante 13.5 retrouve les dépendances Windows, Visual C++ x64 (`MSVCP140`, `VCRUNTIME140` et `VCRUNTIME140_1`), OpenMP et les bibliothèques ggml/llama. Le backend CUDA importe `cublas64_13.dll` et `cublasLt64_13.dll`. Le jeu NVIDIA comprend également `cudart64_13.dll`. L’installation conserve la notice LLVM OpenMP. La notice MIT de llama.cpp se trouve dans `wad/relais/licenses/llama.cpp-MIT.txt`. Les ZIP cudart ne contiennent aucune notice. Les réglages ouvrent les [conditions et notices NVIDIA](https://docs.nvidia.com/cuda/eula/index.html) dans le navigateur par défaut.

## Sélection et reprise

Les fichiers viennent directement des URLs de release épinglées. L’installateur vérifie les deux ZIP, extrait les seuls noms autorisés dans un nouveau dossier et vérifie chaque fichier extrait. Un remplacement atomique du petit fichier `installation` rend l’ensemble disponible sous le profil local, à côté du pack CPU. Le pointeur précédent continue de servir si le second téléchargement ou la vérification échoue. Le retrait nettoie aussi les réceptions partielles. Si un autre processus retient une ancienne DLL après le remplacement du pointeur, les réglages signalent les fichiers à nettoyer et permettent une nouvelle réparation.

Chaque activation et chaque nouveau processus revérifient la liste exacte des fichiers, les SHA-256 et l’absence de chemins liés. Le résident déjà chargé peut resservir le même modèle. Les changements de sélection attendent la libération du moteur en cours et arrêtent le serveur du harnais avant le remplacement.

Le résident réserve explicitement le périphérique `CUDA0` au chat et demande le chargement de toutes ses couches. Son contrôle de mémoire utilise l’estimation du catalogue plus 1 Gio libre. Le processus court et le serveur OpenCode demandent à llama.cpp d’ajuster le nombre de couches sur `CUDA0`, avec une marge cible de 1 024 Mio. La recherche BGE et le reclasseur utilisent le moteur CPU. Quand le serveur CUDA reste disponible pour OpenCode, la recherche vérifie que la RAM libre connue couvre les poids BGE, les poids du reclasseur installé et une marge de 1 Gio. Une recherche sans mémoire suffisante suit le repli existant du composant. Ces marges sont des limites de fonctionnement provisoires.

La preuve de chargement CUDA combine deux lignes bornées de `load_tensors` dans b13077. Le moteur doit avoir chargé au moins une couche sur GPU et alloué un tampon de poids non nul sur `CUDA0`. La réponse d’un résident ou d’un processus court est ensuite mesurée avec le champ `peripherique`. Les réglages et le journal nomment le dernier backend observé et le chemin utilisé. Un échec de démarrage ou de calcul GPU peut suspendre CUDA pour la session. Le moteur habituel reprend et le diagnostic signale la cause du repli. « Réessayer CUDA0 » relance la détection.

## Qualification reproductible

Le répertoire `ARCHIVES` doit contenir les deux ZIP 13.5 officiels. Le test utilise un profil temporaire distinct et le code d’installation de l’application. Pour le contrôle de fichiers sur macOS, placer `TMPDIR` sur un chemin physique sans lien. Pour le contrôle négatif, exécuter la deuxième commande sur Windows x64 sans périphérique CUDA disponible.

```text
dotnet run --project tests/TicketResolutionChecks -- --cuda-composant ARCHIVES
dotnet run --project tests/TicketResolutionChecks -- --cuda-composant ARCHIVES --sans-carte
```

Le parcours avec carte requiert un poste Windows NVIDIA et le runtime CPU du pack dans le `wad/relais` du répertoire d’exécution du test. Installer volontairement les poids vérifiés du modèle dans le sous-dossier `models` de ce profil de qualification.

```text
TicketResolutionChecks.exe --cuda-composant ARCHIVES --modele qwen3.8-4b-distill
```

Ce parcours exige une réponse sous grammaire sur CUDA0 avec le résident et le processus court, une interruption en cours de rédaction suivie d’une nouvelle génération, une réponse du serveur utilisé par OpenCode et une réponse CPU après désactivation. Il imprime les mesures individuelles. Les essais avec un pilote incompatible, la carte réellement chargée en VRAM, les trois tailles de modèle et les deux packs entiers restent des essais matériels distincts.

Le 12 décembre 2026 sur macOS arm64, les vérifications ont couvert les empreintes des archives réelles, les fichiers inattendus, l’altération d’une DLL à taille et date conservées, la panne du second téléchargement, l’annulation, la réparation et le retrait des fichiers partiels. Le contrôle des réglages JavaScript et les 21 contrôles du harnais ont réussi. Les performances GPU, une génération réelle sur NVIDIA et une qualification complète de PROD ou PROD-LIGHT demeurent à établir.

## Essai Windows Intel du 12 décembre 2026

Le poste accessible fonctionne sous Windows 11 Professionnel x64, build 26300. Il possède un Core i5-1335U, 16 794 292 224 octets de RAM et une carte Intel UHD Graphics, pilote 32.0.101.6651. Le premier essai a utilisé le banc au commit `28a8c8f`. Après installation, panne simulée du second transfert et réparation, le vrai `llama-completion --list-devices` a terminé avec une liste sans CUDA0. Le test a vérifié la sélection CPU et le retrait des fichiers téléchargés. Les deux ZIP utilisés sur Windows avaient les empreintes des archives publiques.

Le second essai a utilisé le [banc au commit 84b2c64](https://github.com/M4D135/GLPI-Pilot/blob/84b2c649f21e1829563c47f7af2e26d0d6227791/tests/TicketResolutionChecks/RelaisCudaChecks.cs). Dans un nouveau profil, le client HTTP de l’application a téléchargé et vérifié les deux archives directement sur GitHub. Le composant s’est installé sans poids de chat. Après le refus de CUDA0, le mini Qwen3.8-4B distillé fourni séparément et vérifié par SHA-256 a répondu « Paris » sous grammaire sur le résident CPU. Le processus de test a terminé avec le code 0 et un stderr vide.

```text
TicketResolutionChecks.exe --cuda-reception --sans-carte qwen3.8-4b-distill
```

| Mesure du résident CPU sur cette réponse | Valeur |
| --- | ---: |
| Chargement du moteur et du modèle | 11 566,6 ms |
| Lecture du prompt | 30 tokens en 1 455,82 ms |
| Génération | 1 token en 177,28 ms |
| Première sortie | 13 178,2 ms |
| Durée totale | 14 176,4 ms |
| Mémoire de pointe du processus | 4 748 210 176 octets |
| Tokens de préfixe réutilisés | 0 |

Il s’agit d’un chargement dans un nouveau processus. Le cache disque du système n’a pas été vidé. Cet essai court établit le parcours CPU après non-détection. La génération et les performances sur carte NVIDIA Windows restent à qualifier. Les champs originaux de mesure, les empreintes du banc et du mini et les contrôles effectivement réussis figurent dans le [rapport JSON](../benchmarks/2026-12-12-cuda-intel.json).

À la même révision de code sur le Mac, la compilation Release de l’application Windows a réussi avec zéro avertissement et zéro erreur. Les 78 contrôles de TicketResolutionChecks ont réussi, y compris le contrôle de confidentialité qui limite les mesures à des nombres et des indicateurs booléens. Le test des réglages JavaScript a également réussi.
