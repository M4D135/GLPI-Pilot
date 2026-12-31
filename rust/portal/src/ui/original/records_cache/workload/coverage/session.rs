//! Replay the real Windows handlers with an isolated Rust source, checked
//! calendar catalog and preference store. No access to live profiles or GLPI.
use super::*;
use crate::ui::original::preferences;
use glpi_pilot::copies::lists::List;

fn source(case: &Value) -> LocalFileState {
    let mut file = LocalFileState::new(
        "relevé fictif".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap();
    if case["mode"] != "file" && case["mode"] != "noSource" {
        file.browser = case["home"].as_str().map(str::to_owned);
    }
    file
}

#[test]
fn workload_640_replays_41_coverage_and_relief_commands() {
    let reference: Value = serde_json::from_str(
        include_str!("../../../../../../../parity/coverage-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let cases = reference["cases"].as_array().unwrap();
    assert_eq!(cases.len(), 6);
    let mut count = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let file = source(case);
        let mut settings = preferences::defaults();
        settings["portalUrl"] = case["home"].clone();
        let catalog = if mode == "noSource" {
            Vec::new()
        } else {
            file.dispatch_catalog(&settings).unwrap()
        };
        let extracted = case["extractedAt"].as_str().unwrap();
        let opened = chrono::DateTime::parse_from_rfc3339(extracted)
            .unwrap()
            .naive_local();
        let session = if mode == "file" {
            json!({"fileReadComplete":true})
        } else {
            json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}})
        };
        let data = Source::local(&file.table, &session, "", opened, &file.mapping);
        let context = Context {
            data: (mode != "noSource").then_some(&data),
            catalog: &catalog,
            extracted_at: extracted,
            today: opened.date(),
            identity: "",
            revision: case["revision"].as_u64().unwrap(),
        };
        let mut book = Book::new(&"a".repeat(64));
        for seed in case["seeds"].as_array().unwrap() {
            context
                .request(Role::Tech, "workplace.technicians.save", seed, &mut book)
                .unwrap();
        }
        let mut book: Book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
        book.check(&"a".repeat(64)).unwrap();
        let before = book.clone();
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let (response, error) = match context.request(role, op, &step["args"], &mut book) {
                Ok(result) => (result, ""),
                Err(error) => (Value::Null, error),
            };
            assert_eq!(error, step["error"], "{mode} {i} {op}");
            assert_eq!(response, step["result"], "{mode} {i} {op}");
            assert_eq!(book, before, "{mode} {i} read modified preferences");
            assert!(!response.to_string().contains("INTERNE"));
            count += 1;
        }
    }
    assert_eq!(count, 41)
}

#[test]
fn coverage_uses_the_last_page_at_maximum_size_without_materializing_the_matrix() {
    let mut book = Book::new(&"a".repeat(64));
    let skills = (0..51).map(|i| format!("S{i}")).collect::<Vec<_>>();
    for n in 0..5 {
        let zones = (0..50)
            .map(|i| format!("T{}", n * 50 + i))
            .collect::<Vec<_>>();
        let declarations = if n == 0 { &skills[..50] } else { &skills[50..] };
        book.set_workload_preference(
            &format!("TECH{n}"),
            &json!({"skills":declarations,"primaryTerritories":zones}),
        )
        .unwrap();
    }
    let activity = Activity::default();
    let mut roster = Roster::read(&activity, &book, &[], false).unwrap();
    let date = NaiveDate::from_ymd_opt(2026, 1, 1).unwrap();
    let view = roster
        .matrix(&json!({"page":6199,"pageSize":100,"days":31}), 3, date)
        .unwrap();
    assert_eq!(view["total"], 620_000);
    assert_eq!(view["skills"].as_array().unwrap().len(), 50);
    assert_eq!(view["territories"].as_array().unwrap().len(), 200);
    let last = &view["rows"][99];
    assert_eq!(last["date"], "2026-01-31T00:00:00");
    assert_eq!(last["period"], "Après-midi");
    assert_eq!(last["territory"], "T199");
    assert_eq!(last["skill"], "S49");
    assert_eq!(last["capacityMinutes"], 0);
}

#[test]
fn coverage_preserves_partial_capacity_and_deduplicates_an_available_backup() {
    let mut activity = Activity::default();
    activity.people.insert(
        "ANA".into(),
        Worker {
            name: "Ana".into(),
            identity: "ANA".into(),
            ..Worker::default()
        },
    );
    let mut book = Book::new(&"a".repeat(64));
    book.set_workload_preference("ANA",&json!({
        "skills":["Réseau"],"primaryTerritories":["Site  Nord"],"backupTerritories":["site  nord"],
        "capacityDays":[{"date":"2026-10-22","morningMinutes":0}]
    })).unwrap();
    let mut roster = Roster::read(&activity, &book, &[], false).unwrap();
    let date = NaiveDate::from_ymd_opt(2026, 10, 22).unwrap();
    let view = roster
        .matrix(&json!({"days":1,"territory":"SITE NORD"}), 5, date)
        .unwrap();
    assert_eq!(view["coverage"][0]["availableDeclared"], "Ana");
    assert_eq!(view["rows"][0]["technicians"], "");
    assert_eq!(view["rows"][0]["capacityMinutes"], 0);
    assert_eq!(view["rows"][1]["technicians"], "Ana");
    assert!(view["rows"][1]["capacityMinutes"].is_null());
    let accent = roster
        .matrix(&json!({"days":1,"skill":"Reseau"}), 5, date)
        .unwrap();
    assert_eq!(accent["rows"][1]["technicians"], "");
}
