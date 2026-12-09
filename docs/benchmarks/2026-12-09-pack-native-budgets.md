# Pack complet : qualification KBZA et budgets du contrôle natif

## Première construction complète

Le run privé `48241570795`, workflow `93f265cef987ac145c8fb92a4f2dc2d32796f439`, construit le source applicatif `803f0d0fe0ed6a21f4eae34a8ad8739bf8e5b8f7`. Il réussit la qualification KBZA réelle puis la construction et la vérification structurelle des deux archives.

| Archive construite | Octets | SHA-256 enregistré par le constructeur et vérificateur |
| --- | ---: | --- |
| `GLPI-Pilot_5.8.0_PROD_Windows-x64.zip` | 2 006 495 783 | `9461330ed84e9e9c46cac77af639ebe13a39a80aa4a6d23a330f2202b818f1d3` |
| `GLPI-Pilot_5.8.0_PROD-LIGHT_Windows-x64.zip` | 1 551 734 784 | `32ed94227d595f4afeb9d9b0a19ab6f5ccf089e64f3da0c29cc67ae8187e95ec` |

Ces archives ne sont **pas remises comme qualifiées**. Le contrôle natif PROD échoue ensuite ; PROD-LIGHT et le reçu final ne sont pas exécutés. Seules les preuves sont conservées, pas les ZIP applicatifs. Les tailles ci-dessus sont des mesures de cette construction, pas celles d’un téléchargement final.

## KBZA Windows : preuves obtenues

Les 32 tests du pont et les 4 scénarios C# passent. Les huit contrôles de journal sont vrais : capture/rappel après redémarrage, scopes, correction/consolidation, oubli sans résurrection, projection vectorielle, ACL entre comptes, dépendances et annulation. Les onze assertions du contrôle sous un autre compte Windows sont vraies et le compte temporaire est supprimé. Les fixtures ne laissent aucune entrée ; la copie du runtime est retirée après vérification de son propriétaire.

BGE réel effectue deux appels pour trois textes. Le retour après annulation prend 14,7 ms pendant l’attente du callback d’embedding ; cette mesure ne qualifie pas une interruption en plein calcul natif.

| Preuve | SHA-256 |
| --- | --- |
| `qualification.json` | `d87939ec3a335d57f5b984f8c7d94db09b4900ab5609b6278104065dee3fdd70` |
| `acl.json` | `d24bf0aa64c881e9c1744d78321f60d4bc748e9e4c121c52d29f7cab260fdcc1` |
| `bge.json` | `d5c3f84645532ef5425ce314892f5e0802d4eaecd13ed3dc612347315f16fbb1` |

Le mode KBZA de budget strict de mémoire virtuelle reste indisponible sous Cygwin. La réussite technique ne donne aucune autorisation de redistribution publique du noyau privé.

## Échec natif : expiration globale observée

Le contrôle de contenu PROD se termine à `06:33:48.716 UTC`. Le premier processus de l’application démarre à `06:35:14 UTC`, soit environ 85 secondes plus tard. L’extraction, le contrôle initial de l’archive et la préparation de la fixture consomment donc une partie significative du budget avant la première interaction.

Le second processus devient prêt en **2,866 secondes**. Trois fermetures normales ont déjà réussi. La navigation dans les fonctions, les exports HTML et PDF réels, le rappel de la fenêtre par une seconde instance et le redimensionnement passent ensuite. L’exception finale est une `TaskCanceledException` du jeton global dans `StopNormallyAsync`, et non l’expiration de son attente indépendante de 25 secondes. Ce résultat établit l’épuisement du budget global ; il ne prouve pas un blocage de fermeture du produit.

L’intervalle entre la capture du tableau de bord et celle du retour à l’accueil est d’environ 216 secondes. Il comprend l’activation des fonctions, les routes, les transitions et les attentes du pont. L’ancien journal ne permet pas d’attribuer cette durée à une page particulière. La lecture du code n’a trouvé aucun hachage complet répété de BGE à chaque statut ; la préparation initiale de KBZA et la détection du routeur restent des coûts à mesurer séparément.

## Premier ajustement du harnais

La préparation reçoit une limite propre de 180 secondes, avec extraction et hash initial annulables. L’horloge des interactions commence ensuite : sa limite reste de 420 secondes, avec la réserve existante de 60 secondes pour l’injection de pannes. Les limites des actions restent inchangées. Le nettoyage partage une limite de 60 secondes ; l’enveloppe externe de 720 secondes couvre ces trois phases et borne aussi les opérations système synchrones.

Des événements de mesure distincts des verdicts donnent l’heure UTC, les durées monotones, les phases et les routes. Cet ajustement a ensuite été mesuré par le run décrit ci-dessous. Une fin de phase ou un marqueur de mesure ne vaut pas assertion réussie.

## Mesures du source 9437 : deux parcours natifs réussis, preuve KBZA incomplète

Le run privé `48247798952`, tentative 1, job `148110495406`, utilise le source `9437e106c5c59073faca91cf6713c24ab8ce8403` et l’arbre `05a7a76f1747687882950f22aae48afe885823f8`. Les deux contrôles natifs terminent avec **76/76 assertions réussies**. Les empreintes de leurs quatre journaux concordent avec `kbza-proof/private-delivery.json` ; celles de `qualification.json` et `packs.json` ont également été recalculées depuis l’artefact de preuves téléchargé une seule fois. Ce contrôle indépendant a porté sur les reçus et les journaux, pas sur un second téléchargement des deux ZIP applicatifs.

| Phase mesurée | PROD | PROD-LIGHT |
| --- | ---: | ---: |
| Extraction | 31,610 s | 21,452 s |
| Hash initial de l’archive | 5,929 s | 2,869 s |
| Préparation totale | 37,622 s | 24,420 s |
| Interactions, injections de panne et vérification finale de l’archive | 413,441 s | 408,866 s |
| Dont injection des pannes | 2,188 s | 1,143 s |
| Nettoyage | 4,287 s | 3,694 s |
| Temps total du harnais | 455,376 s | 437,012 s |

Le jeton d’interaction n’expire dans aucune variante. La fermeture normale la plus longue est de 1,514 s en PROD et 1,190 s en LIGHT. Les 48 parcours de route prennent au total 241,741 s et 249,523 s. Ces valeurs ne justifient donc pas une hausse du délai local de fermeture.

Les mesures font toutefois ressortir une marge globale faible. La route Réglages atteint 18,902 s en PROD ; Planning atteint 27,776 s en LIGHT. Parmi les handlers observés, `automation.tick` atteint 19,551 s en PROD et 14,066 s en LIGHT ; `app.demo` prend 14,454 s en LIGHT. L’événement `operation.state` commence après acquisition du sémaphore : ces durées mesurent le handler, tandis que les durées de route comprennent aussi la file d’attente et le rendu. Les événements imbriqués de la simulation ne sont pas additionnés une deuxième fois. Aucun événement de mesure n’a été perdu par saturation.

Après la dernière fermeture native, il reste environ 24,845 s en PROD et 13,016 s en LIGHT avant la fin de la phase d’interaction. La lecture du harnais place sa dernière vérification SHA-256 à cet endroit ; attribuer tout cet intervalle au hash reste une inférence. Le lot suivant ajoute une phase de mesure explicite autour de ce hash et utilise sa version annulable, avec le même jeton d’interaction.

### Limite fonctionnelle découverte dans les journaux

Les deux journaux comportent un événement **`kbza-ready:false`**, et aucun `ready:true` :

| Observation UTC | PROD | PROD-LIGHT |
| --- | --- | --- |
| Premier appel KBZA de la boucle de navigation | 07:18:38.492 | 07:26:20.510 |
| Événement négatif | 07:21:39.438 | 07:29:21.106 |
| Début de sortie de la démonstration | 07:21:44.580 | 07:29:47.868 |

La boucle de navigation suit l’ouverture de la démonstration. La redirection d’opérations vers cette instance et les événements imbriqués de profondeur 2 établissent que ces appels KBZA appartiennent à la simulation. À cette révision, ils lancent inutilement une copie privée de son runtime alors que la conservation des échanges est déjà désactivée dans la démonstration. L’événement négatif survient environ 181 secondes après le premier appel, avant la sortie de simulation. Une fermeture ordinaire ne le publierait pas, car elle marque l’instance comme détruite avant d’annuler sa durée de vie.

Cette mesure est compatible avec la borne de préparation de trois minutes ; le type exact d’exception n’était pas présent dans ces événements. **Elle n’établit ni une réussite ni un échec de KBZA dans le profil normal de l’EXE.** La qualification autonome du composant réussit bien ses 32 tests Python, ses 4 scénarios C#, ses 11 assertions ACL et le contrôle BGE réel ; elle ne remplace pas cette preuve d’intégration manquante dans l’application livrée.

Les archives de ce run ont les tailles suivantes, consignées dans les reçus : PROD **2 006 500 476 octets**, LIGHT **1 551 739 489 octets**. Elles partagent l’EXE `389c62e860afce36494e1190d08c2df8f086f74322bd6ec2457a436da4e059d8` et le manifeste de connaissances `30db1c9fd6c8cbb3553da5a31d81fe918ce8aabf2bccb1f13c468b7d5d501067`. La réussite des 76 contrôles ne suffit donc pas, à elle seule, à présenter l’ensemble du pack comme fonctionnellement qualifié.

## Preuve native ajoutée pour le profil normal

Le harnais ajoute un scénario dans ses deux premiers lancements normaux. Le statut doit provenir de l’instance Technicien, hors démonstration, et confirmer l’exécution du véritable journal privé. Les appels utilisent le scope local isolé de la fixture : `installation=""` pour le chat hors bibliothèque, puis `poste-local` pour les opérations du journal. Aucune session GLPI n’est ouverte et aucun modèle de chat n’est installé.

Le premier lancement conserve un échange fictif « Bonjour » avec `useModel:false`, recherche son message exact, puis continue le même identifiant de conversation avec « Merci ». Le journal doit restituer les quatre messages, leur contenu exact, leur ordre, leurs identifiants, leurs dates et leurs révisions, sans propositions d’apprentissage. Le second lancement réouvre le même scope et doit relire les mêmes quatre messages, puis retrouver le premier par la recherche. Un signal de préparation positif seul ne suffit pas : un véritable appel de statut au journal doit ensuite répondre `ready` et `available:true`.

Le scénario est obligatoire pour les packs à partir de 5.8. L’absence du composant complet fait échouer le contrôle. Les archives antérieures conservent leur parcours existant avec un marqueur explicite de non-applicabilité. La correction de production empêche séparément la démonstration de préparer ou de consulter cette mémoire réelle ; elle ne remplace pas le scénario normal.

| Budget du nouveau harnais | Limite | Règle |
| --- | ---: | --- |
| Extraction et hash initial | 180 s | Annulables avant le début des interactions |
| Preuve KBZA normale | 300 s | Budget unique partagé entre les deux lancements |
| Préparation KBZA de production | 180 s | Borne existante conservée ; observation du signal, sans relancer des statuts Python pendant la copie |
| Chaque appel de journal | 20 s | Borne existante conservée, annulation propagée par le pont |
| Interactions UI | 420 s | Horloge suspendue pendant la seule preuve KBZA, puis reprise sur son reliquat exact |
| Réserve cumulée des injections de panne | 60 s | Inchangée |
| Nettoyage | 60 s | Inchangé, limité à la fixture propriétaire |
| Processus de qualification | 1 020 s | Enveloppe des phases, pas une augmentation des limites locales d’action |

Les limites locales de démarrage, navigation et fermeture restent celles des contrôles précédents. Les étapes privées reçoivent une enveloppe de 20 minutes pour contenir le contrôle de contenu et ce processus. Le résumé natif conserve sa forme `N/N` et inclut chacune des nouvelles assertions dans son journal et son total ; le reçu final lie toujours les deux résumés et les empreintes de leurs journaux.

La compilation du harnais Windows et l’analyse syntaxique PowerShell passent localement. Les contrats ciblés vérifient la transition de version, le calcul du reliquat, la course entre statut et signal, les réponses négatives et l’annulation à échéance. **La réussite Windows de ce nouveau scénario reste à mesurer ; les résultats du source 9437 ne lui sont pas attribués.**
