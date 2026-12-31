//! Windows reference with synthetic archives. The source clock and the
//! selection handle are controlled without copying any session identifier.
use super::*;
use crate::ui::original::preferences;
use glpi_pilot::copies::lists::List;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/overview-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn fixture(case: &Value) -> (Option<LocalFileState>, Value, Value) {
    let mode = case["mode"].as_str().unwrap();
    let mut settings = preferences::defaults();
    settings["portalUrl"] = case["home"].clone();
    settings["dashboard"]["personalTechnician"] = case["personalTechnician"].clone();
    let mut file = LocalFileState::new(
        "référence fictive".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping=demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"],
        "staleDays":case["staleDays"],"oldDays":case["oldDays"],"dueSoonHours":case["dueSoonHours"]})).unwrap();
    file.loaded_at = case["extractedAt"].as_str().unwrap().to_owned();
    if mode != "file" && mode != "noSource" {
        file.browser = case["home"].as_str().map(str::to_owned);
    }
    let session = if mode == "file" {
        json!({"fileReadComplete":true,"historical":true})
    } else {
        json!({"sourceKind":"browser","complete":case["complete"],"expectedTotal":case["expectedTotal"],
            "historical":true,"provenance":{"scopeVerified":true}})
    };
    ((mode != "noSource").then_some(file), session, settings)
}

#[test]
fn overview_640_replays_58_scoped_priorities_rows_and_outage_calls() {
    let reference = reference();
    let cases = reference["cases"].as_array().unwrap();
    assert_eq!(cases.len(), 8);
    let mut count = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let revision = case["revision"].as_u64().unwrap();
        let (mut file, session, settings) = fixture(case);
        let mut selections: Vec<String> = Vec::new();
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let mut input = step["input"].clone();
            if let Some(n) = step["useSelection"].as_i64() {
                let handle = usize::try_from(n).ok().and_then(|n| selections.get(n));
                input["token"] = json!(handle.map_or("obsolete", String::as_str));
            }
            let (mut result, error) = match request(
                file.as_mut(),
                &session,
                &settings,
                revision,
                role,
                op,
                &input,
            ) {
                Ok(response) => (response, ""),
                Err(s) => (Value::Null, s),
            };
            let mut index = Value::Null;
            if let Some(handle) = result.as_object_mut().and_then(|v| v.remove("token")) {
                let current = handle.as_str().unwrap();
                assert!(team::identifier(current));
                assert!(!selections.iter().any(|k| k == current));
                index = json!(selections.len());
                selections.push(current.to_owned());
            }
            assert_eq!(error, step["error"], "{mode} {i} {op}");
            assert_eq!(index, step["produced"], "{mode} {i} {op}");
            assert_eq!(result, step["result"], "{mode} {i} {op}");
            assert!(!result.to_string().contains("INTERNE"));
            count += 1;
        }
    }
    assert_eq!(count, 58);
}

#[test]
fn overview_selection_is_bound_to_source_revision_and_role() {
    let cases = reference();
    let case = &cases["cases"][0];
    let (mut file, session, settings) = fixture(case);
    let view = request(
        file.as_mut(),
        &session,
        &settings,
        9,
        Role::Tech,
        "workplace.overview",
        &json!({}),
    )
    .unwrap();
    let a = json!({"key":"active","token":view["token"]});
    let (mut other, _, _) = fixture(case);
    for (state, revision, role) in [
        (file.as_mut(), 10, Role::Tech),
        (other.as_mut(), 9, Role::Tech),
    ] {
        assert_eq!(
            request(
                state,
                &session,
                &settings,
                revision,
                role,
                "workplace.overview.rows",
                &a
            ),
            Err(STALE)
        )
    }
    assert_eq!(
        request(
            file.as_mut(),
            &session,
            &settings,
            9,
            Role::Admin,
            "workplace.overview.rows",
            &a
        ),
        Err(STALE)
    );
}

#[test]
fn outage_labels_require_an_explicit_unique_service_and_unambiguous_tickets() {
    let cases = reference();
    let (mut file, session, settings) = fixture(&cases["cases"][0]);
    let query = |file: &mut LocalFileState| {
        request(
            Some(file),
            &session,
            &settings,
            3,
            Role::Tech,
            "workplace.day.outages",
            &json!({"revision":3}),
        )
        .unwrap()
    };
    let f = file.as_mut().unwrap();
    let original = query(f);
    let groups = original["groups"].as_array().unwrap();
    assert_eq!(groups.len(), 2);
    assert_eq!(groups[0]["tickets"].as_array().unwrap().len(), 3);
    assert_eq!(groups[0]["range"], "07:30 – 08:30");
    assert_eq!(groups[1]["timed"], false);
    assert_eq!(groups[1]["symptoms"][0]["ids"], json!(["14", "15", "16"]));
    f.table.headers[10] = "Affected service".into();
    let ambiguous = query(f);
    assert!(ambiguous["message"].is_string());
    assert!(ambiguous.get("groups").is_none());
}
