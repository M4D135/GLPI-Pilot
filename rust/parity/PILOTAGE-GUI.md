# Pilotage et dossiers dans la fenêtre d’origine

Ce lot exécute les commandes dans le moteur Rust sur le relevé fictif de 60 tickets. Les fichiers de la fenêtre dans `web/` et le client de référence dans `src/` restent inchangés. Le contrôle automatique ajoute un scénario au programme de test Windows. Il passe par le pont de la fenêtre, sans remplacer la page ni ses gestionnaires.

## Périmètre

| Famille | Nouvelles commandes | Contrôle |
| --- | ---: | --- |
| Tickets et file personnelle | 11 | Sélection paginée, lecture liée, export annulé, comparaison, transmission, récurrence, doublons et ordre local |
| Historique et populations | 13 | Archivage, protection, comparaison, absences, mouvements, historique individuel et effectifs datés |
| Tableaux | 18 | Indicateurs et répartitions, filtres, pagination, sélection, journal, copie, présentation et échanges de dispositions |
| Préparation du matériel | 12 | Catalogue, kits, brouillons, enregistrement, état de préparation, aperçu imprimable et conflits |
| Requêtes | 9 | Champs, édition, prévisualisation, regroupements, résultats paginés, justification par ligne et suppression |

La commande de démarrage du pilotage et celle de relecture de la sélection existaient déjà. Pour la simulation, elles utilisent maintenant le relevé et les sélections courantes. Sur les 63 ajouts, 61 correspondent aux opérations partielles repérées dans les sources de l’interface et absentes de la fenêtre au départ. Les deux autres sont la fermeture d’un brouillon de matériel et le déplacement dans la file.

Les tests du profil technicien et du profil administrateur contrôlent les droits des 63 commandes. Aucune ne doit être publiée pour le demandeur. Le scénario WebView2 ouvre la page de pilotage et attend que ses sections soient visibles avant de capturer `pilotage-tickets.png`. Il appelle ensuite 60 commandes du lot via le pont JavaScript. Les changements de version du matériel et les lignes d’un transfert d’historique sont testés en Rust avec une modification injectée. Le contrôle ne doit pas écrire dans le presse-papiers du poste.

## Reproduire les références

Utiliser le client C# à la révision `b8b521dc998dc695e1e393f50fa58309617747ce` dans le banc de qualification isolé. Dans son répertoire `tests`, créer un dossier de travail vide et y copier seulement le projet `AssistantChecks/AssistantChecks.csproj` et le fichier de ce lot `tests/BoardsGuiReference/Probe.cs`. Le projet résout ses dépendances par chemins relatifs. Depuis ce dossier, définir `$repo` comme la racine du candidat et exécuter deux fois la sonde sans écraser les résultats.

```powershell
dotnet build AssistantChecks.csproj -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
foreach ($i in 1,2) {
    dotnet bin\Release\net10.0\AssistantChecks.dll "$repo\rust\parity\demo.json" "result-$i.json" "models-$i.json"
    if ($LASTEXITCODE) { throw "Échec de la sonde" }
}
Get-FileHash result-*.json,models-*.json
```

- `boards-gui.json` contient les résultats attendus au 1er mars 2024 à 16 h sur 60 lignes et les 30 indices pairs. Il est lu uniquement dans les tests. Les valeurs de 16 indicateurs sur le relevé et les indices des lignes de 16 indicateurs et six répartitions sur les deux sélections sont comparés. Les requêtes vérifient les mêmes 16 ensembles d’indices sur le relevé complet.
- `boards-models.json` contient les neuf modèles de composition de la référence. Le client les lit comme données de présentation, puis recalcule les résultats à partir des lignes. Le test ne certifie pas l’équivalence de chaque composant graphique.
- Les contrôles Windows passent par `cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored --nocapture`, puis par `rust/portal/Check.ps1` avec et sans `-Original` et avec et sans `-WithAssistant`. Le vérificateur de `tests/WindowsPortalReport` recoupe les mesures et rejette un échec, un droit incorrect ou l’absence d’une étape attendue. Ces essais utilisent les dépendances hors ligne du banc.

## Limites à conserver dans le suivi

Les dossiers et historiques de cette simulation restent en mémoire. La pièce jointe est le texte du ticket fictif. La page n’appelle aucun serveur GLPI et les essais de dialogue annulent avant le choix du fichier. Les conflits interpostes, la synchronisation, les requêtes de production, la conservation après redémarrage, la météo avancée et les composants indisponibles restent à qualifier. Les contrôles du pont ne reproduisent pas tous les clics d’un utilisateur. Les captures doivent être rapprochées de la référence pour conclure à l’identité visuelle.
