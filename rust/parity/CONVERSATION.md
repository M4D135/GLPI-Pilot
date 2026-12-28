# Relais, chat technique et vocabulaire

## Parcours local

Dans l’assistant du client Windows, indiquer un site et sélectionner un profil technique. **Charger le chat technique** affiche la fiche et place son JSON dans la saisie. Modifier les champs `name`, `context` et `rules`, garder la révision, puis sélectionner **Enregistrer le chat technique** et contrôler l’aperçu. Le dialogue courant est effacé à la sauvegarde. Exemple fictif pour un site sans préférence enregistrée

```json
{"revision":1,"name":"Support","context":"Poste de démonstration Windows.","rules":"Réponse courte en français."}
```

Le fichier est protégé par DPAPI et propre au site et à l’utilisateur Windows. Les profils Technicien et Administrateur de ce poste partagent ce réglage. Le demandeur ne lit pas la fiche. Pour revenir au comportement initial, recharger la dernière révision, remettre le nom « Chat technique » et vider le contexte et les règles. Garder les préférences exemptes de données personnelles et de secrets.

Seule la génération locale à partir d’une fiche de dépannage utilise ces préférences. La sélection de la source et le traitement prioritaire des alertes restent indépendants. La rédaction reçoit des données JSON séparées de la consigne système. Le modèle ne dispose d’aucune commande de navigation ou d’écriture. La limite existante de 8 192 octets s’applique à l’ensemble question, fiche et préférences. En cas de dépassement, l’opération est refusée sans tronquer la source. Les réponses aux tickets, les profils demandeurs, les parcours OpenCode et les documents n’utilisent pas ce nouveau réglage.

**Corriger une définition** prend par exemple `RPV;réseau privé virtuel` pour une entrée existante. La nouvelle définition remplace l’ancienne après aperçu et confirmation. Le bouton d’aperçu avant oubli ne supprime rien. L’export en texte clair crée un nouveau fichier local `.txt` en UTF-8 avec indicateur d’ordre des octets. Il ne contient que les définitions actives, sans compte, dialogue ni historique. Les versions antérieures et les autres types de mémoire de la référence restent à porter.

## Comparer sur Windows

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/ConversationReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/conversation.json"
if ((Get-FileHash "$dir/conversation.json").Hash -ne (Get-FileHash rust/parity/conversation.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La sonde utilise `RelaisChatPolicy.Snapshot` pour sept profils fictifs et `RelaisMemoryRules.Checked` pour cinq modifications de sens. Les tests comparent les valeurs normalisées et les refus. Les vérifications de droits, persistance, version périmée, conservation du contenu de la fiche et absence de modification sur erreur sont propres au client Rust. Le contrôle de fenêtre vérifie le formulaire et l’aperçu sans sauvegarde. Le parcours avec modèle utilise un profil fictif écrit dans l’espace de simulation et contrôle le refus du profil demandeur. Le texte généré n’est pas évalué mot pour mot.
