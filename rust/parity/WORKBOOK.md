# Paramètres du pilotage dans la fenêtre d’origine

Ouvrir Réglages, puis Pilotage et « Seuils, équipes et règles météo ». Le bouton « Reprendre les paramètres d’un classeur Excel » appelle le sélecteur Windows. L’aperçu indique les cartes visibles, les sites à ajouter ou mettre à jour et les notes avant confirmation. Il expire au bout de 20 minutes. L’application relit le classeur et vérifie aussi la révision, le profil et les paramètres courants. Une nouvelle proposition invalide la précédente.

Les paramètres métier du client Rust sont chiffrés sur ce poste avec DPAPI dans `pilotage-v1.bin`. Une modification concurrente empêche le remplacement. L’exercice travaille sur la copie en mémoire et restaure les paramètres précédents à la sortie. Les profils demandeurs n’accèdent pas à l’import. Le panneau peut également conserver les règles et les sites saisis manuellement. Il préserve les informations de site qui ne sont pas modifiables depuis ce panneau.

## Portée

Le lecteur Rust ouvre les XLSX et XLSM locaux en mémoire sans exécuter de programme. Il recherche jusqu’à quatre feuilles visibles Paramètres, Paramétrage ou Parameters et examine les 8 192 premières lignes et 32 premières colonnes. Les lignes de règles masquées donnent des cartes masquées. Les seuils de la feuille doivent être entiers et ordonnés. La fraîcheur B6 requiert la signature météo. L’import rapproche les sites par identifiant ou nom normalisé non ambigu et conserve les données géographiques existantes.

L’import reste partiel. Le lecteur Office partagé impose 50 Mio au maximum pour le fichier, 128 Mio décompressés et 2 048 entrées. Les cellules de paramétrage à formule sont refusées. La visibilité déduite des étiquettes dans les dessins Excel, les correspondances Unicode rares, les anciens classeurs aux adresses non ordonnées et les tableaux de bord personnalisés ne sont pas qualifiés. Les informations de site du pilotage et le stockage des outils géographiques restent distincts.

## Vérification Windows

Le témoin est le commit C# `b8b521dc998dc695e1e393f50fa58309617747ce` (6.3.1). Reprendre le protocole de [la sonde de contributions](CONTRIBUTIONS.md) avec `tests/WorkbookReference/Probe.cs`, `rust/parity/workbook.json` et un second résultat distinct. La sonde crée un paquet Open XML minimal avec des cellules fictives, passe par Inspect et ApplyTo et supprime son propre répertoire temporaire. Deux compilations doivent produire le même JSON, classeur inclus. Les tests comparent les trois règles et leurs identifiants .NET, la visibilité, les seuils, la note, les sites et les alias fusionnés. Le second scénario vérifie le refus de deux seuils égaux.

```bat
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml workbook
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
cargo clippy --locked --workspace --all-features --all-targets --manifest-path rust\Cargo.toml -- -D warnings
```

En contrôle interactif sur le bureau HP, le sélecteur de fichiers est remplacé par le classeur fictif du témoin dans le dossier du test. Le parcours ouvre le panneau, enregistre une règle, vérifie la relecture du fichier protégé, ouvre l’aperçu d’import, confirme puis relit les paramètres. Ce test n’automatise pas la boîte Windows de choix du fichier.
