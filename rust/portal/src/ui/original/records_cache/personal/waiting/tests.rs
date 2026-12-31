use super::*;

#[test]
fn waiting_640_replays_32_readings_with_a_non_main_tab() {
    let seed: Value = serde_json::from_str(
        include_str!("../../../../../../../parity/waiting-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let cases = seed["cases"].as_array().unwrap();
    assert_eq!(cases.len(), 32);
    let mut previous = Value::Null;
    let mut tab_count = 0;
    for case in cases {
        let evidence = latest(&case["input"]).unwrap_or(Value::Null);
        if case["main"] == true {
            previous = evidence;
        } else {
            // The caller must not replace the main observation with this tab.
            assert_ne!(evidence, previous);
            tab_count += 1;
        }
        assert_eq!(case["latestAction"], previous, "{}", case["name"]);
    }
    assert_eq!(tab_count, 1);
}

#[test]
fn waiting_action_keeps_only_the_author_digest_and_no_free_text() {
    let item = json!({"kind":"followup","author":"Testeur privé","authorRole":"Technicien",
        "title":"Texte non conservé. En attente du fournisseur.","date":"2026-01-15T11:35:12"});
    let detail = json!({"sections":[],"observedItems":[item],"latestAction":{"role":"supplier"}});
    let action = latest(&detail).unwrap();
    assert_eq!(
        action,
        json!({"at":"2026-01-15T11:35:12","role":"team","action":"supplier",
        "authorFingerprint":crate::hash("testeur prive").to_ascii_uppercase()})
    );
    assert!(!action.to_string().contains("Texte"));
    assert!(!action.to_string().contains("Testeur"));
}

#[test]
fn waiting_never_resolves_a_tie_by_list_order_or_arbitrary_metadata() {
    let item = json!({"kind":"followup","identity":"7","authorRole":"requester","title":"Relance","date":"2026-01-15T11:35:12"});
    let later = json!({"kind":"followup","identity":"8","authorRole":"technician","date":"2026-01-15T11:36:00"});
    let mut detail = json!({"sections":[],"observedItems":[item,item]});
    assert!(latest(&detail).is_none());
    detail["observedItems"] = json!([item, item, later]);
    let expected = latest(&detail).unwrap();
    assert_eq!(expected["role"], "team");
    detail["observedItems"] = json!([later, item, item]);
    assert_eq!(latest(&detail).unwrap(), expected);
    detail["sections"] =
        json!([{"kind":"timeline","data":{"complete":true,"rows":[["Suivi","?","A","B"]]}}]);
    assert!(latest(&detail).is_none());
    detail["observedItems"] = json!({"bad":"shape"});
    assert!(latest(&detail).is_none());
}
