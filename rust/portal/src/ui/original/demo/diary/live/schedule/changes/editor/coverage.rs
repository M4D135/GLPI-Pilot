//! Replay real 6.4 availability results and every acknowledgement against
//! one isolated technician store, reopened for each command.
use super::*;
use crate::ui::original::records_cache::technicians;

fn trace() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../../../../parity/calendarcoverage-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn seed(file: &Fixture, data: &Value) {
    let store = file.open();
    let role = Role::Tech;
    let before = store.dispatch(role, &technicians::key()).unwrap();
    let mut next = before.clone();
    for row in data["seeds"].as_array().unwrap() {
        let id = row["key"].as_str().unwrap();
        let mut raw = row["preference"].clone();
        if id == "ADA" {
            raw["notes"] = json!("PRIVE-ESSAI");
            raw["availabilityNote"] = json!("PRIVE-ESSAI");
        }
        next.set_workload_preference(id, &raw).unwrap();
    }
    store.save_dispatch(role, &before, next).unwrap();
}

#[test]
fn calendar_editor_640_coverage_checked_after_every_reopen() {
    let data = trace();
    let mut bench = Bench::new();
    bench.zone = data["zone"].as_str().unwrap().to_owned();
    bench.sites = json!({"cities":{"sites":data["sites"],"cities":[]}});
    seed(&bench.file, &data);
    let initial = bench
        .file
        .open()
        .dispatch(Role::Tech, &technicians::key())
        .unwrap();
    assert_eq!(
        initial.workload_preference("ADA").unwrap()["notes"],
        "PRIVE-ESSAI"
    );
    let mut tokens = BTreeMap::<String, String>::new();
    let calls = data["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 37);
    assert_eq!(calls.iter().filter(|c| c["role"] == "user").count(), 7);
    for (i, c) in calls.iter().enumerate() {
        let name = c["op"].as_str().unwrap();
        let role = match c["role"].as_str().unwrap() {
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            "user" => Role::User,
            _ => panic!(),
        };
        let mut args = c["input"].clone();
        if let Some(key) = args["token"].as_str() {
            args["token"] = json!(tokens[key]);
        }
        let before = serde_json::to_value(bench.file.open().calendar_cache().0).unwrap();
        assert_eq!(c["revision"], bench.revision, "before {i}");
        match bench.call(name, &args, role) {
            Ok(mut value) => {
                assert_eq!(c["error"], "", "case {i} {name}");
                assert!(!value.to_string().contains("PRIVE-ESSAI"));
                if let Some(alias) = c["remember"].as_str() {
                    let field = if value["undoToken"].is_null() {
                        "token"
                    } else {
                        "undoToken"
                    };
                    let raw = value[field].as_str().unwrap();
                    assert!(team::identifier(raw) && !tokens.values().any(|k| k == raw));
                    assert!(tokens.insert(alias.into(), raw.into()).is_none());
                    value[field] = json!(alias);
                } else if let Some(raw) = value["token"].as_str() {
                    assert_eq!(args["token"], raw, "keep the previous preview on rejection");
                    value["token"] = c["input"]["token"].clone();
                }
                normalize(&mut value);
                compare(&format!("availability {i} {name}"), &value, &c["answer"]);
            }
            Err(error) => {
                assert_eq!(error, c["error"], "case {i} {name}");
                assert!(c["answer"].is_null());
            }
        }
        let store = bench.file.open();
        let cache = store.calendar_cache().0;
        let after = serde_json::to_value(cache).unwrap();
        assert!(!after.to_string().contains("PRIVE-ESSAI"));
        if c["error"] != ""
            || matches!(name, "preview" | "get" | "summary")
            || matches!(name, "save" | "shift") && c["answer"]["saved"] != true
        {
            assert_eq!(before, after, "unexpected edit {i}");
        }
        assert_eq!(
            cache.pending.len(),
            c["pending"].as_u64().unwrap() as usize,
            "pending {i}"
        );
        assert_eq!(
            store
                .identity_roster(Role::Tech)
                .unwrap()
                .personal()
                .unwrap_or_default(),
            c["personal"],
            "selection {i}"
        );
        assert_eq!(bench.revision, c["next"], "revision {i}");
        compare(&format!("events {i}"), &json!(bench.notices), &c["events"]);
    }
    assert_eq!(tokens.len(), 3);
    assert!(
        initial
            == bench
                .file
                .open()
                .dispatch(Role::Tech, &technicians::key())
                .unwrap()
    );
}

#[test]
fn calendar_editor_private_identity_gets_its_own_timetable_without_publishing() {
    let file = Fixture::new();
    let data = trace();
    seed(&file, &data);
    let role = Role::Tech;
    let input = json!({"key":"BEN"});
    let store = file.open();
    let other = Store::open(&file.0, "https://other.example/", role).unwrap();
    assert!(
        other
            .calendar_directory(role, None)
            .unwrap()
            .keys()
            .next()
            .is_none()
    );
    let mut roster = store.identity_roster(role).unwrap();
    let source = (None, &Value::Null, "Europe/Paris");
    assert_eq!(
        store.choose_calendar_person(role, &mut roster, &input, "", || Err(PROFILE), source),
        Err(PROFILE)
    );
    assert!(roster.personal().is_err());
    let selection = store
        .choose_calendar_person(role, &mut roster, &input, "", || Ok(()), source)
        .unwrap();
    assert_eq!(selection, data["calls"][28]["answer"]);
    store.save_identity(role, &roster).unwrap();
    drop(store);
    let store = file.open();
    assert!(store.calendar_cache().0.pending.is_empty());
    let roster = store.identity_roster(role).unwrap();
    assert_eq!(roster.personal().unwrap(), "BEN");
    let rows = roster.calendar_resources().unwrap();
    assert_eq!(rows.len(), 1);
    let ben = &data["calls"][30]["answer"]["resources"][1];
    for key in [
        "key",
        "label",
        "workPeriods",
        "capacityDays",
        "revision",
        "timeZoneId",
    ] {
        assert_eq!(rows[0][key], ben[key], "public field {key}");
    }
}
