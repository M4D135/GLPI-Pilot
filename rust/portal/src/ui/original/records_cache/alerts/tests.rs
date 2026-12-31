use super::*;
mod desk;

fn reference() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../parity/alertport-session.json"
    ))
    .unwrap()
}
fn table(data: &Value) -> List {
    List::from_snapshot(
        serde_json::from_value(data["headers"].clone()).unwrap(),
        serde_json::from_value(data["rows"].clone()).unwrap(),
    )
    .unwrap()
}
fn settings(fixture: &Value) -> Value {
    json!({"dashboard":{"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}},
        "sources":fixture["profiles"]})
}
fn clock(fixture: &Value) -> Time {
    at(fixture["clock"].as_str().unwrap()).unwrap()
}
#[test]
fn alerts_deadlines_priorities_duplicates_and_unbounded_source_numbers() {
    let data = json!({"headers":["ID","Statut","Urgence","Impact","Priorité","Limite","Jours","Note","Enquête"],
    "rows":[
        ["1 234","Nouveau","5","3","Haute","2026-01-17","1e308","4,5","Oui"],
        ["1234","En attente","5","3","Très haute","2026-01-16","1e308","0","Oui"],
        ["0","Clos","0","4","4","invalide","-5","8","Non"]
    ]});
    let settings = json!({"dashboard":{"numberCulture":"fr-FR","priorityRules":{"3:5":4},
        "columnMappings":{"id":"ID","status":"Statut","urgency":"Urgence","impact":"Impact","priority":"Priorité",
            "due":"Limite","reportedAge":"Jours","satisfaction":"Note","satisfaction-invited":"Enquête"}}});
    let map = demo::correspondance::State::restored(&settings["dashboard"]).unwrap();
    let table = table(&data);
    let session = Value::Null;
    let now = at("2026-01-18T12:00:00+01:00").unwrap();
    let ctx = Context {
        source: Some(Source::local(&table, &session, "", now.naive_local(), &map)),
        settings: &settings,
        session: &session,
        role: Role::Tech,
        now,
        revision: 0,
    };
    let wanted = HashSet::from([
        "overdue",
        "overdue-pending",
        "invalid-dates",
        "duplicate",
        "priority-rule-mismatch",
        "source-age-mean",
        "satisfaction-score",
    ]);
    let metrics = measures::all(&ctx, Some(&wanted)).unwrap();
    let by_key = |key: &str| metrics.iter().find(|m| m.key == key).unwrap();
    assert_eq!(by_key("duplicate").rows.as_ref(), &[0, 1]);
    assert_eq!(by_key("overdue").rows.as_ref(), &[0]);
    assert_eq!(by_key("overdue-pending").rows.as_ref(), &[1]);
    assert_eq!(by_key("invalid-dates").rows.as_ref(), &[2]);
    assert_eq!(by_key("priority-rule-mismatch").rows.as_ref(), &[1]);
    assert_eq!(by_key("source-age-mean").value, Some(1e308));
    assert_eq!(by_key("satisfaction-score").value, Some(2.25));
}
fn compare(actual: &Value, expected: &Value, path: &str) {
    match (actual, expected) {
        (Value::Array(a), Value::Array(b)) => {
            assert_eq!(a.len(), b.len(), "{path}");
            for (i, (x, y)) in a.iter().zip(b).enumerate() {
                compare(x, y, &format!("{path}/{i}"))
            }
        }
        (Value::Object(a), Value::Object(b)) => {
            assert_eq!(a.len(), b.len(), "{path}");
            for (k, x) in a {
                assert!(b.contains_key(k), "{path}/{k}");
                compare(x, &b[k], &format!("{path}/{k}"))
            }
        }
        _ => assert_eq!(actual, expected, "{path}"),
    }
}

#[test]
fn alerts_640_replays_74_calls_including_reopens_all_109_source_measures_and_events() {
    let reference = reference();
    let settings = settings(&reference);
    let mapping = demo::correspondance::State::restored(&settings["dashboard"]).unwrap();
    let now = clock(&reference);
    let mut journal = Journal::default();
    let (mut created, mut errors, mut events) = (0, 0, 0);
    let calls = reference["calls"].as_array().unwrap();
    for (i, step) in calls.iter().enumerate() {
        let op = step["op"].as_str().unwrap();
        let data = step["source"]
            .as_u64()
            .map(|pos| &reference["sources"][pos as usize]);
        let table = data.map(table);
        let empty = Value::Null;
        let session = data.map_or(&empty, |s| &s["session"]);
        let source = table
            .as_ref()
            .map(|t| Source::local(t, session, "", now.naive_local(), &mapping));
        let ctx = Context {
            source,
            session,
            settings: &settings,
            now,
            role: Role::parse(step["role"].as_str().unwrap()).unwrap(),
            revision: step["revision"].as_u64().unwrap(),
        };
        let mut a = step["input"].clone();
        match step["shape"].as_str().unwrap() {
            "tooMany" => {
                a["rules"] = Value::Array(
                    (1..=51)
                        .map(|id| json!({"id":format!("{id:032}")}))
                        .collect(),
                )
            }
            "longReason" => a["reason"] = json!(format!("{}😀", "x".repeat(1999))),
            "" => (),
            _ => panic!("Unknown input shape"),
        }
        if step["reopen"] == true {
            journal = serde_json::from_value(json!(journal)).unwrap();
            assert!(journal.incidents.iter().all(|i| i.rows.is_empty()));
        }
        let before = json!(journal);
        let entry = format!("call {i} {op}");
        match journal.request(&ctx, op, &a, || {
            created += 1;
            Ok(format!("f{created:031}"))
        }) {
            Ok(response) => {
                assert_eq!(step["error"], "", "{entry}");
                compare(&response.value, &step["result"], &entry);
                events += usize::from(response.event.is_some());
                assert_eq!(
                    response.event.unwrap_or_default(),
                    step["notified"],
                    "{entry}"
                );
                if !response.save {
                    assert_eq!(before, json!(journal), "{entry}");
                }
            }
            Err(error) => {
                assert_eq!(error, step["error"].as_str().unwrap(), "{entry}");
                assert!(step["result"].is_null() && step["notified"].is_null());
                assert_eq!(before, json!(journal), "{entry}");
                errors += 1;
            }
        }
    }
    assert_eq!((calls.len(), created, errors, events), (74, 6, 29, 10));
}
#[test]
fn alerts_encrypted_journal_guards_roles_transactions_and_stale_instances() {
    let fixture = reference();
    let settings = settings(&fixture);
    let root = std::env::temp_dir().join(format!("glpi-alerts-{}", team::guid().unwrap()));
    let mut ctx = Context {
        source: None,
        session: &fixture["sources"][2]["session"],
        settings: &settings,
        now: clock(&fixture),
        role: Role::User,
        revision: 0,
    };
    let mut first = Book::default();
    let mut second = Book::default();
    let rules =
        json!({"rules":[{"id":"a".repeat(32),"name":"SyntheticRuleLocal","metricKey":"active"}]});
    let none = json!({});
    assert_eq!(
        first
            .transact(&root, &ctx, "alerts.get", &none, || Ok(()))
            .err(),
        Some(personal::DENIED)
    );
    assert!(!root.exists());
    ctx.role = Role::Tech;
    first
        .transact(&root, &ctx, "alerts.get", &none, || Ok(()))
        .unwrap();
    let stored = second
        .transact(&root, &ctx, "alerts.rules", &rules, || Ok(()))
        .unwrap()
        .value;
    let path = root.join("alerts-v1");
    let bytes = std::fs::read(&path).unwrap();
    assert!(!String::from_utf8_lossy(&bytes).contains("SyntheticRuleLocal"));
    ctx.role = Role::Admin;
    let clear = json!({"rules":[]});
    assert!(
        first
            .transact(&root, &ctx, "alerts.rules", &clear, || Ok(()))
            .is_err()
    );
    let current = first
        .transact(&root, &ctx, "alerts.get", &none, || Ok(()))
        .unwrap();
    assert_eq!(current.value["rules"], stored);
    let calls = std::cell::Cell::new(0);
    let rejected = first.transact(&root, &ctx, "alerts.rules", &clear, || {
        calls.set(calls.get() + 1);
        if calls.get() >= 3 {
            Err(PROFILE)
        } else {
            Ok(())
        }
    });
    assert_eq!(rejected.err(), Some(PROFILE));
    assert_eq!(std::fs::read(&path).unwrap(), bytes);
    let _ = std::fs::remove_dir_all(&root);
}
#[test]
fn alerts_retains_the_last_hundred_actions_and_never_acts_for_an_unknown_id() {
    let fixture = reference();
    let mut journal = Journal::default();
    let mut alert = Incident {
        id: "a".repeat(32),
        active: true,
        ..Default::default()
    };
    let when = clock(&fixture);
    alert.rows = Arc::from([3, 5]);
    journal.incidents.push(alert);
    assert!(
        !journal
            .mutate(
                "alerts.resolve",
                &json!({"id":"unknown","reason":"Motif"}),
                when
            )
            .unwrap()
    );
    assert_eq!(journal.incidents[0].rows.as_ref(), &[3, 5]);
    let valid = json!({"id":"a".repeat(32)});
    for _ in 0..103 {
        assert!(journal.mutate("alerts.acknowledge", &valid, when).unwrap());
    }
    assert_eq!(journal.incidents[0].history.len(), 100);
    assert!(journal.incidents[0].rows.is_empty());
    assert!(
        journal
            .mutate(
                "alerts.snooze",
                &json!({"id":"a".repeat(32),"minutes":5}),
                when
            )
            .unwrap()
    );
    assert_eq!(journal.incidents[0].state(when), "Reportée");
    assert_eq!(
        journal.incidents[0].state(when + chrono::TimeDelta::minutes(5)),
        "Prise en compte"
    );
}
