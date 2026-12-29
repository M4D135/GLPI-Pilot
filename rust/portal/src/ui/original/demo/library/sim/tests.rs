use super::*;
#[test]
fn original_library_settings_match_631_and_never_adopt_supplied_destinations() {
    let mut state = SimLibrary::default();
    let f: Vec<Value> = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/replica-settings.json"
    )))
    .unwrap();
    for case in f {
        let mut args = json!({"settings":case["input"],"rememberPassword":true});
        for k in [
            "localFolder",
            "sharedFolder",
            "host",
            "username",
            "database",
        ] {
            args["settings"][k] = json!("autre.invalid")
        }
        let before = state.public_settings();
        let result = settings_save(&mut state, &args);
        if let Some(reason) = case["error"].as_str() {
            assert_eq!(result.unwrap_err(), reason);
            assert_eq!(state.public_settings(), before);
            continue;
        }
        let r = result.unwrap();
        let actual = &r["settings"];
        assert_eq!(actual["hasPassword"], false);
        assert!(!actual.to_string().contains("autre.invalid"));
        for (k, v) in case["expected"].as_object().unwrap() {
            assert_eq!(actual[k], *v, "{k}")
        }
    }
    for bad in [
        json!({"maxAgeDays":366}),
        json!({"port":65536}),
        json!({"port":0}),
        json!({"intervalMinutes":0}),
    ] {
        assert!(settings_save(&mut state, &json!({"settings":bad})).is_err());
    }
}
#[test]
fn original_tick_advances_only_dirty_tickets_and_team_without_replaying() {
    let mut d = Demo::open(Value::Null).unwrap();
    let a = json!({});
    let r = d.library("library.tick", &a).unwrap();
    assert_eq!(r["tickets"]["pushed"], 60);
    assert_eq!(d.library("library.tick", &a).unwrap()["skipped"], true);
    d.library("library.capture", &a).unwrap();
    assert_eq!(
        d.library("library.sync", &a).unwrap()["tickets"]["pushed"],
        0
    );
    d.library.rows[1].doc["title"] = json!("Correction de la fiche");
    let x = d
        .space
        .save(
            super::super::team::Item::new("note", "Exercice", "Réunion", "", "").unwrap(),
            None,
        )
        .unwrap();
    let r = d.library("library.sync", &a).unwrap();
    assert_eq!(r["tickets"]["pushed"], 1);
    assert_eq!(r["team"]["pushed"], 1);
    assert_eq!(d.space.pending_count(), 0);
    assert_eq!(d.library("library.sync", &a).unwrap()["team"]["pushed"], 0);
    d.space.remove(&x.id, 1).unwrap();
    assert_eq!(d.library("library.sync", &a).unwrap()["team"]["pushed"], 1);
    d.library(
        "library.settings.save",
        &json!({"settings":{"syncMode":"folder","autoSync":false}}),
    )
    .unwrap();
    assert_eq!(d.library("library.tick", &a).unwrap()["skipped"], true);
    d.library(
        "library.settings.save",
        &json!({"settings":{"syncMode":"local"}}),
    )
    .unwrap();
    assert!(d.library("library.sync", &a).is_err());
    assert_eq!(d.library("library.tick", &a).unwrap()["skipped"], true);
}
