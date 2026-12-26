//! Inventory, not an authorization list. Simulation-only routes are included.
//! This reference can only shrink once a real replacement has been verified.
use regex::Regex;
use std::{collections::BTreeSet, fs, path::Path};

#[test]
fn reference_operation_names_are_intact() {
    let original = Path::new(env!("CARGO_MANIFEST_DIR")).join("../src/GlpiPilot");
    let root = if original.is_dir() {
        original
    } else {
        std::env::current_exe()
            .unwrap()
            .parent()
            .unwrap()
            .join("src/GlpiPilot")
    };
    let handlers = Regex::new(
        r#"(?m)^\s*(?:WorkRegister|TerrainRegister|Register|Memory|FileOperation)\("([^"]+)""#,
    )
    .unwrap();
    let mut actual = BTreeSet::new();
    for entry in fs::read_dir(root.join("Runtime")).unwrap() {
        let path = entry.unwrap().path();
        let name = path.file_name().unwrap().to_str().unwrap();
        if name.starts_with("PilotApplication") && name.ends_with(".cs") {
            let text = fs::read_to_string(path).unwrap();
            actual.extend(handlers.captures_iter(&text).map(|cap| cap[1].to_owned()));
        }
    }
    let desktop = fs::read_to_string(root.join("Desktop/MainForm.cs")).unwrap();
    let host = desktop
        .split_once("HostOperations = {")
        .unwrap()
        .1
        .split_once('}')
        .unwrap()
        .0;
    actual.extend(
        host.split(',')
            .map(|op| op.trim().trim_matches('"').to_owned()),
    );
    let known: BTreeSet<_> = include_str!("../parity/operations.txt")
        .lines()
        .map(str::to_owned)
        .collect();
    let missing: Vec<_> = known.difference(&actual).collect();
    let added: Vec<_> = actual.difference(&known).collect();
    assert!(
        missing.is_empty() && added.is_empty(),
        "opérations manquantes {missing:?}, nouvelles {added:?}"
    );
}
