//! Windows reference is generated twice by AlertDesk.cs under disposable
//! profiles. Both callers use the same journal, mapping and calculation code.
use super::*;

fn fixture() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/alertdesk-session.json"
    )))
    .unwrap()
}

fn projected(data: &Value, entries: &Value) -> Value {
    let mut settings = json!({"dashboard":data["timed"][0]["dashboard"],"automation":data["automation"],"sources":data["profiles"]});
    settings["automation"]["health"] = entries.clone();
    settings
}

fn precise(actual: &Value, expected: &Value, label: &str) {
    if actual == expected {
        return;
    }
    let (a, b) = (
        actual.as_f64().unwrap_or(f64::NAN),
        expected.as_f64().unwrap_or(f64::NAN),
    );
    assert!(
        a.is_finite()
            && b.is_finite()
            && (a.fract() != 0.0 || b.fract() != 0.0)
            && (a - b).abs() <= 8. * f64::EPSILON * a.abs().max(b.abs()).max(1.0),
        "{label}: {actual} vs {expected}"
    );
}

#[test]
fn alertdesk_640_436_native_and_16_query_measures_including_samples_and_exact_contributors() {
    let data = fixture();
    let now = clock(&data);
    let mut counts = (0, 0);
    for (n, item) in data["timed"].as_array().unwrap().iter().enumerate() {
        let settings = json!({"dashboard":item["dashboard"]});
        let mapping = demo::correspondance::State::restored(&settings["dashboard"]).unwrap();
        let table = table(item);
        let mut source = Source::local(&table, &Value::Null, "", now.naive_local(), &mapping);
        source.queries = data["queries"].as_array().unwrap();
        let ctx = Context {
            source: Some(source),
            session: &Value::Null,
            settings: &settings,
            now,
            role: Role::Tech,
            revision: 0,
        };
        let all = measures::survey(&ctx, None, true).unwrap();
        let labels = measures::all(&ctx, None).unwrap();
        let from_csharp = item["metrics"].as_array().unwrap();
        assert_eq!(
            (all.len(), labels.len(), from_csharp.len()),
            (113, 113, 113)
        );
        for ((metric, concise), want) in all.iter().zip(labels).zip(from_csharp) {
            let path = format!("time {n}/{}", metric.key);
            assert_eq!(metric.key, want["key"].as_str().unwrap(), "{path}");
            assert_eq!(metric.label, want["label"].as_str().unwrap(), "{path}");
            assert_eq!(metric.unit, want["unit"].as_str().unwrap(), "{path}");
            assert_eq!(json!(metric.sample), want["sample"], "{path}");
            assert_eq!(json!(metric.rows.as_ref()), want["rows"], "{path}");
            precise(&metric.view()["value"], &want["value"], &path);
            assert_eq!(concise.view(), metric.view(), "{path}");
            assert!(concise.rows.is_empty(), "{path}");
            if metric.key.starts_with("query:") {
                counts.1 += 1;
            } else {
                counts.0 += 1;
            }
        }
        let key = "query:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        let wanted = HashSet::from([key, "pending-share"]);
        let selected = measures::all(&ctx, Some(&wanted)).unwrap();
        assert_eq!(selected.len(), 2);
        for actual in selected {
            let original = all.iter().find(|m| m.key == actual.key).unwrap();
            assert_eq!(actual.view(), original.view());
            assert_eq!(actual.sample, original.sample);
            assert_eq!(actual.rows, original.rows);
        }
    }
    assert_eq!(counts, (436, 16));
}

struct Directory(std::path::PathBuf);
impl Directory {
    fn disposable() -> Self {
        let path = std::env::temp_dir().join(format!("glpi-alertdesk-{}", team::guid().unwrap()));
        std::fs::create_dir(&path).unwrap();
        Self(path)
    }
}
impl Drop for Directory {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn normalize_ids(op: &str, result: &mut Value, ids: &mut HashMap<String, String>) {
    let items = match op {
        "alerts.get" => &mut result["incidents"],
        "alerts.evaluate" => result,
        _ => return,
    };
    let mut seen = HashSet::new();
    for row in items.as_array_mut().unwrap() {
        let raw = row["id"].as_str().unwrap().to_owned();
        assert!(team::identifier(&raw) && seen.insert(raw.clone()));
        let index = ids.len() + 1;
        row["id"] = json!(
            ids.entry(raw)
                .or_insert_with(|| format!("f{index:031}"))
                .as_str()
        );
    }
}

#[test]
fn alertdesk_640_same_encrypted_book_for_manual_and_post_collection_evaluation() {
    let data = fixture();
    let root = Directory::disposable();
    let now = clock(&data);
    let path = root.0.join("alerts-v1");
    let mut book = Book::default();
    let mut ids = HashMap::new();
    let (mut automated, mut errors, mut signals) = (0, 0, 0);
    let mapping = demo::correspondance::State::restored(&data["timed"][0]["dashboard"]).unwrap();
    let cases = data["calls"].as_array().unwrap();
    for (n, c) in cases.iter().enumerate() {
        let input = &c["input"];
        let settings = projected(&data, &c["health"]);
        let src = c["source"]
            .as_u64()
            .map(|pos| &data["sources"][pos as usize]);
        let table = src.map(table);
        let session = src.map_or(&Value::Null, |s| &s["session"]);
        let source = table.as_ref().map(|t| {
            let mut s = Source::local(t, session, "", now.naive_local(), &mapping);
            s.queries = data["queries"].as_array().unwrap();
            s
        });
        let ctx = Context {
            source,
            session,
            settings: &settings,
            now,
            role: Role::parse(c["role"].as_str().unwrap()).unwrap(),
            revision: c["revision"].as_u64().unwrap(),
        };
        let op = if c["automatic"] == true {
            automated += 1;
            assert_eq!(c["op"], "alerts.evaluate");
            assert!(!OPS.contains(&AFTER_COLLECTION));
            AFTER_COLLECTION
        } else {
            c["op"].as_str().unwrap()
        };
        if c["reopen"] == true {
            book = Book::default();
        }
        let before = std::fs::read(&path).ok();
        let key = format!("command {n} {op}");
        match book.transact(&root.0, &ctx, op, input, || Ok(())) {
            Ok(mut actual) => {
                assert_eq!(c["error"], "", "{key}");
                normalize_ids(op, &mut actual.value, &mut ids);
                compare(&actual.value, &c["result"], &key);
                signals += usize::from(actual.event.is_some());
                assert_eq!(actual.event.unwrap_or_default(), c["notified"], "{key}");
                if !actual.save {
                    assert_eq!(std::fs::read(&path).ok(), before, "{key}");
                }
            }
            Err(error) => {
                assert_eq!(error, c["error"].as_str().unwrap(), "{key}");
                assert!(c["result"].is_null() && c["notified"].is_null());
                assert_eq!(std::fs::read(&path).ok(), before, "{key}");
                errors += 1;
            }
        }
    }
    assert_eq!(
        (cases.len(), automated, errors, signals, ids.len()),
        (34, 7, 4, 10, 4)
    );
    let bytes = std::fs::read(path).unwrap();
    let text = String::from_utf8_lossy(&bytes);
    assert!(!text.contains("Tickets ouverts") && !text.contains("desk.invalid"));
}

#[test]
fn alertdesk_640_health_from_the_selected_installation_and_exact_freshness_boundary() {
    let data = fixture();
    let now = clock(&data);
    let series = data["healthCases"].as_array().unwrap();
    assert_eq!(series.len(), 7);
    for (n, test) in series.iter().enumerate() {
        let settings = projected(&data, &test["entries"]);
        let ctx = Context {
            source: None,
            session: &Value::Null,
            settings: &settings,
            now,
            role: Role::Tech,
            revision: 0,
        };
        assert_eq!(json!(storage::health(&ctx)), test["result"], "case {n}");

        // Only the operation book is authoritative. Ignore a forged
        // settings.health entry and do not transfer the operation log.
        let mut config = settings.clone();
        config["automation"]["health"] =
            json!([{"sourceId":data["profiles"][0]["id"],"consecutiveFailures":73}]);
        let operations = json!({"health":test["entries"],"log":["private-log"]});
        let projected = storage::health_view(&config, &operations).unwrap();
        let exported = projected.to_string();
        assert!(!exported.contains("private-log") && !exported.contains("Incident fictif"));
        for (stored, row) in test["entries"]
            .as_array()
            .unwrap()
            .iter()
            .zip(projected["automation"]["health"].as_array().unwrap())
        {
            let time = at(stored["lastAttempt"].as_str().unwrap()).unwrap();
            let projected_time = at(row["lastAttempt"].as_str().unwrap()).unwrap();
            assert_eq!(projected_time.timestamp(), time.timestamp());
            assert_eq!(
                projected_time.naive_local(),
                crate::schedule::local_time(time.timestamp()).unwrap()
            );
        }
        let machine = Context {
            settings: &projected,
            ..ctx
        };
        let messages = storage::health(&machine);
        if n == 2 {
            // The original journal has local times. Rust jobs store UTC
            // seconds, so the display must follow the actual desktop zone.
            let t = at(test["when"].as_str().unwrap()).unwrap();
            let wall = crate::schedule::local_time(t.timestamp()).unwrap();
            assert_eq!(
                messages,
                vec![format!(
                    "Source A : 2 échecs consécutifs ; dernier essai {}.",
                    wall.format("%d/%m %H:%M")
                )]
            );
        } else {
            assert_eq!(json!(messages), test["result"], "desktop case {n}");
        }
    }
}
#[test]
fn alertdesk_no_automatic_mutation_for_local_or_unverified_owners() {
    let data = fixture();
    let now = clock(&data);
    let root = Directory::disposable();
    let settings = projected(&data, &json!([]));
    let map = demo::correspondance::State::restored(&settings["dashboard"]).unwrap();
    let table = table(&data["sources"][0]);
    let mut book = Book::default();
    let input = &data["calls"][1]["input"];
    let mut session = data["sources"][0]["session"].clone();
    let ctx = Context {
        role: Role::Tech,
        now,
        source: None,
        session: &Value::Null,
        settings: &settings,
        revision: 0,
    };
    book.transact(&root.0, &ctx, "alerts.rules", input, || Ok(()))
        .unwrap();
    let path = root.0.join("alerts-v1");
    let prior = std::fs::read(&path).unwrap();
    for key in ["fileSource", "historical", "cachedSource", "testMode"] {
        session[key] = true.into();
        let local = Context {
            role: Role::Admin,
            now,
            session: &session,
            settings: &settings,
            revision: 1,
            source: Some(Source::local(&table, &session, "", now.naive_local(), &map)),
        };
        let answer = book
            .transact(&root.0, &local, AFTER_COLLECTION, &Value::Null, || Ok(()))
            .unwrap();
        assert!(!answer.save && answer.event.is_none() && answer.value.is_null());
        session[key] = false.into();
    }
    let mut live = Context {
        role: Role::User,
        now,
        session: &session,
        settings: &settings,
        revision: 2,
        source: Some(Source::local(&table, &session, "", now.naive_local(), &map)),
    };
    assert_eq!(
        book.transact(&root.0, &live, AFTER_COLLECTION, &Value::Null, || Ok(()))
            .err(),
        Some(personal::DENIED)
    );
    live.role = Role::Tech;
    let passed = std::cell::Cell::new(false);
    assert_eq!(
        book.transact(&root.0, &live, AFTER_COLLECTION, &Value::Null, || {
            if passed.replace(true) {
                Err(PROFILE)
            } else {
                Ok(())
            }
        })
        .err(),
        Some(PROFILE)
    );
    assert_eq!(std::fs::read(path).unwrap(), prior);
}

#[test]
fn alertdesk_640_declared_ages_and_integer_series_per_number_culture() {
    let data: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/alertseries-session.json"
    )))
    .unwrap();
    let now = clock(&data);
    let list = table(&data);
    let mut scans = 0;
    let mut reported = 0;
    for series in data["results"].as_array().unwrap() {
        let settings = json!({"dashboard":{"columnMappings":data["columnMappings"],"valueDictionaries":data["valueDictionaries"],
            "numberCulture":series["culture"]}});
        let mapping = demo::correspondance::State::restored(&settings["dashboard"]).unwrap();
        let ctx = Context {
            source: Some(Source::local(
                &list,
                &Value::Null,
                "",
                now.naive_local(),
                &mapping,
            )),
            session: &Value::Null,
            settings: &settings,
            now,
            role: Role::Tech,
            revision: 0,
        };
        let result = measures::survey(&ctx, None, true).unwrap();
        let expected = series["metrics"].as_array().unwrap();
        assert_eq!((result.len(), expected.len()), (109, 109));
        for (metric, want) in result.iter().zip(expected) {
            let path = format!("{} {}", series["culture"], metric.key);
            assert_eq!(metric.key, want["key"].as_str().unwrap(), "{path}");
            assert_eq!(metric.label, want["label"].as_str().unwrap(), "{path}");
            assert_eq!(metric.unit, want["unit"].as_str().unwrap(), "{path}");
            assert_eq!(json!(metric.sample), want["sample"], "{path}");
            assert_eq!(json!(metric.rows.as_ref()), want["rows"], "{path}");
            precise(&metric.view()["value"], &want["value"], &path);
            if metric.key.starts_with("source-") {
                assert!(metric.value.is_some(), "{path}");
                reported += 1;
            }
            scans += 1;
        }
    }
    assert_eq!((scans, reported), (327, 36));
}
