# Relais en direct dans la fenêtre d’origine

Le client Rust embarque les mêmes pages de `web/`. Dans **Données**, enregistrer une source GLPI HTTPS. Avec un profil technicien ou administrateur, choisir **Se connecter à GLPI** dans Relais, confirmer l’adresse et se connecter dans la fenêtre privée. Ouvrir la liste des tickets. La saisie du mot de passe reste dans la fenêtre GLPI. Aucun identifiant ne transite par le pont de l’interface locale.

Après le relevé, une demande comme `bobine;2026-03-01;2026-03-31` cherche dans le titre, la description et les échanges publics. Pour un suivi, les bornes inclusives portent sur sa date. La réponse présente au plus douze tickets. Une fiche incomplète ou contenant un passage privé ou ambigu est écartée. La sélection exige une citation du dernier tour. Le client reconstruit l’adresse depuis la source approuvée puis relit la fiche et contrôle le profil et l’entité. Il sélectionne le passage seulement quand la fiche reste identique et que le passage est unique dans le document principal. Ouvrir la fiche quitte la recherche. Fermer la fenêtre privée libère la connexion.

Une demande interrompue peut fournir un nombre d’extraits, être abandonnée ou être relue une seule fois dans les cinq minutes. La relecture nécessite la même session et conserve uniquement les fiches vérifiables. Changer de rôle, d’entité ou de source invalide le relevé. L’oubli confirmé ferme le relevé en mémoire. Les archives persistantes ne sont pas effacées.

## Comparer la reprise avec le client publié

La référence est `06d3832239ec3c4dc84754031cbad3829ff09bd5`. Le [banc C#](../../tests/LiveRecoveryReference/Check.ps1) vérifie l’empreinte de `PilotApplication.RelaisTurn.cs`, extrait les deux méthodes originales de conservation et de reprise, puis les exécute sur des doubles du navigateur, de l’index et du profil. Le test Rust compare les treize réponses de [live-recovery.json](live-recovery.json), y compris le nombre annoncé, les extraits retenus et un second essai.

```powershell
$ref = Join-Path $env:TEMP ("live-" + [guid]::NewGuid().ToString('N') + ".json")
./tests/LiveRecoveryReference/Check.ps1 -OutFile $ref
cargo test --manifest-path rust/Cargo.toml --locked --offline -p pilot-portal ui::collect::live
cargo test --manifest-path rust/Cargo.toml --locked --offline -p pilot-portal ui::original::catalogue::store
```

Le contrôle couvre le texte, l’auteur, la date, la confirmation, le caractère privé ou ambigu, une disparition, le maintien d’un seul des deux passages, l’abandon, une autre requête, l’expiration, le demandeur et le cas inchangé. Le retrait des modèles est testé séparément sur des fichiers factices. Une nouvelle demande de plan et toute tentative de retrait consomment la confirmation précédente. Le verrou du catalogue, les fichiers étrangers, l’expiration, la révision et le choix actif sont contrôlés de nouveau avant le retrait.

## Recette WebView2 isolée

Après construction du client avec `rust/portal/Package.ps1`, avant ajout des modèles, utiliser un dossier de rapport neuf.

```powershell
./rust/portal/Check.ps1 -Client "$client/pilot-portal.exe" -Reports "$reports/live" -InteractiveDesktop -Live
```

Ce parcours supplémentaire intercepte les ressources WebView2 pour `glpi.invalid`, lit deux fiches, exerce l’abandon, une reprise avec nouvelle lecture, le filtre de date et la sélection du mot « Bobine » dans le ticket 75. Il vérifie qu’aucun POST n’a été envoyé. Il utilise le contrôleur privé et le lecteur de l’interface d’origine directement. Ce parcours ne compte pas comme un clic réussi dans la mesure des quatre fenêtres standards.

## Limites

La connexion en production, le SSO et les écrans de connexion propres aux installations restent à qualifier. Les essais ne couvrent ni la rédaction IA interrompue en cours de génération, ni la suppression du brouillon d’action associé, ni l’intégralité de l’index historique C#. La recherche directe ne traite pas les dimensions, les recherches d’objets et les écritures. L’adaptateur DOM de sélection reprend celui de la version publiée dans `BrowserRelaisLive.HighlightRelaisAsync`. Le rendu de l’interface repose toujours sur WebView2. Les fonctions concernées gardent un statut partiel.
