# Relevés partagés et versions concurrentes

Ouvrir Réglages, puis Démonstration. Dans Données, ouvrir Échanges de l’équipe, puis Comparer et choisir. La proposition fictive modifie le titre du dernier ticket. Les deux versions peuvent être exportées dans un nouveau fichier JSON. Une décision s’applique au relevé complet. Ouvrir ensuite Relevés partagés, puis Utiliser ce relevé. L’exercice garde le panier, les notes et les interventions aux mêmes numéros de tickets.

## Ce qui fonctionne

- L’identité des documents, le type, les limites, l’empreinte des données et la révision sont contrôlés. L’aperçu d’un relevé contient date, taille du tableau et empreinte. Les deux versions entières restent disponibles pour l’export avant décision. L’export demande une confirmation et ne remplace aucun fichier.
- Le lecteur vérifie l’URL publique et les paramètres, les identifiants de provenance, les limites déclarées, le flux gzip et son empreinte SHA-256, puis les dimensions. Le lecteur de listes Rust conserve ses propres limites plus strictes, dont 100 000 lignes, 256 colonnes et un million de cellules.
- Le choix précise la révision attendue. Une version modifiée, une décision déjà prise ou un autre périmètre de tickets provoque un refus. Le contenu, les versions et la sélection changent ensemble après validation. Les données de démonstration sont en mémoire et ne sont jamais transmises à un serveur.
- Les demandeurs n’ont pas ces commandes. Les profils technique et administrateur passent par le contrôle du profil actif.

## Preuves et limites

Deux compilations du témoin de tests/BusinessReference/Probe.cs, utilisé comme point d’entrée dans une extraction isolée d’AssistantChecks 6.3.1 b8b521dc998dc695e1e393f50fa58309617747ce, produisent business.json à l’identique. Le témoin crée une base SQLite éphémère, archive deux versions de compétences, acquitte le conflit, puis crée et relit un relevé de deux tickets. Le test Rust compare l’identifiant du conflit, son résumé, la nouvelle révision, le passage en attente, le retrait de la liste des conflits, le résumé des relevés et leurs cellules. Il rejoue le refus d’une empreinte incohérente. La lecture conserve le saut de ligne dans les suivis.

```powershell
cargo test --locked --manifest-path rust\portal\Cargo.toml business_
cargo test --locked --manifest-path rust\portal\Cargo.toml original
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored
```

Tous les gestionnaires du bloc sharing sont classés partiels. L’exercice porte sur deux observations synthétiques de 60 tickets, à identifiants et ordre constants. La fusion des autres types métier, le raccordement des choix au registre réel, la persistance entre postes, la compatibilité des nombres décimaux .NET hors cas testés et les autres variantes d’URL restent à qualifier. Le test de bureau n’actionne pas la boîte Windows d’export, les octets sont vérifiés en mémoire. Aucun nouveau test PostgreSQL réel.
