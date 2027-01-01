//! The proposal register is independent from the 537 operations of the 6.4 bridge.
use glpi_pilot::web as bundle;
use std::collections::{BTreeMap, BTreeSet};

#[path = "../portal/src/browser/original/comfort.rs"]
mod comfort;

#[test]
fn catalogue_has_each_proposal_once_and_requires_traces_before_acceptance() {
    let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("portal/src");
    let families = "AD AP CA CO DE EQ EX FI GU IA RC RE RP ST TE VU";
    let mut missing: BTreeSet<_> = families
        .split_whitespace()
        .flat_map(|id| (1..=10).map(move |n| format!("{id}{n:02}")))
        .collect();
    let mut counts = BTreeMap::new();
    for line in include_str!("../parity/ATELIER.tsv").lines().skip(1) {
        let fields: Vec<_> = line.split('\t').collect();
        let [id, title, state, implementation, test, check] = fields[..] else {
            panic!("{line}")
        };
        assert!(missing.remove(id) && !title.is_empty(), "{id}");
        assert!(
            matches!(state, "à examiner" | "partielle" | "vérifiée"),
            "{line}"
        );
        *counts.entry(state).or_insert(0_u32) += 1;
        if state != "à examiner" {
            for source in [implementation, test] {
                assert!(
                    source.split('/').all(|s| !matches!(s, "" | "." | ".."))
                        && !source.contains([':', '\\'])
                        && root.join(source).is_file(),
                    "{id}: {source}"
                );
            }
            assert!(check.len() > 20, "{id}");
        }
    }
    assert!(missing.is_empty(), "{missing:?}");
    let doc = include_str!("../parity/ATELIER.md");
    for (label, n) in counts {
        assert!(doc.contains(&format!("| {label} | {n} |")), "{label} {n}");
    }
}

#[test]
fn embedded_list_card_and_comparison_use_the_adapted_modules() {
    for (name, expected) in [
        (
            "js/pages/records.js",
            "ticketCacheIndicator(row.cache,state.session)",
        ),
        (
            "js/pages/workplace-tickets.js",
            "ticketCacheDates(cacheFor(current),ctx.state.session)",
        ),
        (
            "js/pages/ticket-cache-ui.js",
            "export function collectionInstant",
        ),
        ("js/pages/analytics-history.js", "if (!verifiedPair(pair))"),
        (
            "js/pages/library-collection.js",
            "resumeListNotice(check, model)",
        ),
        ("js/app.js", "pilot.assistant.open"),
        ("js/ticket-navigation.js", ".gp-tabs,.gp-caption"),
        ("js/pages/tickets-workspace.js", "pilot:configure"),
        ("css/tickets.css", ".tickets-workspace.gp-trio"),
        ("js/command-palette.js", "text.selectionDirection"),
        (
            "js/pages/workplace-actions.js",
            "expectedVisibility:intent.expectedVisibility",
        ),
    ] {
        let raw = bundle::asset(name).unwrap();
        let actual = comfort::adapt(name, raw);
        comfort::check_original(name, raw, actual);
        assert!(
            std::str::from_utf8(actual).unwrap().contains(expected),
            "{name}"
        );
    }
}

#[test]
fn desktop_uses_the_product_name_without_changing_the_frozen_bundle() {
    for name in [
        "index.html",
        "js/app.js",
        "js/pages/relais.js",
        "js/pages/relais-pilot.js",
    ] {
        let raw = bundle::asset(name).unwrap();
        let body = comfort::adapt(name, raw);
        let text = std::str::from_utf8(body).unwrap();
        assert!(
            text.contains("GLPI Pilot") && !text.contains("GLPI-AIPilot"),
            "{name}"
        );
        comfort::check_original(name, raw, body);
    }
}
