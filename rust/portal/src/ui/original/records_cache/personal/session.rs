use super::*;
use crate::{ui::original::preferences, workspace::Store};

#[test]
fn personal_640_replays_55_calls_including_rejected_changes_and_disk_order() {
    let fixtures: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/personal-session.json"
    ))
    .unwrap();
    let mut count = 0;
    for case in fixtures["cases"].as_array().unwrap() {
        let mut settings = preferences::defaults();
        let home = case["sourceUrl"]
            .as_str()
            .unwrap()
            .split_once("front/ticket.php")
            .unwrap()
            .0;
        settings["portalUrl"] = json!(home);
        let mut data = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                serde_json::from_value(case["headers"].clone()).unwrap(),
                serde_json::from_value(case["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        data.browser = Some(home.into());
        data.mapping = demo::correspondance::State::restored(
            &json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}),
        )
        .unwrap();
        let mut doc = fresh();
        let revision = case["revision"].as_u64().unwrap();
        for call in case["calls"].as_array().unwrap() {
            let role = if call["role"] == "tech" {
                Role::Tech
            } else {
                Role::User
            };
            let work = Work {
                role,
                revision,
                file: (case["mode"] == "browser").then_some(&data),
                identity: "",
                settings: &settings,
                auto_read: true,
                now: "2026-12-30T12:00:00+01:00".parse().unwrap(),
            };
            count += 1;
            let mut next = doc.clone();
            let op = call["op"].as_str().unwrap();
            let input = &call["input"];
            let mut events = vec![];
            match work.request(&mut next, op, input) {
                Ok(result) => {
                    assert_eq!(call["error"], "", "{op} {count}");
                    assert_eq!(result, call["result"], "{op} {count}");
                    valid(&next).unwrap();
                    if host::writes(op, input) {
                        events
                            .push(json!({"name":"workplace.changed","data":{"revision":revision}}));
                        doc = next;
                    } else if op == "workplace.reminders.check" {
                        events.push(json!({"name":"workplace.reminders.due","data":{"count":result["count"]}}));
                    }
                }
                Err(message) => assert_eq!(call["error"], message, "{op} {count}"),
            }
            assert_eq!(Value::Array(events), call["events"], "{op} {count}");
            let order = doc["tickets"]
                .as_array()
                .unwrap()
                .iter()
                .map(|t| select(t, &["id", "queueOrder"]))
                .collect::<Vec<_>>();
            assert_eq!(Value::Array(order), call["order"], "{op} {count}");
        }
    }
    assert_eq!(count, 55);
}
#[test]
fn protected_document_reopens_rejects_stale_roles_and_never_resets_a_corrupt_store() {
    let base = std::env::temp_dir().join(format!("glpi-personal-{}", team::guid().unwrap()));
    std::fs::create_dir(&base).unwrap();
    let open = |home| Store::open(&base, home, Role::Tech).unwrap();
    let site = "https://private.example/glpi/";
    let mut doc = fresh();
    doc["daySearch"] = json!("FILTRE-PRIVE-FICTIF");
    let store = open(site);
    let path = base.join(store.scope()).join("personal.v1");
    let before = store.private_records(Role::Tech, fresh).unwrap();
    assert!(store.private_records(Role::User, fresh).is_err());
    assert!(
        store
            .save_private_records(Role::Tech, &before, doc.clone(), || Err(PROFILE))
            .is_err()
    );
    assert!(!path.exists());
    store
        .save_private_records(Role::Tech, &before, doc.clone(), || Ok(()))
        .unwrap();
    assert!(
        store
            .save_private_records(Role::Tech, &before, fresh(), || Ok(()))
            .is_err()
    );
    drop(store);
    assert_eq!(
        open(site)
            .private_records(Role::Tech, fresh)
            .unwrap()
            .document,
        doc
    );
    assert_eq!(
        open("https://other.invalid/")
            .private_records(Role::Tech, fresh)
            .unwrap()
            .document,
        fresh()
    );
    let mut bytes = std::fs::read(&path).unwrap();
    assert!(!String::from_utf8_lossy(&bytes).contains("FILTRE-PRIVE-FICTIF"));
    bytes[0] ^= 1;
    std::fs::write(&path, &bytes).unwrap();
    assert!(open(site).private_records(Role::Tech, fresh).is_err());
    assert_eq!(std::fs::read(&path).unwrap(), bytes);
    std::fs::remove_dir_all(&base).unwrap();
}
