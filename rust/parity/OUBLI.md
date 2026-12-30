# Vérifier l’oubli des définitions

La fenêtre de l’assistant conserve le parcours de confirmation d’origine. Un technicien ou un administrateur choisit une définition du site actif. L’aperçu indique ce qui serait supprimé, y compris les versions remplacées. Il montre au plus 30 entrées et annonce le total complet. Les définitions n’ont pas de date de création dans le format Rust existant. Les dates disponibles pour leurs versions sont celles du remplacement.

La confirmation vaut dix minutes pour la sélection et le profil courants. Le client exige la confirmation du GUI et la validation de la fenêtre native. Après validation, il recontrôle la source, le profil, le verrouillage et le délai avant de remplacer le fichier chiffré du poste. Une demande périmée ou déjà exécutée exige un nouvel aperçu. Aucun apprentissage automatique n’est activé.

## Reproduire sur des exemples fictifs

Depuis la racine du dépôt, sur Windows avec .NET 10, Edge et la chaîne Rust configurée pour le client.

```powershell
$actual = Join-Path $env:TEMP ('oubli-' + [guid]::NewGuid().ToString('N') + '.json')
./tests/LiveRecoveryReference/Check-Memory.ps1 -OutFile $actual
$expected = Get-Content -Raw -Encoding utf8 rust/parity/memory-preview.json
$observed = Get-Content -Raw -Encoding utf8 $actual
if ($observed.Replace("`r`n","`n").TrimEnd() -cne $expected.Replace("`r`n","`n").TrimEnd()) { throw "Aperçus divergents" }
$env:GLPI_TEST_CHROMIUM = (Resolve-Path "${env:ProgramFiles(x86)}/Microsoft/Edge/Application/msedge.exe").Path
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal -- --nocapture original::memory
```

La sonde vérifie les empreintes des quatre sources de la version 6.4.0, révision `06d3832`. Elle exécute les méthodes C# de présentation de l’aperçu et de confirmation. Un stockage fictif fournit les lignes déjà sélectionnées et le nombre retiré. La vérification compare les compteurs, la limite d’affichage, la distinction entre versions actives et remplacées, l’absence de confirmation, l’expiration et le refus d’une deuxième utilisation.

Le test Rust retire une définition et sa version d’un vocabulaire fictif de 33 termes, puis vérifie la présence des 32 autres termes. Un test sur disque refuse l’écriture au moment du remplacement et vérifie que le contenu précédent est lisible. Dans Edge, le module JavaScript d’origine reçoit des réponses Rust par un pont d’essai, affiche l’ancienne version, annule et confirme une seule fois.

La comparaison reste partielle pour les trois commandes. Elle ne couvre pas le stockage SQLite C#, les notes et propositions en attente, l’effacement d’une seule version ancienne, les données endommagées ou les souvenirs du profil demandeur. Aucun essai ne porte sur un profil de production.
