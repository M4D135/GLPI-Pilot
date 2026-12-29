# Vérification hors ligne des quatre parcours Windows

Un dernier mot « PASS » peut coexister avec des commandes sans gestionnaire. Ce contrôle relit le journal complet des deux parcours de la fenêtre d’origine. Il exige en particulier des réponses réussies pour le catalogue, les paramètres de génération, les guides, la mémoire et le diagnostic du composant KBZA. Il compte aussi les autres appels avec et sans modèle dans les deux colonnes de succès et les deux colonnes d’erreurs. Seuls les noms et les compteurs des opérations sont reproduits.

Le contrôle s’applique aux journaux de [la recette du client Windows](../../rust/parity/RELAIS.md). Il exige les 537 noms de la révision testée, les indicateurs du registre, le retour au bureau en fin de parcours, les marqueurs de nettoyage et la présence de six captures de la fenêtre, dont la carte des tickets, l’aperçu et le planning. Il vérifie les processus observés par le banc. Cette observation ne recense pas toutes les dépendances possibles et ne certifie pas la parité visuelle.

Depuis la racine du dépôt, sur un poste Windows avec Rust, définir `$reports` comme chemin absolu du dossier des rapports. Dans l’archive de ce lot, ce dossier contient `revision9-all.log`, `window-revision9`, `window-revision9-ai`, `window-revision9-gui` et `window-revision9-gui-ai`.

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
    & $exe $reports revision9 (Join-Path $reports 'revision9-all.log')
    if ($LASTEXITCODE) { throw 'Recette incomplète' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
```

Le [parcours de terrain](../../rust/parity/TOURNEES-GUI.md) vérifie que les 64 commandes de ce lot sont inscrites et accessibles aux techniciens et administrateurs. Les profils demandeurs ne doivent en voir aucune. Cette vérification porte sur les déclarations du registre. Seuls les appels comptabilisés comme réussis sont confirmés par exécution. Pour la création et la sauvegarde, chaque parcours graphique doit réussir une opération et signaler exactement le refus prévu lors de la tentative négative. Une erreur quelconque ne suffit pas.

Les 64 commandes du lot doivent être exercées dans chacun des deux parcours de la fenêtre d’origine. La copie des identifiants doit retourner uniquement « Copie annulée. » après préparation en mémoire du contenu Windows. Les trois commandes d’export préparent leur contenu sans ouvrir le dialogue système et répondent avec une annulation explicite. La commande de départ doit encore constater l’absence d’un briefing. Les tests de conversion et d’écriture sur disque utilisent séparément un dossier temporaire dédié.

Les tests du vérificateur inversent séparément les cinq indicateurs de chacune des 64 commandes. Ils écartent aussi un message incorrect, un refus supplémentaire et l’absence de réussite avant le refus.

L’ancien contrôle négatif utilisait les quatre relevés intermédiaires du lot précédent avec le nom de passage `models`. Ils se terminaient tous par « PASS » et le vérificateur signalait bien l’absence de réponse pour les réglages de génération. Les vérifications opèrent sur des documents de test. Aucune connexion au portail ni lecture de fichiers de compte.
