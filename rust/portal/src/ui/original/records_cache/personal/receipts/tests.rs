use super::*;

fn cases() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/receipts-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> LocalFileState {
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            vec!["ID".into(), "Titre".into()],
            vec![vec!["42".into(), "Observation A".into()]],
        )
        .unwrap(),
        false,
    );
    file.cached = case["cached"] == true;
    if !file.cached && case["mode"] != "file" {
        file.browser = Some("https://receipts.invalid/glpi/".into());
    }
    file
}
fn context<'a>(
    case: &Value,
    file: &'a LocalFileState,
    settings: &'a Value,
    role: Role,
) -> Work<'a> {
    Work {
        role,
        revision: case["revision"].as_u64().unwrap(),
        file: (case["mode"] != "noSource").then_some(file),
        settings,
        auto_read: false,
        identity: "",
        now: DateTime::parse_from_rfc3339("2026-01-18T17:00:00.1234567+01:00").unwrap(),
    }
}

fn input(shape: &str) -> Value {
    match shape {
        "omitted" => json!({}),
        "null" => json!({"token":null}),
        "empty" => json!({"token":""}),
        "wrongType" => json!({"token":1}),
        "tooLong" => json!({"token":format!("{}😀","x".repeat(63))}),
        "absent" | "first" => json!({"token":shape}),
        _ => panic!("Unexpected test shape"),
    }
}

// As in the 6.4 probe, mask only the live clock after validating its value.
fn compared(mut result: Value) -> Value {
    if let Some(rows) = result.get_mut("receipts").and_then(Value::as_array_mut) {
        for row in rows {
            if !row["reviewedAt"].is_null() {
                assert!(instant(&row["reviewedAt"]).is_some());
                row["reviewedAt"] = json!(true);
            }
        }
    }
    if !result["reviewedAt"].is_null() {
        result["reviewedAt"] = json!(true);
    }
    result
}

#[test]
fn receipts_replay_64_640_calls_and_validate_preview_and_journal_state() {
    let mut calls = 0;
    let mut updates = 0;
    let mut errors = 0;
    for case in cases()["cases"].as_array().unwrap() {
        let mut registry = case["registry"].clone();
        let file = setup(case);
        let settings = json!({"portalUrl":case["portalUrl"]});
        let mut slots = BTreeSet::from(["first", "second"]);
        for call in case["calls"].as_array().unwrap() {
            calls += 1;
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let mut work = context(case, &file, &settings, role);
            work.now += chrono::TimeDelta::seconds(calls);
            let mut expected = registry.clone();
            let a = &call["input"];
            let op = call["op"].as_str().unwrap();
            let result = match op {
                "workplace.actions.review" => review(&work, a, &case["doc"], &mut registry),
                "workplace.actions.invalidate" => {
                    invalidate(role, &input(call["shape"].as_str().unwrap()), |which| {
                        if let Some(label) = which {
                            slots.remove(label);
                        } else {
                            slots.clear();
                        }
                    })
                }
                "workplace.actions.get" => adapters::request(
                    &work,
                    op,
                    a,
                    &case["doc"],
                    &case["session"],
                    &Value::Null,
                    &mut registry,
                ),
                _ => panic!("Unexpected receipt command"),
            };
            assert_eq!(
                json!([slots.contains("first"), slots.contains("second")]),
                call["remaining"]
            );
            if let Some(changed) = call["changed"].as_u64() {
                let stamp = cache::source::stamp(work.now);
                assert_eq!(instant(&json!(stamp)), Some(work.now));
                expected["receipts"][changed as usize]["reviewedAt"] = json!(stamp);
                assert_eq!(
                    result.as_ref().unwrap(),
                    &expected["receipts"][changed as usize]
                );
                updates += 1;
            }
            assert_eq!(registry, expected, "journal changed at call {calls}");
            if call["error"] == "" {
                assert_eq!(
                    compared(result.unwrap()),
                    call["result"],
                    "case {} call {calls}",
                    case["mode"]
                );
            } else {
                assert_eq!(
                    result.unwrap_err(),
                    call["error"].as_str().unwrap(),
                    "case {} call {calls}",
                    case["mode"]
                );
                errors += 1;
            }
        }
    }
    assert_eq!((calls, updates, errors), (64, 7, 35));
}

#[test]
fn receipts_review_does_not_change_action_outcomes_or_retain_other_attributes() {
    let case = &cases()["cases"][0];
    let file = setup(case);
    let settings = Value::Null;
    let work = context(case, &file, &settings, Role::Admin);
    let mut registry = case["registry"].clone();
    registry["adapters"] = json!([{"unrelated":"unmodified"}]);
    let row = &registry["receipts"][1];
    let input = json!({"ticketKey":row["ticketKey"],"receiptId":row["id"],"confirmed":true,
        "state":"verified","reviewedAt":"2020-01-01","message":"ignored"});
    let mut expected = registry.clone();
    expected["receipts"][1]["reviewedAt"] = json!("2026-01-18T17:00:00.1234567+01:00");
    let result = review(&work, &input, &case["doc"], &mut registry).unwrap();
    assert_eq!(result["state"], "pending");
    assert_eq!(registry, expected);
    assert_eq!(result, expected["receipts"][1]);
}

#[test]
fn receipts_invalid_period_count_and_structure_fail_without_repairing_the_store() {
    let case = &cases()["cases"][0];
    let file = setup(case);
    let settings = Value::Null;
    let work = context(case, &file, &settings, Role::Tech);
    let row = &case["registry"]["receipts"][0];
    let input = json!({"ticketKey":row["ticketKey"],"receiptId":row["id"],"confirmed":true});
    for mut bad in [
        Value::Null,
        json!({}),
        json!({"receipts":null}),
        json!({"receipts":[row,{"id":"invalid"}]}),
        json!({"receipts":vec![row;501]}),
    ] {
        let before = bad.clone();
        assert!(review(&work, &input, &case["doc"], &mut bad).is_err());
        assert_eq!(bad, before);
    }
    let mut bad = case["registry"].clone();
    bad["receipts"][4]["reviewedAt"] = json!("not a date");
    let before = bad.clone();
    assert!(review(&work, &input, &case["doc"], &mut bad).is_err());
    assert_eq!(bad, before);
}

#[test]
fn receipts_invalidation_checks_the_role_and_utf16_limit_before_the_callback() {
    let key = "😀".repeat(32);
    let a = json!({"token":key});
    let mut discarded = false;
    invalidate(Role::Admin, &a, |which| {
        assert_eq!(which, Some(key.as_str()));
        discarded = true;
    })
    .unwrap();
    assert!(discarded);
    assert_eq!(
        invalidate(Role::User, &a, |_| panic!("Unauthorized callback")),
        Err(DENIED)
    );
    assert!(
        invalidate(Role::Tech, &input("tooLong"), |_| panic!(
            "Oversized key reached callback"
        ))
        .is_err()
    );
}
