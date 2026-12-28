# Apprentissage manuel et retours sur les solutions

## Essayer les commandes

Dans l’assistant du client Windows, avec un profil technique, choisir **Propositions • préparer une définition**. Exemple de saisie fictive, `RPV;réseau privé virtuel`. Afficher la liste et recopier l’identifiant dans l’action Accepter ou Écarter. La préparation ne modifie pas le vocabulaire. L’acceptation vérifie à nouveau la définition et le site puis exige une confirmation. Le refus de la confirmation laisse la proposition en attente. L’action Écarter retire uniquement la proposition indiquée.

Le contenu de chaque proposition est protégé par DPAPI dans la fenêtre. La liste est limitée à 20, avec une durée de 12 h. Une demande sur une autre installation ou avec un autre rôle écarte les anciennes propositions. La déconnexion ferme la liste. La recherche locale conserve son apprentissage manuel.

Dans la bibliothèque, choisir **Solution • a fonctionné** ou **Solution • sans effet**. Entrer le numéro du ticket, un point-virgule et la question. Vérifier la révision, le titre, la solution publique et la question avant de confirmer. Les commandes de consultation et d’oubli reprennent la même saisie. L’avis apparaît dans la confirmation avant d’interroger la solution. Il ne modifie ni la solution de référence ni le texte envoyé au modèle.

Le dossier doit être reçu, résolu ou clos, complet, sans conflit et avec une unique solution publique réutilisable. Un changement de révision, de titre ou de solution empêche la réutilisation de l’avis précédent. Le fichier du site contient une version et au maximum 500 associations entre empreinte et avis, sous chiffrement Windows. La question et la solution en clair ne sont pas ajoutées à ce fichier. La nouvelle valeur remplace un avis opposé. Une répétition identique reste sans effet.

## Qualification

La sonde utilise le validateur et la normalisation C# de la version 6.3.1. Elle vérifie dix formulations et simule en mémoire six transitions selon la règle de remplacement. Les tests natifs vérifient en plus la sélection d’une solution depuis la bibliothèque fictive, la correction, l’absence du texte dans les données sérialisées, la dérive de révision, la concurrence et les droits. Le contrôle de fenêtre vérifie l’annulation de l’apprentissage puis le rejet de la proposition.

Ce périmètre ne couvre pas la mémoire vectorielle, les votes des demandeurs, la correction sur plusieurs installations ou la propagation aux autres utilisateurs. Les avis des anciennes révisions ne sont pas migrés. Le test de remplacement ne lance pas le service C# de stockage.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/FeedbackReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/feedback.json"
if ((Get-FileHash "$dir/feedback.json").Hash -ne (Get-FileHash rust/parity/feedback.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
