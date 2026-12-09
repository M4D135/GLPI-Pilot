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

## Ajustement du harnais

La préparation reçoit une limite propre de 180 secondes, avec extraction et hash initial annulables. L’horloge des interactions commence ensuite : sa limite reste de 420 secondes, avec la réserve existante de 60 secondes pour l’injection de pannes. Les limites des actions restent inchangées. Le nettoyage partage une limite de 60 secondes ; l’enveloppe externe de 720 secondes couvre ces trois phases et borne aussi les opérations système synchrones.

Des événements de mesure distincts des verdicts donnent l’heure UTC, les durées monotones, les phases et les routes. La prochaine exécution Windows doit établir les durées observées et la réussite intégrale des deux variantes. Une fin de phase ou un marqueur de mesure ne vaut pas assertion réussie.
