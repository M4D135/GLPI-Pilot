# Recherche publique de Relais

Dans **Relais • copies de fichiers**, un technicien ou un administrateur peut saisir des termes publics puis choisir l’une des commandes de recherche. Le champ est vidé au changement de commande. Il faut relire les termes exacts et confirmer avant chaque envoi. Aucun contenu de fichier, titre de colonne, ticket, élément de mémoire ou cookie GLPI n’est ajouté aux termes.

- **Learn et Wikipédia** consulte en parallèle les deux API de recherche au moyen du transport WinHTTP Rust déjà présent dans le projet. Endpoints fixes, sans redirection, authentification ou cookies. Le client lit uniquement les résultats JSON, jusqu’à 512 Kio par fournisseur, et affiche au plus quatre extraits par source avant dédoublonnage des URL. Si l’un des services échoue, l’autre reste utilisable. Aucune page de résultat n’est téléchargée par le client.
- **Ouvrir Bing** propose une recherche dans le navigateur par défaut, avec son propre historique et ses réglages de navigation.
- **Ouvrir une source** n’accepte que le numéro d’un résultat encore actif dans le volet. Le client montre l’adresse, demande une nouvelle confirmation et revérifie le site, la génération du navigateur, les droits et la durée de validité. Une autre recherche invalide les anciens liens. La fermeture du volet ou de la session supprime la sélection.

## Qualification sans envoi réseau

La référence C# 6.3.1 construit les URL ou refuse les termes et prononce les décisions d’admissibilité sans ouvrir de navigateur. Les tests comparent 40 saisies, dont 16 acceptées, et 17 adresses dont cinq acceptées. L’entrée doit aussi satisfaire les contraintes de la commande de l’interface, notamment l’absence d’espaces aux extrémités.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/PublicReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/public.json"
if ((Get-FileHash "$dir/public.json").Hash -ne (Get-FileHash rust/parity/public.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les tests Rust injectent des réponses synthétiques et vérifient le rendu texte, les balises, les doublons, les plafonds, la panne partielle ou totale, l’expiration, la révocation des liens et l’annulation avant envoi. L’essai Windows vérifie le blocage des trois commandes pendant la simulation. Les points d’accès réels et l’ouverture du navigateur externe ne sont pas exercés par ces tests.

## Limites

Le filtrage local écarte des identifiants, noms, coordonnées et formulations sensibles. Il est volontairement restrictif sur les termes relatifs aux secrets et ne garantit pas la détection de données personnelles en texte libre. Les caractères HTML courants et numériques sont pris en charge dans les extraits. La synthèse avec le modèle, le rappel mémoire et l’orchestration OpenCode restent à comparer. L’annulation écarte la réponse et empêche un envoi qui n’a pas démarré. Une requête déjà transmise ne peut pas être rappelée.
