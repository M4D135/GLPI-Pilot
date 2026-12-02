# Contrôles de recherche GLPI en direct

Le parcours Chromium intercepte les requêtes vers des domaines réservés aux essais. Il vérifie le comptage, les filtres natifs, les changements de droits, l’ouverture des citations et les trois pages HTML GLPI 9.5 archivées dans `tests/fixtures/glpi95`.

Définir `GLPI_TEST_CHROMIUM` avec le chemin du navigateur, puis lancer `dotnet run --project tests/RelaisLiveChecks`.

Pour exercer le menu natif Select2, placer jQuery 3.5.1, Select2 4.0.13 complet et sa feuille CSS dans un dossier de test, respectivement sous les noms `jquery.js`, `select2.js` et `select2.css`. Le test vérifie les empreintes des trois fichiers avant de les servir à Chromium. Définir `GLPI_TEST_SELECT2_DIR` sur ce dossier pour inclure ces essais. L’option `-- --only-select2` exécute uniquement ce parcours. Les requêtes POST du composant utilisent une réponse de test qui reproduit le chargement paginé des choix du technicien. [Versions verrouillées par GLPI 9.5.13](https://github.com/glpi-project/glpi/blob/9.5.13/package-lock.json) · [jQuery](https://code.jquery.com/jquery-3.5.1.min.js) · [Select2](https://raw.githubusercontent.com/select2/select2/4.0.13/dist/js/select2.full.min.js) · [CSS](https://raw.githubusercontent.com/select2/select2/4.0.13/dist/css/select2.min.css)
