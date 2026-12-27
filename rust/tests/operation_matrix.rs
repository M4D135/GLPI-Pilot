//! The table is a review ledger, not an assertion of endpoint parity.
#[test]
fn every_operation_has_one_reviewable_status() {
    let list = include_str!("../parity/operations.txt");
    let table = include_str!("../parity/operations.tsv");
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
}
