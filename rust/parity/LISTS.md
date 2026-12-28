# Listes locales et simulations

Dans le client Windows, choisir **Listes locales et simulations** avec un profil technique. Saisir le chemin absolu d’un fichier local CSV, TSV, TXT ou XLSX, ou laisser vide pour le choisir dans la fenêtre Windows. Préparer l’aperçu puis choisir **Ouvrir après aperçu**. La sélection est à usage unique et expire après vingt minutes. La lecture se fait en mémoire, avec contrôle SHA-256 du contenu avant activation. En cas de refus, la liste précédente reste ouverte.

La liste et sa simulation ont chacune leurs propres filtres, panier de 10 000 lignes et affectations de colonnes. Quitter la simulation rétablit la liste. Changer de volet, fermer la session ou choisir **Fermer les vues** abandonne les listes en mémoire et leurs paniers. Les [copies hors connexion](CACHE.md) conservées sur demande ont leur propre commande d’effacement. Aucun import ne devient un relevé vérifié. Les lignes importées ne rejoignent ni le journal de tickets ni la bibliothèque, et ne déclenchent aucune écriture GLPI.

- Rechercher dans les cellules puis parcourir les résultats par pages de 25. Pour ajouter au panier, saisir les numéros de ligne d’origine, par exemple `3,5,8`. Lire une cellule de la sélection avec `3;2` pour la deuxième colonne de la ligne 3.
- Examiner les correspondances automatiques, y compris les ambiguïtés. Préparer par exemple `{"id":"Numéro","title":"Objet"}` et appliquer dans les cinq minutes après relecture. Le JSON remplace les seules affectations manuelles de cette liste. Utiliser `{}` pour les retirer.
- Les exemples montrent les six premières valeurs par rôle. Les contrôles de présence et diversité et l’export s’appliquent à toute la sélection. L’export en clair demande confirmation et refuse l’écrasement. Les cellules susceptibles d’être traitées comme des formules sont neutralisées par le moteur de copie.

## Vérification croisée

`tests/ListsReference/Probe.cs` exerce le lecteur et le résolveur de colonnes du C# 6.3.1 sans modification du dépôt d’origine. Les 22 entrées synthétiques comprennent les encodages UTF-8, UTF-16 dans les deux sens et Windows-1252, les cellules multilignes, les noms réservés, la colonne terminale vide, les guillemets, les séparateurs concurrents et les faux CSV. Les tests comparent les colonnes et toutes les cellules de quatorze listes ainsi que huit refus. La ligne vide physique est ignorée. Une cellule vide délimitée par deux guillemets représente une ligne, y compris à la fin du fichier. Le fichier `rust/src/copies/lists/roles.json` reprend les 33 rôles et 147 alias de `DashboardService.cs`. Sur douze configurations, les tests comparent les 396 affectations, y compris rôle, index, en-tête et état.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ListsReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/lists.json"
if ((Get-FileHash "$dir/lists.json").Hash -ne (Get-FileHash rust/parity/lists.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les essais Rust ajoutent la vérification des indices après filtrage, l’expiration à la seconde 1 200, le refus de sélection modifiée ou périmée, le filtrage, la restitution après simulation, la neutralisation dans le CSV et la relecture d’une sélection en XLSX. Le scénario de bureau couvre aussi l’annulation de l’export et vérifie que l’adresse du portail et le compteur de soumissions restent inchangés.

## Limites

Le lecteur Rust réutilise les bornes du moteur de copie, avec 16 Mio, 100 000 lignes, 256 colonnes, un million de cellules, 32 767 caractères par valeur et 500 caractères par en-tête. Le lecteur Excel se limite à la première feuille visible et ignore formules et données masquées. Pas de XLSM, choix manuel de feuille ou ligne d’en-tête, reprise du profil Excel, conversion locale des dates et nombres, cache du fichier, enrichissement géographique ni activation dans les tableaux de bord. Le volet local ne remplace pas le contexte du navigateur. Les dialogues, l’affichage et les parcours complets C# restent à comparer.
