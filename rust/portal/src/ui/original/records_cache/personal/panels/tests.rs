use super::*;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/panels-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

#[test]
fn panels_640_compares_tab_validation_and_the_exact_persisted_merge() {
    let seed = reference();
    let old = &seed["old"];
    let receipt = &seed["receipt"];
    let mut selections = 0;
    let mut reads = 0;
    for step in seed["cases"].as_array().unwrap() {
        if step["role"] == "user" {
            // The operator check lives in the host, before this pure module.
            assert_eq!(step["error"], DENIED);
            assert_eq!(step["changed"], false);
            continue;
        }
        let tab = match select(old, &step["args"]) {
            Ok(tab) => tab,
            Err(error) => {
                assert_eq!(step["error"], error);
                assert!(step["part"].is_null());
                assert_eq!(step["changed"], false);
                selections += 1;
                continue;
            }
        };
        let part = &step["part"];
        assert_eq!(step["error"], "");
        assert_eq!(step["warnings"], part["warnings"]);
        let outcome = merge(old, tab, part).unwrap();
        assert_eq!(step["loaded"], outcome.is_some());
        assert_eq!(step["changed"], outcome.is_some());
        if let Some(result) = outcome {
            assert_eq!(result, step["merged"]);
            let version = retained(receipt, false, &old["readAt"], &Value::Null, &result).unwrap();
            assert_eq!(version, step["version"]);
            assert_eq!(version["mainReadAt"], old["readAt"]);
            assert_eq!(version["mainReadComplete"], false);
        } else {
            assert!(step["merged"].is_null());
            assert_eq!(step["version"], *receipt);
        }
        reads += 1;
    }
    assert_eq!(selections, 4);
    assert_eq!(reads, 2);
}

#[test]
fn panels_reject_a_substituted_selector_ticket_or_unproven_load() {
    let seed = reference();
    let old = &seed["old"];
    let tab = select(old, &json!({"tabKey":"work","selector":"#other"})).unwrap();
    assert_eq!(tab["selector"], "#previous");
    let mut forged = tab.clone();
    forged["selector"] = json!("#other");
    assert_eq!(merge(old, &forged, old), Err(MISSING_TAB));
    let mut part = old.clone();
    part["ticket"]["id"] = json!("99");
    assert_eq!(merge(old, tab, &part), Err(FOREIGN));
    part["ticket"]["id"] = old["ticket"]["id"].clone();
    part["ticket"]["url"] = json!("https://other.invalid/glpi/front/ticket.form.php?id=42");
    assert_eq!(merge(old, tab, &part), Err(FOREIGN));
    part["ticket"] = old["ticket"].clone();
    part["tabs"] = json!([{"key":"other","loaded":true}]);
    assert!(merge(old, tab, &part).unwrap().is_none());
    part["tabs"] = json!([tab, tab]);
    assert_eq!(select(&part, &json!({"tabKey":"work"})), Err(MISSING_TAB));
    assert_eq!(
        select(old, &json!({"tabKey":"😀".repeat(1025)})),
        Err("Champ texte invalide : tabKey")
    );
}

#[test]
fn panels_preserve_unrelated_sections_dates_and_limit_distinct_warnings_in_order() {
    let seed = reference();
    let mut old = seed["old"].clone();
    let warnings = (1..=201)
        .map(|i| json!(format!("A{i}")))
        .collect::<Vec<_>>();
    old["warnings"] = json!(["A1", "A1", "a1"]);
    let tab = select(&old, &json!({"tabKey":"work"})).unwrap();
    let part = json!({"ticket":old["ticket"],"readAt":"2026-03-03T11:00:00+00:00",
        "title":"","tabs":[tab],"warnings":warnings,"sections":[],"observedItems":[]});
    let merged = merge(&old, tab, &part).unwrap().unwrap();
    assert_eq!(merged["warnings"].as_array().unwrap().len(), 200);
    assert_eq!(merged["warnings"][0], "A1");
    assert_eq!(merged["warnings"][1], "a1");
    assert_eq!(merged["warnings"][199], "A199");
    assert_eq!(merged["title"], old["title"]);
    for key in ["sections", "observedItems"] {
        assert_eq!(merged[key], json!([old[key][0], old[key][3]]));
    }
}

#[test]
fn panels_only_bind_the_library_context_and_never_promote_incomplete_bodies() {
    let seed = reference();
    let old = &seed["old"];
    let mut version = seed["receipt"].clone();
    let mut current = version.clone();
    current["context"] = json!("current");
    current["rowFingerprint"] = json!("replacement");
    current["modifiedRaw"] = json!("unrelated change");
    assert!(
        retained(&Value::Null, true, &old["readAt"], &current, old)
            .unwrap()
            .is_null()
    );
    version["mainReadAt"] = Value::Null;
    let local = retained(&version, false, &old["readAt"], &current, old).unwrap();
    assert_eq!(local, version);
    let known = retained(&version, true, &old["readAt"], &current, old).unwrap();
    assert_eq!(known["context"], current["context"]);
    assert_eq!(known["rowFingerprint"], current["rowFingerprint"]);
    assert_eq!(known["modifiedRaw"], version["modifiedRaw"]);
    assert_eq!(known["mainReadAt"], old["readAt"]);
    assert_eq!(known["mainReadComplete"], true);
    version["mainReadComplete"] = json!(false);
    let partial = retained(&version, true, &old["readAt"], &Value::Null, old).unwrap();
    assert_eq!(partial["mainReadComplete"], false);
    assert_eq!(partial["context"], version["context"]);
    current["ticketKey"] = json!("other");
    assert_eq!(
        retained(&version, true, &old["readAt"], &current, old),
        Err(FOREIGN)
    );
}
