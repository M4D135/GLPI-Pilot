# GLPI Pilot IA · qualification du 35B et attribution des citations

Révision produit `1dd0ad6a421f5d3ab0362824529188bc6abc9fe9`. Banc privé du 12 décembre 2026. La qualification porte sur la réponse effectivement affichée. Les vérifications portent sur le périmètre de lecture, le dossier, la rubrique, le passage, les autres cartes et les sorties provisoires.

Le corpus pseudonymisé couvre 878 tickets et 5 614 fragments. Les 35 tickets résolus ou clos sont indexés pour la recherche de solutions. Aucune solution n’a une visibilité publique attestée. Les entrées individuelles, les sorties des modèles et les correspondances de dossiers restent sur le poste de qualification.

## Résultats applicatifs

| Moteur | Principal | Six dossiers, gel brut | Sept questions supplémentaires | Profil Utilisateur |
|---|---:|---:|---:|---:|
| Qwen4-35B-A3B NVFP4 · GPU | 25/25 | 5/6 | 7/7 | 2/2 |
| Qwen4-35B-A3B IQ3_XXS · pack CPU | 25/25 | 5/6 | 7/7 | 2/2 |

Le principal comprend 21 questions distinctes, dont quatre sont répétées avec l’option de reclassement activée. Le reclasseur s’exécute effectivement sur deux de ces répétitions. La première intégration a obtenu 19/25 en NVFP4. À la révision intermédiaire `198d087`, les résultats étaient de 25/25 en NVFP4 et de 22/25 en IQ3_XXS.

Le corrigé gelé de l’un des six dossiers contredisait le contenu de la rubrique. Son verdict brut est conservé. La vérification indépendante des cinq autres attendus et du fait demandé dans le sixième est fournie dans la livraison privée. La première passe des sept questions supplémentaires avait donné 5/7 en NVFP4. Les reprises de questions connues mesurent une correction. Elles ne suffisent pas à estimer une précision de 100 % sur de nouvelles demandes.

- Qwen4-35B-A3B NVFP4 · GPU. 13 tours sans génération, 8 lectures, 9 rédactions et 9 retours à la citation. Le contrôle a retrouvé 13/13 extraits de cartes dans leurs sources.
- Qwen4-35B-A3B IQ3_XXS · pack CPU. 13 tours sans génération, 8 lectures, 9 rédactions et 9 retours à la citation. Le contrôle a retrouvé 13/13 extraits de cartes dans leurs sources.

## Recherche et usages

- Indices tirés de descriptions présentes. Sur 425 dossiers, le ticket d’origine apparaît 307 fois en première position et 380 fois parmi les cinq cartes. Plusieurs autres tickets peuvent être pertinents.
- Indices tirés de suivis retirés de la bibliothèque. Sur 329 dossiers, le ticket d’origine apparaît 11 fois en première position et 20 fois parmi les cinq cartes. Plusieurs autres tickets peuvent être pertinents.

Le parcours de recherche d’incident vérifie l’installation, le statut et les descriptions à jour. Pour une résolution, le dossier explicitement nommé prime sur l’interprétation du modèle et reste disponible à la relance. La réponse peut reprendre l’opération ou le résultat effectivement consigné. Une fermeture administrative, une action envisagée ou une cause présumée ne suffisent pas pour attester une intervention.

Le mode strict associe les affirmations aux sources vérifiées. Il conserve les réserves d’un passage long et peut remplacer une rédaction rejetée par une citation. Les cartes de pistes et l’aide générale ont des attributions distinctes. Les parcours en direct relisent les fiches dans le périmètre GLPI de la session.

## Contrôles de livraison

Les quatre programmes .NET suivants ont été exécutés sur Mac avec le SDK épinglé et Chrome pour les parcours en direct.

```sh
dotnet run --no-restore --project tests/ChatbotMasterChecks
dotnet run --no-restore --project tests/TicketResolutionChecks
dotnet run --no-restore --project tests/RelaisGenerationChecks
dotnet run --no-restore --project tests/RelaisLiveChecks
node tests/TicketResolutionChecks/relais-ui.cjs
dotnet build --no-restore -c Release src/GlpiPilot/GlpiPilot.csproj
```

Le 35B natif sur Spark a utilisé les deux tranches GGUF du catalogue et llama.cpp b13077 Linux arm64. La deuxième voie utilise le service NVFP4 sur GB10. La compilation Windows x64 est croisée. Le parcours CUDA physique Windows reste à qualifier. Les scripts de rejeu et les relevés expurgés sont remis à David avec le rapport local.
