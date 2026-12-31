//! Windows reference check on the real command arguments and a private in-memory
//! dispatch book. Serialize and re-open the book after every successful save.
use super::*;
use glpi_pilot::copies::lists::List;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../parity/workload-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn book() -> Book {
    Book::new(&"a".repeat(64))
}

#[test]
fn workload_640_replays_64_activity_and_preference_commands() {
    let reference = reference();
    let cases = reference["cases"].as_array().unwrap();
    assert_eq!(cases.len(), 7);
    let mut total = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let data = List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mapping=demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"],
            "staleDays":case["staleDays"],"oldDays":case["oldDays"],"dueSoonHours":case["dueSoonHours"]})).unwrap();
        let extracted = case["extractedAt"].as_str().unwrap();
        let opened = chrono::DateTime::parse_from_rfc3339(extracted)
            .unwrap()
            .naive_local();
        let source = Source::local(
            &data,
            &json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}}),
            "synthetic-technical-session",
            opened,
            &mapping,
        );
        let context = Context {
            historical: true,
            catalog: &[],
            data: (mode != "noSource").then_some(&source),
            extracted_at: extracted,
            today: opened.date(),
            identity: case["personalTechnician"].as_str().unwrap(),
            revision: case["revision"].as_u64().unwrap(),
        };
        let mut book = book();
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let before = book.clone();
            let response = context.request(role, op, &step["args"], &mut book);
            let mut events = Vec::new();
            let (answer, error) = match response {
                Err(e) => (Value::Null, e),
                Ok(v) => {
                    if op == "workplace.technicians.save" {
                        events.push(json!({"key":v["key"]}));
                        book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
                        book.check(&before.key).unwrap();
                    }
                    if op == "workplace.technicians.get" {
                        for row in v["rows"].as_array().unwrap() {
                            assert!(row.get("notes").is_none());
                            assert!(row.get("availabilityNote").is_none());
                        }
                    }
                    (v, "")
                }
            };
            assert_eq!(step["error"], error, "{mode} {i} {op}");
            assert_eq!(step["changed"], book != before, "{mode} {i} {op}");
            assert_eq!(step["events"], Value::Array(events), "{mode} {i} {op}");
            assert_eq!(step["result"], answer, "{mode} {i} {op}");
            total += 1;
        }
    }
    assert_eq!(total, 64);
}

#[test]
fn private_preferences_reject_overlaps_and_bad_limits_without_changed_state() {
    let mut book = book();
    let valid = json!({"favorite":true,"dailyCapacityMinutes":300,
        "workPeriods":[{"day":1,"startMinute":480,"endMinute":720,"capacityMinutes":180}],
        "capacityDays":[{"date":"2026-10-22T00:00:00","morningMinutes":120,"afternoonMinutes":210}],
        "categoryEstimates":[{"category":"Réseau","minimumMinutes":30,"minutes":45,"maximumMinutes":60}]
    });
    let pref = book.set_workload_preference("JO", &valid).unwrap();
    assert_eq!(pref["workPeriods"], valid["workPeriods"]);
    assert_eq!(pref["capacityDays"], valid["capacityDays"]);
    let date = NaiveDate::from_ymd_opt(2026, 10, 22).unwrap();
    assert_eq!(prefs::capacities(&pref, date).unwrap()[2], Some(330));
    let before = book.clone();
    for invalid in [
        json!({"activeTarget":100001}),
        json!({"notes":"😀".repeat(601)}),
        json!({"availabilityNote":"x".repeat(1201)}),
        json!({"unavailableFrom":"2026-10-21"}),
        json!({"skills":vec!["A";51]}),
        json!({"workPeriods":[valid["workPeriods"][0],valid["workPeriods"][0]]}),
        json!({"capacityDays":[valid["capacityDays"][0],valid["capacityDays"][0]]}),
        json!({"categoryEstimates":[{"category":"X","minimumMinutes":90,"minutes":60,"maximumMinutes":120}]}),
    ] {
        assert!(book.set_workload_preference("JO", &invalid).is_err());
        assert_eq!(book, before);
    }
    book.set_workload_preference("JO", &json!({})).unwrap();
    assert_eq!(book.preferred_people().count(), 0);
}

#[test]
fn original_row_previews_clip_in_utf16_and_keep_the_initial_row_index() {
    let text = format!("{}😀", "x".repeat(3998));
    assert_eq!(clip(&text), text);
    let split = format!("{}😀", "x".repeat(3999));
    assert_eq!(
        clip(&split),
        format!("{}�… [texte tronqué dans cet aperçu]", "x".repeat(3999))
    );
}

#[test]
fn export_and_choose_current_technician_replay_csv_and_identity_640() {
    use crate::{ui::original::records_cache::people, workspace::Roster};
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/technicianfiles-session.json"
    ))
    .unwrap();
    let mut total = 0;
    for case in cases["cases"].as_array().unwrap() {
        let rows = List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mut file = LocalFileState::new("activity".into(), rows, false);
        file.cached = true;
        file.loaded_at = case["extractedAt"].as_str().unwrap().into();
        file.mapping =
            demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]}))
                .unwrap();
        let source=file.workload_source(&json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}})).unwrap();
        let mut roster = Roster::default();
        let mut book = book();
        let base = case["revision"].as_u64().unwrap();
        let mut revision = base;
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            let ctx = Context {
                data: (case["mode"] != "noSource").then_some(&source),
                historical: true,
                catalog: &[],
                today: source.opened.date(),
                identity: "",
                revision,
                extracted_at: &file.loaded_at,
            };
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let op = step["op"].as_str().unwrap();
            let a = &step["input"];
            let mut events = Value::Array(Vec::new());
            let mut exported = Value::Null;
            let response = match op {
                "workplace.technicians.export" => ctx.csv(role, a, &book).map(|csv| {
                    if step["cancel"] == true {
                        return json!({"saved":false});
                    }
                    assert_eq!(
                        csv.name,
                        format!(
                            "GLPI-Equipe-{}.csv",
                            a["date"].as_str().unwrap().replace('-', "")
                        )
                    );
                    let result = csv.result(&format!("equipe-{i}.csv"));
                    exported = json!(String::from_utf8(csv.bytes).unwrap());
                    result
                }),
                "workplace.technicians.me" => ctx.choose(role, a).and_then(|key| {
                    let changed = roster.personal().unwrap_or("") != key;
                    people::run(
                        &mut roster,
                        Some(&file),
                        "calendar.identity",
                        &json!({"key":key}),
                        revision,
                    )?;
                    revision += u64::from(changed);
                    events = json!(people::identity_events(changed));
                    Ok(json!({"personalTechnician":key}))
                }),
                "workplace.technicians.save" => ctx.request(role, op, a, &mut book),
                _ => panic!("unsupported reference command"),
            };
            let (result, error) = match response {
                Ok(v) => (v, ""),
                Err(e) => (Value::Null, e),
            };
            assert_eq!(error, step["error"], "case {i} {op}");
            assert_eq!(result, step["result"], "case {i} {op}");
            assert_eq!(exported, step["csv"], "case {i} {op}");
            assert_eq!(revision - base, step["delta"]);
            assert_eq!(roster.personal().unwrap_or(""), step["identity"]);
            assert_eq!(events, step["events"]);
            total += 1;
        }
    }
    assert_eq!(total, 18);
}

pub(super) fn archive_source(case: &Value) -> LocalFileState {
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
