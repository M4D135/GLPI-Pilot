use super::*;
use crate::ui::original::preferences;

fn reference() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/intelligence-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> LocalFileState {
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["columnMappings"]}))
            .unwrap();
    if case["mode"] != "file" {
        file.browser = Some("https://intelligence.invalid/glpi/".into());
    }
    file.loaded_at = case["extractedAt"].as_str().unwrap().to_owned();
    file
}

fn replay(case: &Value, file: &LocalFileState, call: &Value, role: Role) -> Local<Value> {
    let settings = preferences::defaults();
    let work = Work {
        role,
        revision: case["revision"].as_u64().unwrap(),
        identity: "Équipe fictive",
        auto_read: false,
        file: (case["mode"] != "noSource").then_some(file),
        settings: &settings,
        now: instant(&case["extractedAt"]).unwrap(),
    };
    let session = json!({"sourceUrl":case["sourceUrl"],"complete":case["complete"]});
    request(
        &work,
        &call["input"],
        &case["doc"],
        &case["details"],
        &session,
    )
}

#[test]
fn intelligence_replays_24_real_640_calls_and_whole_responses() {
    let mut calls = 0;
    for case in reference()["cases"].as_array().unwrap() {
        let file = setup(case);
        for call in case["calls"].as_array().unwrap() {
            let role = if call["role"] == "tech" {
                Role::Tech
            } else {
                Role::User
            };
            let actual = replay(case, &file, call, role);
            if call["error"] == "" {
                assert_eq!(
                    actual.as_ref().unwrap(),
                    &call["result"],
                    "case {} call {calls}",
                    case["mode"]
                );
            } else {
                assert_eq!(
                    actual.unwrap_err(),
                    call["error"].as_str().unwrap(),
                    "case {} call {calls}",
                    case["mode"]
                );
            }
            calls += 1;
        }
    }
    assert_eq!(calls, 24);
}

#[test]
fn a_mismatched_target_fails_and_cross_installation_solutions_are_ignored() {
    let mut case = reference()["cases"][0].clone();
    let file = setup(&case);
    let call = case["calls"].as_array().unwrap().last().unwrap().clone();
    assert_eq!(
        replay(&case, &file, &call, Role::Admin).unwrap(),
        call["result"]
    );
    let key = call["input"]["ticketKey"].as_str().unwrap();
    let foreign = case["details"]
        .as_object_mut()
        .unwrap()
        .values_mut()
        .find(|d| d["ticket"]["id"] == "13")
        .unwrap();
    foreign["ticket"]["url"] =
        json!("https://intelligence.invalid/glpi/autre/front/ticket.form.php?id=13");
    let result = replay(&case, &file, &call, Role::Admin).unwrap();
    let row = result["related"]
        .as_array()
        .unwrap()
        .iter()
        .find(|t| t["id"] == "13")
        .unwrap();
    assert_eq!(row["solution"], "Colonne remplacée");
    assert_eq!(row["observedAt"], case["extractedAt"]);
    assert!(!result.to_string().contains("Dernière solution lue"));
    case["details"][key]["ticket"]["id"] = json!("13");
    assert_eq!(replay(&case, &file, &call, Role::Tech), Err(WRONG));
    assert_eq!(replay(&case, &file, &call, Role::User), Err(DENIED));
}

#[test]
fn installation_includes_scheme_port_case_and_last_front_boundary() {
    let source=source_url(&json!({"provenance":{"requestedUrl":"https://EXAMPLE.invalid/GLPI/front/ticket.php?filter=private#fragment"}})).unwrap();
    assert_eq!(
        source.as_str(),
        "https://example.invalid/GLPI/front/ticket.php"
    );
    assert!(
        same_ticket_form(
            &source,
            "https://example.invalid:443/GLPI/front/ticket.form.php?id=1"
        )
        .is_some()
    );
    for candidate in [
        "http://example.invalid/GLPI/front/ticket.form.php?id=1",
        "https://example.invalid:8080/GLPI/front/ticket.form.php?id=1",
        "https://example.invalid/glpi/front/ticket.form.php?id=1",
        "https://example.invalid/GLPI/front/other/front/ticket.form.php?id=1",
        "https://example.invalid/GLPI/front/ticket.php?id=1",
        "https://nobody@example.invalid/GLPI/front/ticket.form.php?id=1",
        "https://other.invalid/GLPI/front/ticket.form.php?id=1",
    ] {
        assert!(same_ticket_form(&source, candidate).is_none());
    }
    assert!(source_url(&json!({"sourceUrl":"file:///GLPI/front/ticket.php"})).is_none());
    assert!(
        source_url(&json!({"sourceUrl":"https://nobody@example.invalid/GLPI/front/ticket.php"}))
            .is_none()
    );
}

#[test]
fn only_the_newest_read_is_eligible_and_equal_dates_keep_the_first_solution() {
    let source = Url::parse("https://receipt.invalid/front/ticket.php").unwrap();
    let old = json!({"ticket":{"id":"3","url":"https://receipt.invalid/front/ticket.form.php?id=3"},"readAt":"2026-01-03T19:00:00+02:00",
        "sections":[{"kind":"timeline","data":{"rows":[["Solution","","","previous"]]}}]});
    let mut recent = old.clone();
    recent["readAt"] = json!("2026-01-03T17:15:00+00:00");
    recent["sections"][0]["data"]["rows"] = json!([
        ["Solution", "indéterminée", "", "unknown"],
        ["Solution", "2026-01-01 09:00:00", "", "first"],
        ["Solution", "01/01/2026 09:00", "", "second"],
        ["Solution", "02/01/2026", "", "  "],
        ["Solution", "03/01/2026"],
        ["Solution proposée", "03/01/2026", "", "unconfirmed"]
    ]);
    let details = json!({"a":old,"b":recent});
    let selected = cached(&source, &details);
    let detail = selected.get("3").copied();
    let result = solution("Solved", detail, Some(("Solution", "source")), "receipt");
    assert_eq!(result.text, "first");
    assert_eq!(result.observed, "2026-01-03T17:15:00+00:00");
    assert_eq!(
        solution("Unknown", detail, Some(("Solution", "source")), "receipt").text,
        ""
    );
}

#[test]
fn numeric_and_language_limits_match_the_receipt() {
    assert_eq!(identity("18 446 744 073 709 551 615"), Some(u64::MAX));
    assert_eq!(identity("18 446 744 073 709 551 616"), None);
    assert_eq!(identity(&format!("{}27", "0".repeat(90))), Some(27));
    for raw in ["12 34", "-10", "1.000", "0123 456", "0", "ab", "１２３"] {
        assert_eq!(identity(raw), None);
    }
    let title = norm("  Une demande de TICKET incident pour le RÉSEAU, réseau... 10 01 1");
    assert_eq!(terms(&title), BTreeSet::from(["reseau", "10", "01"]));
    assert!(note(1020, 1023, true, false).starts_with(
        "1\u{202f}020 rapprochements possibles dans 1\u{202f}023 lignes · 50 affichés"
    ));
}
