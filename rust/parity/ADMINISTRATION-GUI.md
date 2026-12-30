# Administration et partage dans la fenêtre d’origine

Le client Windows utilise les formulaires existants de `web/js/pages/library.js`. Le profil administrateur voit les boutons de maintenance. Le pont Rust contrôle aussi les droits pour les appels directs. Les exercices et les fenêtres de test n’administrent aucune base réelle.

## Ce que fait chaque commande

| Commandes | Comportement côté Rust | Limite de la preuve |
| --- | --- | --- |
| `admin.sites.export`, `update.sites.preview`, `update.sites.page`, `update.sites.apply` | Export des 21 colonnes et du manifeste. Comparaison paginée. Confirmation liée au site, à la révision, au profil et aux octets reçus. Sauvegarde chiffrée et relecture après écriture. | La référence `patch.json` couvre trois lignes. Les tests de stockage et de refus s’exécutent sous Windows. |
| `admin.local.preview`, `admin.local.reset` | Comptage par site, aperçu valable dix minutes, contrôle de la révision et du contenu, confirmation native à usage unique, copie chiffrée puis relecture. Le cache d’équipe est facultatif. | Deux scénarios comparés au C# 6.3.1 dans `reset.json`. Les fichiers SQLite du client historique restent à leur place. |
| `admin.postgres.prepare` | Compte technique distinct, vérification TLS du serveur, schémas de tickets et d’équipe, vues de consultation et droits. Les identifiants administratifs restent dans l’opération. | Analyse du SQL et tests des paramètres. Il reste à qualifier la création sur un serveur vierge et les permissions effectives. |
| `library.get`, `library.folder.pick`, `library.sharedFolder.pick`, `library.settings.save` | Droits, contenu, choix Windows des emplacements et réglages par installation. Les données existantes restent dans leur dossier si on change de copie locale. | Le partage doit déjà être initialisé. Les formats de dates sont enregistrés. La collecte automatique complète reste à qualifier. |
| `library.connection.test`, `library.sync`, `library.tick` | Vérification du registre, réception puis envoi des changements en attente. L’échéance dépend de l’autorisation donnée dans la session. | Deux postes fictifs utilisent un dossier commun. La connexion PostgreSQL du GUI reste à qualifier sur le HP. |

La réinitialisation opère sur `replica_v1` et le cache d’équipe du site. Elle préserve les destinations, les réglages de collecte, les notes personnelles, les sites et les fichiers de tournée. Les titres, index et fiches dérivées des tickets sont retirés. Une copie de `tickets.redb` et une de `workspace.v1` se trouvent dans le même sous-dossier de `Backups`. La fenêtre affiche le chemin et le SHA-256 du premier fichier. Ces copies dépendent du compte Windows d’origine. Elles ne constituent pas une archive portable. Le cache d’équipe est rétabli si la validation de la transaction de tickets échoue. Une coupure électrique entre les deux écritures reste un risque. La restauration de cette paire depuis la fenêtre reste à réaliser.

La connexion PostgreSQL exige `VerifyFull`. Toute demande de mémorisation permanente du mot de passe est refusée. Une erreur de synchronisation, un changement de source, une réinitialisation ou le passage en démonstration révoquent l’autorisation automatique. Les transmissions de tickets et de contributions ont leurs propres accusés de réception. Un envoi peut avoir réussi avant l’interruption du suivant.

## Reproduire les essais

Les commandes partent de la racine du dépôt. Le script de comparaison extrait uniquement les dépendances du scénario dans un répertoire temporaire de `rust/target`. Il compile le code C# du commit `b8b521dc998dc695e1e393f50fa58309617747ce` avec le projet AdministrationChecks et une entrée de test dédiée. Il utilise .NET 10, Python 3, Git et tar. La commande ordinaire vérifie la référence sans la régénérer.

```sh
python3 rust/parity/reset/compare.py
```

Sous Windows, avec les ressources de la référence 6.3.1 pour la suite complète, exécuter les filtres suivants pour isoler les scénarios. Ils utilisent des dossiers fictifs et le chiffrement du compte de test.

```powershell
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal library::reset
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal library::sharing
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal admin_backup
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal patch::portal
cargo test --manifest-path rust/Cargo.toml --locked -p pilot-portal central::provision
```

Le contrôle C# compare les compteurs avant et après, les deux choix de conservation de l’équipe, le rejet d’un bilan périmé et du rejeu, la présence du ticket sauvegardé, la vérification du condensat et la conservation d’un fichier témoin. Il ne compare ni les octets de deux formats différents ni le texte de tous les messages. Les opérations restent partielles.

Le script `rust/portal/Check-Postgres.ps1 -Bin <dossier-des-binaires>` est réservé au banc HP autorisé en boucle locale. Il contrôle l’identité du cluster jetable avant le test de la base existante. En son absence, le succès du test `postgres_roundtrip` couvre seulement les gardes locales. Le parcours TLS du formulaire, BGE sur CPU et les deux parcours interactifs de la fenêtre complète exigent une recette distincte.
