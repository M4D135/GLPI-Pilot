# Vérification hors ligne des quatre parcours Windows

Un dernier mot « PASS » peut coexister avec des commandes sans gestionnaire. Ce contrôle relit le journal complet des deux parcours de la fenêtre d’origine. Il exige en particulier des réponses réussies pour le catalogue, les paramètres de génération, les guides, la mémoire et le diagnostic du composant KBZA. Il compte aussi les autres appels avec et sans modèle dans les deux colonnes de succès et les deux colonnes d’erreurs. Seuls les noms et les compteurs des opérations sont reproduits.

Le contrôle s’applique aux journaux de [la recette du client Windows](../../rust/parity/RELAIS.md). Il exige les 537 noms de la révision testée, les indicateurs du registre, le retour au bureau en fin de parcours, les marqueurs de nettoyage et la présence de trois captures de la fenêtre. Il vérifie les processus observés par le banc. Cette observation ne recense pas toutes les dépendances possibles et ne certifie pas la parité visuelle.

Depuis la racine du dépôt, sur un poste Windows avec Rust, définir `$reports` comme chemin absolu du dossier des rapports. Dans l’archive de ce lot, ce dossier contient `relstat-all-b.log`, `window-relstat`, `window-relstat-ai`, `window-relstat-gui` et `window-relstat-gui-ai`.

```powershell
$check = 'tests\WindowsPortalReport\main.rs'
$exe = Join-Path $env:TEMP (([guid]::NewGuid().ToString('N')) + '.exe')
$flags = @('--edition', '2024', '-D', 'warnings')
if ((rustc -vV) -match 'host: x86_64-pc-windows-gnu') {
    $flags += @('-Clink-self-contained=yes', '-Clinker=x86_64-w64-mingw32-clang.exe')
}
try {
    rustc @flags --test $check -o $exe
    if ($LASTEXITCODE) { throw 'Compilation des contrôles' }
    & $exe
    if ($LASTEXITCODE) { throw 'Autocontrôles' }
    rustc @flags $check -o $exe
    if ($LASTEXITCODE) { throw 'Compilation du vérificateur' }
    & $exe $reports relstat (Join-Path $reports 'relstat-all-b.log')
    if ($LASTEXITCODE) { throw 'Recette incomplète' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
```

Le contrôle négatif utilise les quatre relevés intermédiaires du lot précédent avec le nom de passage `models`. Ils se terminaient tous par « PASS » et le vérificateur signale bien l’absence de réponse pour les réglages de génération. Le contrôle final doit accepter les quatre relevés de la version corrigée. Les vérifications opèrent sur des documents de test. Aucune connexion au portail ni lecture de fichiers de compte.
