//! Replay the HP recording of the 6.4 handlers. The two script pages replace
//! a live browser, and only the BGE boundary receives synthetic vectors.
use super::*;
use crate::{
    document::IndexRow,
    library::index::tests::{Fixture, receive_doc},
};
fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../parity/titleindex-session.json"
    ))
    .unwrap()
}
fn receive_pages(db: &mut Library, capture: &Value) {
    for s in capture["rows"].as_array().unwrap() {
        let seed: crate::document::Seed = serde_json::from_value(s.clone()).unwrap();
        let id = seed.ticket.id.parse::<u64>().unwrap();
        let row = IndexRow {
            id,
            headers: &seed.index_headers,
            cells: &seed.index_values,
            title: &seed.title,
            status: &seed.status,
            category: &seed.category,
            modified: "",
            reliable: None,
        };
        let observed = Doc::from_index(&db.state.site, "fixture-6.4", row).unwrap();
        assert_eq!(json!(observed.seed.ticket), s["ticket"]);
        let mut detail = json!(crate::document::public_index_example(id))["detail"].take();
        detail["ticket"] = s["ticket"].clone();
        detail["title"] = s["title"].clone();
        let run = team::guid().unwrap();
        let mut doc = observed
            .attach_read(detail)
            .unwrap()
            .capture_provisional(&run)
            .unwrap();
        assert!(doc.capture_confirm(&run).unwrap());
        assert!(doc.confirmed() && doc.complete());
        receive_doc(db, doc, true);
    }
}
fn run_step(db: &Library, step: &Value, busy: &mut bool, prepared: &mut usize) -> Result<Value> {
    let role = match step["role"].as_str() {
        Some("user") => Role::User,
        Some("admin") => Role::Admin,
        _ => Role::Tech,
    };
    let command = step["command"].as_str().unwrap();
    let args = &step["args"];
    if command == "reopen" {
        assert!(!*busy);
        let index = db.original_index("library.index.get", &Value::Null, || role)?;
        let history = db.history_command("library.history.get", role, &|| Ok(()))?;
        return Ok(
            json!({"state":index["state"],"schedule":index["schedule"],"enabled":history["enabled"]}),
        );
    }
    if command == "store.search" {
        let answer = db.original_index("library.index.search", args, || role)?;
        let ids = answer["items"]
            .as_array()
            .unwrap()
            .iter()
            .map(|row| {
                assert_eq!(row["indexOnly"], true);
                assert_eq!(row["score"], 0);
                assert!(row["seed"].get("fields").is_none());
                assert!(row.get("detail").is_none());
                assert_eq!(
                    row["textHash"],
                    hash(row["embeddingText"].as_str().unwrap())
                );
                row["seed"]["ticket"]["id"].clone()
            })
            .collect::<Vec<_>>();
        return Ok(json!({"total":answer["total"],"indexOnly":answer["indexOnly"],"ids":ids}));
    }
    let op = format!("library.{command}");
    access(role, &op, *busy)?;
    if command.starts_with("history.") {
        return db.history_command(&op, role, &|| Ok(()));
    }
    let mut prepare = || {
        db.embed_titles(
            || role,
            |texts| {
                *prepared += texts.len();
                Ok(vec![vec![3u8; 1024]; texts.len()])
            },
        )
        .map(|_| ())
    };
    let mut answer = db.title_request(&op, args, || role, 2, &mut prepare)?;
    match command {
        "index.start" | "index.resume" => {
            assert_eq!(answer["delay"], 1250);
            *busy = answer["state"]["complete"] == false;
            if !*busy {
                prepare()?;
            }
            admission(&mut answer);
        }
        "index.pause" => *busy = false,
        "index.get" if *busy => running(&mut answer),
        _ => (),
    }
    Ok(answer)
}
fn date(stamp: &mut Value) {
    if !stamp.is_null() {
        chrono::DateTime::parse_from_rfc3339(stamp.as_str().unwrap()).unwrap();
        *stamp = json!("@date");
    }
}
fn compare(
    db: &Library,
    step: &Value,
    mut got: Value,
    seq: usize,
    run: &mut Option<String>,
    capture: &Value,
) {
    let mut expected = step["answer"].clone();
    if let Some(schedule) = got.get_mut("schedule") {
        date(&mut schedule["nextAt"]);
    }
    if let Some(state) = got.get_mut("state") {
        let role = if step["role"] == "admin" {
            Role::Admin
        } else {
            Role::Tech
        };
        let prefix = db.index_prefix(role).unwrap();
        assert_eq!(state["sourceKey"], hash(&prefix));
        state["sourceKey"] = json!("@source");
        if state["runId"] != "" {
            let id = state["runId"].as_str().unwrap().to_string();
            assert!(team::identifier(&id));
            assert_eq!(run.get_or_insert(id.clone()).as_str(), id);
            state["runId"] = json!("@run0");
            for k in ["startedAt", "updatedAt", "totalObservedAt"] {
                date(&mut state[k]);
            }
            assert_eq!(state["installation"], capture["site"]);
            if state["scope"] != "" {
                // Local replicas use the validated role/site prefix. A browser
                // has a different identity and must not be impersonated.
                assert_eq!(state["scope"], prefix);
                assert_eq!(expected["state"]["scope"], capture["scope"]);
                state["scope"] = json!("@scope");
                expected["state"]["scope"] = json!("@scope");
            }
            // The desktop must describe only its local replica. Do not copy
            // 6.4 wording that implies a live GLPI request took place.
            assert!(
                state["message"]
                    .as_str()
                    .unwrap()
                    .contains("Réplique locale")
            );
            state.as_object_mut().unwrap().remove("message");
            expected["state"].as_object_mut().unwrap().remove("message");
            if let Some(activity) = got.get_mut("activity") {
                assert!(
                    activity["message"]
                        .as_str()
                        .unwrap()
                        .contains("Réplique locale")
                );
                activity.as_object_mut().unwrap().remove("message");
                expected["activity"]
                    .as_object_mut()
                    .unwrap()
                    .remove("message");
            }
        }
    }
    if step["command"] == "index.get" {
        // Presence of a signed local model is reported by the host, never by
        // the store. Its separate integration test owns that check.
        assert_eq!(
            expected.as_object_mut().unwrap().remove("meaningAvailable"),
            Some(json!(true))
        );
    }
    assert_eq!(got, expected, "step {seq}, {}", step["command"]);
}
#[test]
fn title_index_64_local_permissions_restart_pause_and_store_ranking() {
    let capture = fixture();
    let root = Fixture::new();
    let calls = capture["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 84);
    let mut run = None;
    let mut busy = false;
    let mut prepared = 0;
    let mut failed = 0;
    for (i, step) in calls.iter().enumerate() {
        let mut db = Library::open(&root.0, capture["site"].as_str().unwrap(), Role::Tech).unwrap();
        if i == 53 {
            receive_pages(&mut db, &capture);
        }
        match run_step(&db, step, &mut busy, &mut prepared) {
            Ok(answer) => {
                assert_eq!(step["error"].as_str().unwrap_or(""), "", "step {i}");
                compare(&db, step, answer, i, &mut run, &capture);
            }
            Err(message) => {
                assert_eq!(step["error"], message, "step {i}, {}", step["command"]);
                assert_eq!(step["answer"], Value::Null);
                failed += 1;
            }
        }
    }
    assert_eq!((failed, prepared, busy), (41, 4, false));
}
#[test]
fn title_timer_rechecks_role_and_is_durable_on_cancel_or_restart() {
    let root = Fixture::new();
    let mut db = root.open();
    let tech = || Role::Tech;
    receive_doc(&mut db, crate::document::public_index_example(212), true);
    let initial = db
        .original_index(
            "library.index.start",
            &json!({"filter":{"status":"all"}}),
            tech,
        )
        .unwrap();
    let prefix = db.index_prefix(tech()).unwrap();
    let mut s = Schedule::parse(&json!({"automatic":true,"delayMilliseconds":1480}), true).unwrap();
    s.next_at = Some("2020-01-01T00:00:00Z".into());
    assert!(s.store(&db, &prefix, Role::Tech, &|| Role::Admin).is_err());
    assert!(!Schedule::read(&db, &prefix).unwrap().automatic);
    s.store(&db, &prefix, tech(), &tech).unwrap();
    drop(db);
    let db = root.open();
    assert!(
        db.original_index("refresh_index", &Value::Null, || Role::User)
            .is_err()
    );
    assert_eq!(
        db.original_index("refresh_index", &Value::Null, || Role::Admin)
            .unwrap()["idle"],
        true
    );
    let update = db
        .original_index("refresh_index", &Value::Null, tech)
        .unwrap();
    assert_eq!(update["state"]["complete"], true);
    assert_eq!(update["delay"], 1480);
    assert_ne!(update["state"]["runId"], initial["state"]["runId"]);
    assert!(!Schedule::read(&db, &prefix).unwrap().due().unwrap());
    assert_eq!(
        db.original_index("refresh_index", &Value::Null, tech)
            .unwrap()["idle"],
        true
    );
    s.store(&db, &prefix, tech(), &tech).unwrap();
    db.original_index("library.index.pause", &Value::Null, tech)
        .unwrap();
    drop(db);
    let db = root.open();
    assert!(Schedule::read(&db, &prefix).unwrap().held);
    assert_eq!(
        db.original_index("refresh_index", &Value::Null, tech)
            .unwrap()["idle"],
        true
    );
    assert_eq!(
        db.original_index("library.index.get", &Value::Null, tech)
            .unwrap()["state"]["runId"],
        update["state"]["runId"]
    );
}
