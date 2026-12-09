# GLPI Pilot 5.8 — diagnostic Utilisateur avec le vrai 9B et OpenCode

**Verdict : le parcours Utilisateur préchauffé réussit ses deux questions sur les sources applicatives `539e05b`, avec le vrai Qwen3.5-9B et le vrai OpenCode.** Le préchauffage normal est observé jusqu’à sa libération effective. Chaque question conserve la limite productive de 60 secondes et deux appels d’outil. Le nettoyage applicatif et le contrôle de processus indépendant réussissent.

Ce résultat porte sur deux questions de FAQ synthétique dans un pilote Windows séparé. Il ne qualifie pas les deux EXE de distribution, les ZIP complets, la mémoire KBZA, ni une session GLPI réelle. Les réponses rendues sont les extraits vérifiés des FAQ.

## 1. Provenance et périmètre

| Élément | Identité |
| --- | --- |
| Dépôt public | [M4D135/GLPI-Pilot](https://github.com/M4D135/GLPI-Pilot) |
| Sources applicatives | [539e05b9e80674e4bf9351914b2cd83c7504560c](https://github.com/M4D135/GLPI-Pilot/commit/539e05b9e80674e4bf9351914b2cd83c7504560c) |
| Arbre applicatif | `2f46259af31a7fd2d06c5aaa1d6f185adf316fcb` |
| Branche du pilote | `test/user-opencode-539e05b` |
| Commit du pilote | [36fad602ca2ead5feadad9c2ad7d870c0e6e5b43](https://github.com/M4D135/GLPI-Pilot/commit/36fad602ca2ead5feadad9c2ad7d870c0e6e5b43) |
| Run / tentative | [48402600714](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402600714) / 1 |
| Job | [148656094407](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402600714/job/148656094407) |
| Conclusion GitHub | `success` |
| Exécution | 9 décembre 2026, 20:52:18–20:57:26 UTC ; 21:52:18–21:57:26 à Paris |

Le commit du pilote a directement `539e05b` pour parent. Il ajoute seulement le workflow et `UserHarnessRealChecks.cs`, puis deux points d’entrée dans `tests/RelaisLiveChecks/Program.cs`. Le pilote C# et ses deux points d’entrée sont repris sans modification du diagnostic revu `e30eab0`.

La preuve d’identité exécutée sous Windows compare l’arbre `src` du pilote à celui du candidat : ils valent tous deux `fc32e544ec2e34c28532a2f5418a9dda68eafb5b`. Elle contrôle également l’absence de changement dans les outils de préparation, le projet du pilote et les contrôles d’installation. La compilation des deux projets termine sans avertissement ni erreur. Aucun changement de `main`, de la branche candidate ni de la PR 9 n’est effectué par ce travail.

Les paramètres d’environnement et l’identité complète figurent dans [context.json](extracted/context.json), le [journal du job](job.log) et les [métadonnées du run](run.json).

La CI d’interface automatiquement déclenchée par la création de la branche du pilote termine également avec ses **cinq jobs réussis**, à la première tentative : [run 48402601022](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402601022). Elle porte sur **`36fad602`**, qui ajoute seulement les trois fichiers de diagnostic au candidat. Ce résultat n’est pas présenté comme une nouvelle exécution des CI de `539e05b` lui-même. Les [métadonnées du run](interface-driver-run.json) et [ses cinq jobs](interface-driver-jobs.json) conservent cette distinction.

## 2. Préparation et composants réels

Le job utilise le runner standard `windows-2025` du dépôt public : Windows NT 10.0.26100.0, quatre processeurs logiques, 17 174 360 064 octets de mémoire physique, SDK .NET 10.0.404 et navigateur installé 158.0.4370.45. Aucun runner premium ni service payant supplémentaire n’est configuré.

| Entrée vérifiée | Octets | SHA-256 |
| --- | ---: | --- |
| Qwen3.5-9B Q4_K_M | 5 680 522 464 | `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8` |
| BGE-M3 Q4_K_M | 437 778 496 | `6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06` |
| OpenCode 2.4.2 | 278 504 840 | `b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6` |
| Lanceur llama-server b13077 | 10 240 | `8d292a4798c71683e57d6c71ba9fe5e30a2a79e2a277452adf52ba754c77d622` |

L’inventaire complet du runtime est conservé dans [runtime-sha256.txt](extracted/runtime-sha256.txt). Les empreintes des entrées réellement installées et de l’assemblage du pilote sont dans [inputs.json](extracted/inputs.json). Le contrôle de l’ABI native de llama.dll réussit.

Le précédent run du pilote avait atteint 25 % des poids à 595,5 secondes avant l’expiration de sa préparation CI. Cette fois, le plafond de cette seule étape est porté de 10 à 45 minutes et celui du job de 35 à 70 minutes. Le téléchargeur du catalogue productif reste inchangé, avec ses contrôles d’identité et d’inactivité ; aucun cache persistant de modèle n’est ajouté.

Le téléchargement atteint 100 % à **20,6 secondes** dans ce run. L’étape complète de téléchargement et d’attestation dure environ **39 secondes**, de 20:53:42 à 20:54:21 UTC. Le plafond supplémentaire n’a donc pas été consommé. Ce transfert plus rapide est une observation de cette exécution ; il n’est pas attribué à une amélioration du code de téléchargement.

Les poids du 9B restent dans le profil temporaire isolé du runner. Ils ne sont ni intégrés aux supports applicatifs, ni téléversés avec les preuves. Aucun pack de distribution n’est produit par ce workflow.

## 3. Préchauffage normal observé

Le pilote appelle l’opération productive `relais.warm`, comme l’ouverture de l’Assistant. Il attache uniquement un observateur au callback de trace existant. Les références du lancement, des limites et des autres champs sont contrôlées inchangées ; aucune factory de modèle, d’OpenCode, de décision ou de vecteurs factices n’est utilisée.

| Observation | Résultat |
| --- | ---: |
| Budget d’observation existant | 187 000 ms |
| Temps complet observé | **80 270,4584 ms** |
| Phase normale reçue | `warm.first` |
| Travail natif du moteur observé | Oui |
| OpenCode et moteur encore actifs après préparation | Oui |
| Champ `warming` libéré | Oui |
| Sémaphore disponible après la fin | 1 |
| Observation de fin en lecture seule | Oui |
| Erreur de préchauffage, y compris tardive | Aucune |

La phase `warm.first` est suivie jusqu’au terme du nettoyage normal du préchauffage avant d’envoyer la première question. La mesure de progression du prompt n’est pas utilisée seule comme preuve de fin. Les 80,270 secondes de préparation sont distinctes du plafond de 60 secondes d’une question.

Les traces natives conservent notamment la préparation initiale de 1 727 tokens, observée à environ 24 tokens/s. Cette mesure ponctuelle sur CPU ne prédit pas les performances sur un autre ordinateur.

## 4. Deux questions et réponses vérifiées

Le profil Utilisateur conserve ses paramètres productifs : Qwen3.5-9B, température effective **0,3**, réflexion effective **désactivée**, mode rapide, **deux outils au maximum** et **60 secondes par tour du harnais**.

| Question synthétique | Durée de l’appel applicatif | Durée du harnais | Outils réellement appelés | Résultat |
| --- | ---: | ---: | --- | --- |
| « Mon imprimante USB ne fonctionne plus. Que dit la FAQ pour la remettre en marche ? » | **49,239 s** | **44,021 s** | `chercher_aide`, puis `lire_aide` | Réussie |
| « Ma connexion VPN a été interrompue. Quelle procédure la FAQ conseille-t-elle ? » | **39,211 s** | **39,112 s** | `chercher_aide`, puis `lire_aide` | Réussie |

Les durées complètes comprennent les opérations applicatives autour du harnais ; elles ne sont pas des durées de génération seule. Les deux appels complets restent ici eux-mêmes sous 60 secondes. Les deux traces `question.stop` sont sans motif d’échec et le composant OpenCode est déclaré `used`, avec exactement deux appels d’outil.

La première réponse restitue le passage :

> FAQ GLPI · Imprimante USB inactive :  
> Rebranchez le câble USB. L’imprimante peut ensuite être réessayée.

La seconde restitue le passage :

> FAQ GLPI · Connexion VPN interrompue :  
> Fermez le client VPN puis ouvrez-le de nouveau. Reconnectez ensuite la session VPN.

Chaque extrait est présenté avec sa citation `[1]`. Le pilote vérifie l’égalité exacte avec le passage de la FAQ synthétique et trois lectures de l’article, comprenant les revalidations. Le tableau `unverified` reste vide.

Ces réponses utilisent la forme protégée d’extraits vérifiés. Ce résultat valide le chemin réel d’orchestration et de restitution sur ces deux cas ; il ne valide pas une rédaction libre arbitraire du modèle.

### Droits et composants

Le test d’une opération réservée aux profils techniques est refusé. Il n’observe **aucune requête non autorisée** et **aucune lecture de l’article non publié**.

BGE a préparé les demandes, mais aucun contenu indexé n’est prêt dans ce scénario. La recherche est donc explicitement annoncée en **repli lexical**. Il serait incorrect de présenter ce run comme une validation de la recherche vectorielle complète.

KBZA est absent du support et indiqué `skipped`. L’historique, l’apprentissage et la mémoire sont désactivés pour ces deux questions. Le run n’exerce aucune conservation, consolidation ou reprise de conversation.

## 5. Nettoyage et intégrité des preuves

Le nettoyage normal de l’application ne laisse aucun processus observé, aucun processus correspondant aux exécutables et aucun répertoire de travail. Le contrôle CIM final confirme une liste de processus vide. Aucun arrêt forcé n’a été nécessaire.

L’[artefact original 16333976861](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402600714/artifacts/16333976861) a été téléchargé sans recomposition dans [original-artifact-16333976861.zip](original-artifact-16333976861.zip).

- Taille exacte : **12 209 octets**.
- SHA-256 recalculé : `0b7c34277432aef654fc44a84530503a56ded16e226c591774c17bdb49f19bed`.
- Concordance avec le digest de l’API et du journal d’upload : **oui**.
- **14 entrées** lues ; CRC, tailles et empreintes individuelles vérifiés.
- Contenu : uniquement journaux et fichiers JSON/TXT synthétiques ; aucun poids, binaire du modèle, noyau KBZA privé ou mémoire personnelle.

Le [contrôle de l’archive](original-artifact-inspection.json), le [rapport original du pilote](extracted/user-real.json) et la [synthèse indépendante](summary.json) conservent les valeurs exactes. Le dossier inclut également les métadonnées et le journal complet du job.

## 6. Portée du verdict

Le parcours Utilisateur avec un préchauffage normal, un vrai modèle 9B, OpenCode et les outils d’aide du produit est désormais exécuté avec succès sur `539e05b`, pour ces deux questions synthétiques. Les limites productives ont été conservées.

Ce succès ne remplace pas le démarrage et le parcours complet des EXE PROD et PROD-LIGHT. Il ne couvre ni le chemin à froid sans préchauffage, ni la mémoire KBZA, ni une base GLPI réelle, ni Qwen3.5-2B, ni Qwen4. Il ne démontre pas à lui seul un gain causal du correctif applicatif : les exécutions historiques portaient sur d’autres candidats et conditions.

La branche candidate et ses exigences de livraison restent inchangées. Aucun ZIP n’est qualifié ou publié par ce diagnostic.

