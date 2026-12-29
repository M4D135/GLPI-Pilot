//! The table is a review ledger, not an assertion of endpoint parity.
#[test]
fn every_operation_has_one_reviewable_status() {
    let list = include_str!("../parity/operations.txt");
    let table = include_str!("../parity/operations.tsv");
    let mut ports = std::collections::BTreeMap::new();
    let mut proofs = std::collections::BTreeMap::new();
    let mut seen = std::collections::BTreeSet::new();
    let mut lines = table.lines().skip(1);
    for op in list.lines() {
        let line = lines.next().expect("operation missing");
        let cols: Vec<_> = line.split('\t').collect();
        assert_eq!(cols.len(), 7, "{line}");
        assert_eq!(cols[0], op);
        assert!(seen.insert(op));
        let (reference, n) = cols[1].rsplit_once(':').unwrap();
        let n = n.parse::<usize>().unwrap();
        assert!(reference.ends_with(".cs") && n > 0);
        let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .parent()
            .unwrap();
        if root.join("src/GlpiPilot/Runtime").is_dir() {
            let found = std::fs::read_to_string(root.join(reference)).unwrap();
            assert!(
                found
                    .lines()
                    .nth(n - 1)
                    .is_some_and(|line| line.contains(&format!("\"{op}\""))),
                "stale reference {op} in {reference}"
            );
        }
        assert!(matches!(cols[2], "portée" | "partielle" | "non portée"));
        assert_eq!(cols[2] == "non portée", cols[3] == "—");
        assert!(matches!(
            cols[5],
            "non" | "partielle" | "interopérabilité" | "complète"
        ));
        assert_eq!(cols[5] == "non", cols[6] == "—");
        *ports.entry(cols[2]).or_insert(0usize) += 1;
        *proofs.entry(cols[5]).or_insert(0usize) += 1;
        if cols[5] == "partielle" {
            let proof = cols[6].split_whitespace().next().unwrap();
            let name = proof.strip_prefix("parity/").unwrap_or(proof);
            assert!(
                name.ends_with(".json") && !name.contains(['/', '\\']),
                "{op}"
            );
            assert!(
                std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
                    .join("parity")
                    .join(name)
                    .is_file(),
                "missing reference data for {op}"
            );
        }
        if cols[2] == "non portée" {
            assert_eq!(cols[5], "non")
        }
        if cols[3] != "—" {
            let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
                .join("portal/src")
                .join(cols[3]);
            assert!(path.is_file(), "source missing for {op}")
        }
    }
    assert!(lines.next().is_none());
    assert_eq!(seen.len(), 537);
    let doc = include_str!("../parity/LECTURE.md");
    for (name, label) in [
        ("portée", "Portée"),
        ("partielle", "Partielle"),
        ("non portée", "Non portée"),
    ] {
        assert!(
            doc.contains(&format!(
                "| {label} | {} |",
                ports.get(name).copied().unwrap_or_default()
            )),
            "stale {name} count"
        )
    }
    assert!(doc.contains(&format!(
        "{} opérations ont des comparaisons partielles",
        proofs["partielle"]
    )));
    assert!(doc.contains(&format!("Les {} autres", proofs["non"])));
    assert_eq!(
        proofs["interopérabilité"], 3,
        "review the interoperability paragraph"
    );
    assert!(
        !proofs.contains_key("complète"),
        "review the claim about full parity"
    );
}
