use super::*;

fn cases() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/adapters-session.json"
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
    if case["mode"] != "file" {
        file.browser = Some("https://adapters.invalid/glpi/".into());
    }
    file
}
fn settings(case: &Value) -> Value {
    json!({"portalUrl":case["portalUrl"],"activeSourceId":"isolated",
        "sources":[{"id":"isolated","url":case["portalUrl"]}]})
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
        now: DateTime::parse_from_rfc3339("2026-01-03T17:00:00+01:00").unwrap(),
    }
}

#[test]
fn adapters_replay_38_real_640_calls_and_all_persisted_profile_changes() {
    let mut count = 0;
    let mut writes = 0;
    for case in cases()["cases"].as_array().unwrap() {
        let mut registry = case["registry"].clone();
        let file = setup(case);
        let settings = settings(case);
        for call in case["calls"].as_array().unwrap() {
            let op = call["op"].as_str().unwrap();
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = context(case, &file, &settings, role);
            let before = registry.clone();
            let inspection = if call["inspected"] == true {
                &case["inspection"]
            } else {
                &Value::Null
            };
            let result = request(
                &work,
                op,
                &call["input"],
                &case["doc"],
                &case["session"],
                inspection,
                &mut registry,
            );
            if call["error"] == "" {
                assert_eq!(
                    result.unwrap(),
                    call["result"],
                    "case {} call {count}",
                    case["mode"]
                );
            } else {
                assert_eq!(
                    result.unwrap_err(),
                    call["error"].as_str().unwrap(),
                    "case {} call {count}",
                    case["mode"]
                );
            }
            if call["saved"].is_null() {
                assert_eq!(registry, before, "unexpected change at call {count}");
            } else {
                assert_eq!(
                    registry["adapters"], call["saved"],
                    "persisted profiles at call {count}"
                );
                assert_eq!(registry["receipts"], before["receipts"]);
                writes += 1;
            }
            count += 1;
        }
    }
    assert_eq!((count, writes), (38, 5));
}

#[test]
fn a_webview_cannot_supply_inspection_data_or_override_the_read_only_source() {
    let case = &cases()["cases"][0];
    let mut file = setup(case);
    let mut settings = settings(case);
    let input = json!({"ticketKey":case["inspection"]["ticketKey"],"adapterKey":"new",
        "candidates":case["inspection"]["candidates"],"canWrite":true});
    let mut registry = case["registry"].clone();
    let work = context(case, &file, &settings, Role::Admin);
    assert_eq!(
        request(
            &work,
            SAVE,
            &input,
            &case["doc"],
            &case["session"],
            &Value::Null,
            &mut registry
        ),
        Err(INSPECT)
    );
    let state = request(
        &work,
        READ,
        &input,
        &case["doc"],
        &case["session"],
        &Value::Null,
        &mut registry,
    )
    .unwrap();
    assert!(state["candidates"].is_null());
    assert_eq!(state["canWrite"], true);
    settings["sources"][0]["url"] = json!("https://adapters.invalid/second/front/ticket.php");
    let other = context(case, &file, &settings, Role::Admin);
    assert!(!reference::can_write(&other, &case["session"]));
    file.cached = true;
    let offline = context(case, &file, &settings, Role::Tech);
    assert_eq!(
        request(
            &offline,
            REMOVE,
            &input,
            &case["doc"],
            &case["session"],
            &Value::Null,
            &mut registry
        ),
        Err(OFFLINE)
    );
    assert_eq!(registry, case["registry"]);
}

#[test]
fn profile_and_receipt_failures_are_atomic() {
    let case = &cases()["cases"][0];
    let file = setup(case);
    let settings = settings(case);
    let work = context(case, &file, &settings, Role::Tech);
    let input = json!({"ticketKey":case["inspection"]["ticketKey"],"adapterKey":"change"});
    let checked = |mut registry: Value, error: &str| {
        let before = registry.clone();
        let result = request(
            &work,
            SAVE,
            &input,
            &case["doc"],
            &case["session"],
            &case["inspection"],
            &mut registry,
        );
        assert_eq!(result.unwrap_err(), error);
        assert_eq!(registry, before);
    };
    let mut registry = case["registry"].clone();
    registry["receipts"][1]["state"] = json!("inconsistent");
    checked(registry, validation::RECEIPT);
    let mut registry = case["registry"].clone();
    registry["receipts"][0]["after"] = json!("😀".repeat(12001));
    checked(registry, validation::RECEIPT);
    let mut registry = case["registry"].clone();
    registry["adapters"] = Value::Array(vec![case["registry"]["adapters"][0].clone(); 100]);
    checked(registry, validation::TOO_MANY);
    let mut profile = case["registry"]["adapters"][0].clone();
    profile["formSelector"] = json!("a\nb");
    assert_eq!(
        validation::profile(&profile, None),
        Err(validation::INVALID)
    );
    profile["formSelector"] = json!("😀".repeat(1001));
    assert_eq!(
        validation::profile(&profile, None),
        Err(validation::INVALID)
    );
    profile["formSelector"] = json!("😀".repeat(1000));
    assert_eq!(
        validation::budget(&vec![profile; 50]),
        Err(validation::PROFILE_SIZE)
    );
}

#[test]
fn source_identity_discards_pagination_but_preserves_search_filters_and_dossier_scope() {
    let case = &cases()["cases"][0];
    let file = setup(case);
    let mut settings = settings(case);
    let url = "https://adapters.invalid/glpi/front/ticket.php?status=open&team=2";
    settings["portalUrl"] = json!(url);
    settings["sources"][0]["url"] = json!(url);
    let work = context(case, &file, &settings, Role::Tech);
    let mut session = case["session"].clone();
    session["provenance"]["requestedUrl"] =
        json!("https://adapters.invalid/glpi/front/ticket.php?team=2&start=50&status=open");
    assert!(reference::can_write(&work, &session));
    session["provenance"]["searchVerified"] = json!(false);
    assert!(!reference::can_write(&work, &session));
    for query in [
        "id=3",
        "id=1&ID=2",
        "id=1&update=1",
        "id=1#fragment",
        "id=1&forcetab=unsafe%2Fvalue",
    ] {
        let row = json!({"id":"1","url":format!("https://adapters.invalid/glpi/front/ticket.form.php?{query}")});
        assert!(reference::installation(&row, &settings).is_err());
    }
    let row = json!({"id":"1","url":"https://adapters.invalid/glpi/front/ticket.form.php?id=1&_glpi_tab=Ticket$1"});
    assert_eq!(
        reference::installation(&row, &settings).unwrap(),
        "https://adapters.invalid/glpi/"
    );
}
