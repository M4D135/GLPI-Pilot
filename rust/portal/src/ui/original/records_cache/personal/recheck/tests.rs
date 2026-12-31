use super::*;

fn cases() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/recheck-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> (LocalFileState, Value) {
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
        file.browser = Some("https://recheck.invalid/glpi/".into());
    }
    let settings = json!({"portalUrl":case["portalUrl"],"activeSourceId":"isolated",
        "sources":[{"id":"isolated","url":case["portalUrl"]}]});
    (file, settings)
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
        now: DateTime::parse_from_rfc3339("2026-01-18T17:00:00+01:00").unwrap(),
    }
}
fn read(case: &Value, call: &Value, work: &Work<'_>) -> Local<Comparison> {
    match prepare(
        work,
        &call["input"],
        &case["doc"],
        &case["registry"],
        &case["session"],
    )? {
        Check::Read(comparison) => Ok(comparison),
        Check::Local(_) => panic!("Expected one private read"),
    }
}

#[test]
fn recheck_replays_640_with_private_read_only_for_uncertain_tagged_receipts() {
    let mut calls = 0;
    let mut reads = 0;
    let mut deferred = 0;
    let mut errors = 0;
    let mut manual = 0;
    for case in cases()["cases"].as_array().unwrap() {
        let (file, settings) = setup(case);
        let doc = &case["doc"];
        let registry = &case["registry"];
        for call in case["calls"].as_array().unwrap() {
            calls += 1;
            assert_eq!(call["op"], "workplace.actions.recheck");
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = context(case, &file, &settings, role);
            let result = prepare(&work, &call["input"], doc, registry, &case["session"]);
            match result {
                Err(error) => {
                    errors += 1;
                    assert!(call["body"].is_null() && call["result"].is_null());
                    assert_eq!(
                        error,
                        call["error"].as_str().unwrap(),
                        "case {}, call {calls}",
                        case["mode"]
                    );
                }
                Ok(Check::Local(result)) => {
                    manual += 1;
                    assert!(call["body"].is_null());
                    assert_eq!(call["error"], "");
                    assert_eq!(result, call["result"]);
                }
                Ok(Check::Read(comparison)) => {
                    reads += 1;
                    if call["deferred"] == true {
                        deferred += 1;
                    }
                    assert_eq!(call["error"], "");
                    assert!(!call["body"].is_null());
                    assert_eq!(
                        comparison.finish(&call["body"]).unwrap(),
                        call["result"],
                        "call {calls}"
                    );
                }
            }
        }
    }
    assert_eq!((calls, reads, deferred, manual, errors), (45, 8, 1, 3, 34));
}

#[test]
fn recheck_rejects_an_unrelated_identity_or_body_and_never_uses_payload_content() {
    let case = &cases()["cases"][0];
    let (file, settings) = setup(case);
    let work = context(case, &file, &settings, Role::Admin);
    let mut call = case["calls"]
        .as_array()
        .unwrap()
        .iter()
        .find(|call| !call["body"].is_null())
        .unwrap()
        .clone();
    call["input"]["body"] = call["body"].clone();
    call["input"]["ticket"] =
        json!({"id":"43","url":"https://other.invalid/glpi/front/ticket.form.php?id=43"});
    call["input"]["after"] = json!("new UI text");
    let comparison = read(case, &call, &work).unwrap();
    let mut body = call["body"].clone();
    assert_eq!(comparison.finish(&body).unwrap(), json!({"message":EXACT}));
    body["ticket"]["id"] = json!("41");
    assert_eq!(comparison.finish(&body), Err(WRONG));
    body["ticket"]["id"] = json!("42");
    body["ticket"]["url"] = json!("https://other.invalid/glpi/front/ticket.form.php?id=42");
    assert_eq!(comparison.finish(&body), Err(WRONG));
    body["ticket"] = call["body"]["ticket"].clone();
    for malformed in [
        Value::Null,
        json!([{"kind":"timeline","data":{"rows":[[1,2,3,4]]}}]),
    ] {
        body["sections"] = malformed;
        assert_eq!(comparison.finish(&body), Err(BAD));
    }
}

#[test]
fn recheck_counts_matching_rows_across_sections_and_normalizes_the_marker() {
    let case = &cases()["cases"][0];
    let (file, settings) = setup(case);
    let work = context(case, &file, &settings, Role::Tech);
    let call = case["calls"]
        .as_array()
        .unwrap()
        .iter()
        .find(|call| !call["body"].is_null())
        .unwrap();
    let comparison = read(case, call, &work).unwrap();
    let mut body = call["body"].clone();
    let mut section = body["sections"][0].clone();
    section["data"]["rows"] = json!([[
        "",
        "",
        "",
        "Remise en service.\t[Référence\u{85}GLPI\u{202f}Pilot\n:\t aaaaaaaaaaaa]"
    ]]);
    let other = json!({"kind":"table","data":section["data"]});
    body["sections"] = json!([other, section]);
    assert_eq!(comparison.finish(&body).unwrap(), json!({"message":EXACT}));
    body["sections"][0]["kind"] = json!("timeline");
    assert_eq!(
        comparison.finish(&body).unwrap(),
        json!({"message":AMBIGUOUS})
    );
    body["sections"] = json!([{"kind":"timeline","data":{"rows":[["","","",comparison.marker]]}}]);
    assert_eq!(
        comparison.finish(&body).unwrap(),
        json!({"message":AMBIGUOUS})
    );
    body["sections"][0]["data"]["rows"] = json!([["", "", "", "", comparison.marker]]);
    assert_eq!(comparison.finish(&body).unwrap(), json!({"message":ABSENT}));
}

#[test]
fn recheck_denies_stale_profile_unverified_or_exercise_sources_before_reading() {
    let case = &cases()["cases"][0];
    let (mut file, mut settings) = setup(case);
    let call = case["calls"]
        .as_array()
        .unwrap()
        .iter()
        .find(|call| !call["body"].is_null())
        .unwrap();
    settings["sources"][0]["url"] =
        json!("https://recheck.invalid/glpi/front/ticket.php?search=changed");
    let work = context(case, &file, &settings, Role::Admin);
    assert_eq!(read(case, call, &work).err(), Some(CURRENT));
    file.test_mode = true;
    let work = context(case, &file, &settings, Role::Admin);
    assert_eq!(
        read(case, call, &work).err(),
        Some("Une relecture directe de GLPI est nécessaire.")
    );
    let work = context(case, &file, &settings, Role::User);
    assert_eq!(read(case, call, &work).err(), Some(DENIED));
}
