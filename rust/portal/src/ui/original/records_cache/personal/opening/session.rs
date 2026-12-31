use super::*;
use crate::{ui::original::preferences, workspace::Store};

fn reference() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/opening-session.json"
    ))
    .unwrap()
}
fn root() -> std::path::PathBuf {
    let base = std::env::temp_dir().join(format!("glpi-office-{}", team::guid().unwrap()));
    std::fs::create_dir(&base).unwrap();
    base
}
fn setup(case: &Value) -> (Value, LocalFileState) {
    let mut settings = preferences::defaults();
    settings["portalUrl"] = case["home"].clone();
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
        demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap();
    file.browser = case["home"].as_str().map(str::to_owned);
    file.loaded_at = case["extractedAt"].as_str().unwrap().to_owned();
    (settings, file)
}
#[test]
fn opening_640_replays_59_calls_across_private_storage_with_dates_and_stable_tokens() {
    let mut count = 0;
    for case in reference()["cases"].as_array().unwrap() {
        let base = root();
        let home = case["home"].as_str().unwrap();
        let key = case["doc"]["tickets"][0]["key"].as_str().unwrap();
        let open = || Store::open(&base, home, Role::Tech).unwrap();
        let store = open();
        let empty = store.private_records(Role::Tech, fresh).unwrap();
        store
            .save_personal_with_copy(
                Role::Tech,
                &empty,
                case["doc"].clone(),
                Some((key, &case["detail"])),
                || Ok(()),
            )
            .unwrap();
        drop(store);
        let (settings, file) = setup(case);
        let mut bodies = Bodies::default();
        let mut tokens = Vec::new();
        let historical = case["mode"] == "archive";
        for call in case["calls"].as_array().unwrap() {
            count += 1;
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let now = DateTime::parse_from_rfc3339("2026-12-30T12:00:00+01:00").unwrap()
                + chrono::TimeDelta::seconds(count);
            let work = Work {
                role,
                revision: case["revision"].as_u64().unwrap(),
                file: (case["mode"] != "noSource").then_some(&file),
                identity: "",
                settings: &settings,
                auto_read: true,
                now,
            };
            let store = open();
            let before = store.private_records(Role::Tech, fresh).unwrap();
            bodies.bind(before.scope(), 1);
            let mut doc = before.document.clone();
            let a = &call["input"];
            let op = call["op"].as_str().unwrap();
            let attempt = (|| -> Local<Value> {
                valid(&doc)?;
                let (answer, persist) = if op == "workplace.ticket.open" {
                    let target = remember(&work, historical, &mut doc, a)?;
                    let row = doc["tickets"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .find(|r| r["key"] == target.key)
                        .unwrap();
                    let failed = bodies.restore(&work, row, &store, &before)?;
                    (
                        bodies.present(&work, historical, &doc, &target, failed)?,
                        None,
                    )
                } else {
                    let row = &doc["tickets"][index(&doc, a)?];
                    let persist = (a["offline"] == true && row["offline"] != true)
                        .then_some((key, &bodies.details[key]));
                    (
                        update(&mut doc, a, now, !bodies.details[key].is_null())?,
                        persist,
                    )
                };
                valid(&doc)?;
                store.save_personal_with_copy(role, &before, doc, persist, || Ok(()))?;
                Ok(answer)
            })();
            assert_eq!(
                attempt.is_ok(),
                call["changed"] == true,
                "{count} {attempt:?}"
            );
            match attempt {
                Ok(mut result) => {
                    let t = if op == "workplace.ticket.open" {
                        &mut result["personal"]
                    } else {
                        &mut result
                    };
                    assert_eq!(
                        instant(&t["lastOpenedAt"]),
                        if op == "workplace.ticket.open" {
                            Some(now)
                        } else {
                            instant(&before.document["tickets"][0]["lastOpenedAt"])
                        }
                    );
                    t.as_object_mut().unwrap().remove("lastOpenedAt");
                    if let Some(token) = result["cache"]["sourceToken"]
                        .as_str()
                        .filter(|s| !s.is_empty())
                    {
                        assert!(token.len() == 64 && token.bytes().all(|b| b.is_ascii_hexdigit()));
                        let i = tokens.iter().position(|v| v == token).unwrap_or_else(|| {
                            tokens.push(token.to_owned());
                            tokens.len() - 1
                        });
                        result["cache"]["sourceToken"] = json!(i);
                    }
                    assert_eq!(result, call["result"], "{} {count} {a}", case["mode"]);
                }
                Err(message) => assert_eq!(
                    numbered_error(a, message).unwrap_or_else(|| message.to_owned()),
                    call["error"],
                    "{count}"
                ),
            }
            drop(store);
            let store = open();
            let latest = store.private_records(Role::Tech, fresh).unwrap();
            assert_eq!(
                latest.document["activeTicketKey"], call["activeTicketKey"],
                "{count}"
            );
            assert_eq!(
                latest.document["openTicketKeys"], call["openTicketKeys"],
                "{count}"
            );
            assert_eq!(
                store
                    .read_personal_copy(Role::Tech, &latest, key)
                    .unwrap()
                    .is_some(),
                call["offline"] == true
            );
            if call["changed"] == false {
                assert_eq!(latest, before)
            }
        }
        std::fs::remove_dir_all(&base).unwrap();
    }
    assert_eq!(count, 59);
}

#[test]
fn offline_identity_mismatch_or_revocation_never_replaces_the_committed_body() {
    let base = root();
    let c = &reference()["cases"][0];
    let key = c["doc"]["tickets"][0]["key"].as_str().unwrap();
    let store = Store::open(&base, c["home"].as_str().unwrap(), Role::Tech).unwrap();
    let load = || store.private_records(Role::Tech, fresh).unwrap();
    let empty = load();
    let save = |before, detail: &Value, check: Local<()>| {
        store.save_personal_with_copy(
            Role::Tech,
            before,
            c["doc"].clone(),
            Some((key, detail)),
            || check,
        )
    };
    save(&empty, &c["detail"], Ok(())).unwrap();
    let current = load();
    let mut altered = c["detail"].clone();
    altered["title"] = json!("Autre contenu");
    assert_eq!(save(&current, &altered, Err(PROFILE)), Err(PROFILE));
    altered["ticket"]["id"] = json!("19");
    assert!(save(&current, &altered, Ok(())).is_err());
    assert!(store.read_personal_copy(Role::User, &current, key).is_err());
    assert_eq!(load(), current);
    assert_eq!(
        store
            .read_personal_copy(Role::Tech, &current, key)
            .unwrap()
            .unwrap(),
        c["detail"]
    );
    assert_eq!(
        std::fs::read_dir(base.join(store.scope()))
            .unwrap()
            .filter_map(|r| r.ok())
            .filter(|f| f.file_name().to_string_lossy().starts_with("offline-"))
            .count(),
        1
    );
    drop(store);
    std::fs::remove_dir_all(&base).unwrap();
}
