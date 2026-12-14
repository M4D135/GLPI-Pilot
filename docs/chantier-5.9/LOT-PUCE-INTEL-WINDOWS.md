# Puce graphique Intel sous Windows x64

Le pack contient une bibliothèque de plus, `graphics/ggml-vulkan.dll`, à côté du moteur du processeur. Quand la puce graphique du poste convient, le moteur résident y place le modèle de chat, BGE-M3 et le reclasseur. Le processeur reste le moteur de secours : il reprend la même demande si la puce échoue.

## Bibliothèque

| Champ | Valeur |
| --- | --- |
| Archive | `llama-b13077-bin-win-vulkan-x64.zip`, 38 722 530 octets, SHA-256 `fa068c7ffe6c52a3f4b1ecc91e169078f4790a0b171666e8f9990bd6078386ee` |
| Fichier retenu | `ggml-vulkan.dll`, 43 571 200 octets, SHA-256 `d4e5398d63a59bb79e0a292e95c8c8f8eed8e39127116ae4851c6c18af780f19` |
| Source | [release officielle llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077), celle du moteur du processeur |

Les autres fichiers de l'archive sont les mêmes que ceux du pack : ils ne sont pas repris. Vulkan vient du pilote graphique de Windows, rien d'autre n'est à installer.

## Choix du moteur

Réglages › Assistant › Puce graphique propose trois choix :

- **Automatique**, le réglage initial : la puce sert si elle a des cœurs matriciels, ce que la bibliothèque annonce en se chargeant, et si la mémoire suffit ;
- **Toujours** : toute puce reconnue sert, si la mémoire suffit ;
- **Jamais** : le processeur seul.

La mémoire d'une puce intégrée est celle de l'ordinateur. Le modèle n'y va que s'il reste ensuite 3 Gio libres pour Windows et les autres applications. Sinon, il va sur le processeur. Les deux petits modèles cèdent leur place au modèle de chat s'il ne tient pas avec eux.

Après chaque chargement sur la puce, le moteur vérifie un résultat connu : la suite d'un alphabet pour le chat, le plus proche de deux textes pour BGE-M3 et le reclasseur. Un résultat faux arrête ce moteur, et le processeur répond. Une puce qui ne démarre pas n'est plus essayée avant la prochaine ouverture de l'application ou un nouveau choix dans les réglages. Un arrêt en cours de calcul est retenté dix minutes plus tard, trois fois au plus.

Sans nouvelle question, le moteur garde le modèle 5 minutes sur le processeur. Sur la puce, il le garde 30 minutes tant que 3 Gio restent libres, car le recharger prend plus de dix secondes.

Avec le composant NVIDIA activé, la carte NVIDIA garde la priorité.

## Mesures

Portable de 32 Go, Core Ultra 5 325, puce Intel avec cœurs matriciels, sur secteur, le 14 décembre 2026. Moteur résident de l'application, mêmes demandes sur le processeur et sur la puce.

| Qwen4-35B-A3B IQ3 | Processeur | Puce |
| --- | ---: | ---: |
| Avis sur un ticket | 6,5 s | 1,6 s |
| Lecture | 52 tokens/s | 237 tokens/s |
| Écriture | 14,4 tokens/s | 21 tokens/s |
| Reclasseur, 24 tickets | 14,3 s | 1,5 s |
| BGE-M3, 24 textes | 8,3 s | 2,5 s |

| Qwen3.8-9B distillé | Processeur | Puce |
| --- | ---: | ---: |
| Avis sur un ticket | 7,4 s | 1,2 s |
| Écriture | 11,9 tokens/s | 13,5 tokens/s |

Les résultats sont les mêmes des deux côtés : 24 avis « oui » ou « non » sur 24 pour chaque modèle, texte rédigé identique, vecteurs BGE-M3 de similarité cosinus au moins 0,9958, scores du reclasseur à 0,125 près.

Autres relevés avec Qwen4 :

- chargement en 11 à 18 s, la table de recherche du modèle restant sur le disque ;
- environ 16 Go de mémoire occupés tant que les trois modèles sont chargés, 9,4 Go encore libres ;
- arrêt d'une réponse immédiat, moteur de nouveau prêt en 1,4 à 2,2 s, modèle gardé en mémoire.

La recherche de tickets de l'application a aussi été rejouée sur ce portable, avec 185 questions déjà utilisées pour la mettre au point et une bibliothèque de 878 tickets. Ce n'est donc pas une mesure de justesse sur des questions nouvelles.

| Recherche sur la puce | Bon ticket montré | Tickets montrés | Durée médiane | Neuf fois sur dix sous |
| --- | ---: | ---: | ---: | ---: |
| Sans relecture | 78 sur 85 | 104 | 0,8 s | 1,1 s |
| Relue par Qwen4 | 82 sur 85 | 115 | 2,3 s | 5,2 s |
| Relue par le 9B | 79 sur 85 | 104 | 2,1 s | 5,0 s |

Les 19 questions sans rapport avec la bibliothèque n'ont reçu aucun ticket, dans les trois cas. La relecture par le 9B n'apporte presque rien : l'application la réserve à Qwen4.

### Version du modèle

Qwen4-35B-A3B est la seule version ouverte de Qwen4 : « plus grand » veut dire ici moins compressé. Les deux versions ont répondu aux 56 questions de la série N, avec le même moteur.

| Qwen4-35B-A3B | Fichier | Bon ticket montré | Durée médiane | Mémoire encore libre |
| --- | ---: | ---: | ---: | ---: |
| IQ3_XXS, retenue | 15,5 Go | 37 sur 41 | 3,7 s | 9,3 Go |
| UD-Q4_K_M | 23,7 Go | 37 sur 41 | 5,7 s | 1,7 Go |

La version plus grande montre les mêmes tickets, plus lentement, et ne laisse presque rien à Windows et au navigateur.

### Réflexion

Mêmes 56 questions et même version pour les trois lignes, déjà lues auparavant : cette comparaison règle l'application, elle ne mesure pas sa justesse sur des questions nouvelles.

| Réflexion du modèle | Bon ticket montré | Tickets hors sujet | Total | Médiane | Neuf fois sur dix sous | Plus longue |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Désactivée | 37 sur 41 | 5 | 262 s | 3,5 s | 8,5 s | 23 s |
| Automatique | 38 sur 41 | 2 | 382 s | 3,7 s | 13,2 s | 49 s |
| Approfondie | 38 sur 41 | 0 | 909 s | 8,1 s | 34,3 s | 82 s |

En automatique, la réflexion ne sert que pour 8 questions sur 56. Elle dure une dizaine de secondes par ticket hésitant.

### Écriture anticipée (MTP)

Le modèle sait proposer plusieurs mots d'avance. Sur ce portable, la version retenue écrit alors moins vite : 18,9 tokens/s avec deux mots d'avance et 16,7 avec trois, contre 21,3 sans. L'application ne s'en sert pas.

### Ancien portable

L'ancien portable de mesure, Core i5-1335U et puce Intel UHD sans cœurs matriciels, n'utilise pas sa puce en automatique. En « Toujours », avec le 9B, elle lit 75 tokens/s contre 22 pour le processeur et écrit 2,9 tokens/s contre 3,7.

## Limites

- Au premier chargement sur un poste, le pilote prépare ses programmes de calcul : environ 35 s au lieu de 15. Il les garde ensuite, y compris après une mise à jour de l'application.
- La puce ne s'interrompt qu'entre deux paquets de calcul. L'application rend la main tout de suite ; le moteur finit son paquet.
- La fluidité de l'écran pendant une réponse n'est pas mesurée : les essais ont eu lieu à distance.
- Les puces AMD et les cartes autres que NVIDIA ne sont pas essayées.
- Le NPU garde le petit classifieur d'intention. Avec OpenVINO 2026.5 sur ce portable, le reclasseur n'y démarre pas, et le 9B y lit un texte sans jamais finir d'écrire.

## Contrôles

`RelaisGraphicsChecks` couvre le choix du moteur, les trois réglages, la reprise par le processeur et les délais de nouvel essai, avec un moteur simulé. `test_relais.py` couvre la présence et l'empreinte de la bibliothèque dans le pack. Les mesures ci-dessus viennent des vrais modèles sur le portable ; aucun contrôle automatique ne calcule sur une vraie puce.
