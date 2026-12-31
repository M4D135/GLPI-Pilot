use super::tests::source;
use super::*;

struct Temp(std::path::PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn stable(v: &mut Value) {
    match v {
        Value::Array(values) => values.iter_mut().for_each(stable),
        Value::Object(obj) => {
            if let Some(stamp) = obj.get_mut("updatedUtc") {
                let when = chrono::DateTime::parse_from_rfc3339(stamp.as_str().unwrap()).unwrap();
                assert_eq!(when.offset().local_minus_utc(), 0);
                *stamp = json!("<utc>");
            }
            let prefix = "Correction locale explicite du ticket, enregistrée le ";
            if let Some(tail) = obj
                .get("explanation")
                .and_then(Value::as_str)
                .and_then(|v| v.strip_prefix(prefix))
            {
                chrono::NaiveDateTime::parse_from_str(&tail[..16], "%d/%m/%Y %H:%M").unwrap();
                obj.insert(
                    "explanation".into(),
                    json!(format!("{prefix}<local>{}", &tail[16..])),
                );
            }
            obj.values_mut().for_each(stable)
        }
        _ => {}
    }
}
#[test]
fn terrain_decisions_640_65_commands_reopen_the_encrypted_journal_and_preserve_source_cells() {
    replay(
        include_str!("../../../../../../parity/terraindecisions-session.json"),
        false,
    );
}
#[test]
fn terrain_impacts_640_preview_groups_visits_without_writing_the_saved_tour() {
    replay(
        include_str!("../../../../../../parity/terrainimpacts-session.json"),
        true,
    );
}
fn replay(text: &str, with_tour: bool) {
    let root = Temp(std::env::temp_dir().join(format!("glpi-places-{}", team::guid().unwrap())));
    let data: Value = serde_json::from_str(text).unwrap();
    let register = root.0.join("scheduled-tours-v1");
    let mut baseline = Vec::new();
    let cities = &data["cities"];
    let mut book = Book::default();
    let mut mismatches = Vec::new();
    let mut file = None;
    let (mut current, mut rev, mut count, mut errors, mut changes) = (None, 0, 0, 0, 0);
    let calls = data["calls"].as_array().unwrap();
    for (i, c) in calls.iter().enumerate() {
        let index = c["source"].as_u64().unwrap() as usize;
        let src = &data["sources"][index];
        if current != Some(index) {
            current = Some(index);
            rev += 1;
            file = Some(source(src));
            if src["historical"] == true {
                let file = file.as_mut().unwrap();
                file.cached = true;
                file.archive = Some(json!({"sourceLabel":src["url"]}));
            }
        }
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            _ => Role::User,
        };
        let ctx = Context {
            role,
            revision: rev,
            saved: cities,
            effective: cities,
            file: file.as_ref(),
            historical: src["historical"] == true,
        };
        let op = format!("terrain.{}", s(c, "name"));
        let session = json!({"provenance":{"sourceKind":"browser","requestedUrl":src["url"]}});
        let key = overrides::source(&session);
        assert_eq!(rev, c["revision"], "before {i}");
        if with_tour && i == 0 {
            for (name, args) in [
                ("select", json!({"revision":rev,"rows":[0,1,4]})),
                (
                    "create",
                    json!({"revision":rev,"name":"Interventions","date":"2026-03-26","technician":"Test Un"}),
                ),
                ("save", json!({"revision":rev,"draftVersion":1})),
            ] {
                let access = tours::Access {
                    source: &key,
                    root: Some(&root.0),
                    search: None,
                    prefs: None,
                };
                book.tour(
                    &ctx,
                    access,
                    &format!("terrain.tours.{name}"),
                    &args,
                    || Ok(()),
                )
                .unwrap();
            }
            baseline = std::fs::read(&register).unwrap();
        }
        let previous = count;
        let result = book.decision(
            &ctx,
            &op,
            &c["input"],
            &key,
            Some(&root.0),
            (
                || {
                    count += 1;
                    let prefix = if op == "terrain.correction.prepare" {
                        "d"
                    } else {
                        "b"
                    };
                    Ok(format!("{prefix}{count:031}"))
                },
                || Ok(()),
            ),
        );
        // The reference numbers only the tokens actually issued to the UI.
        if op != "terrain.correction.prepare" || result.is_err() {
            count = previous;
        }
        let tag = format!("{i} {op}");
        match result {
            Err(e) => {
                assert_eq!(e, c["error"], "{tag}");
                assert!(c["result"].is_null());
                errors += 1;
            }
            Ok(mut answer) => {
                assert_eq!(c["error"], "", "{tag}");
                stable(&mut answer.value);
                differences(&tag, &answer.value, &c["result"], &mut mismatches);
                if let Some(table) = answer.projected {
                    file.as_mut().unwrap().project_terrain(table);
                    rev += 1;
                    changes += 1;
                }
            }
        }
        if with_tour {
            assert_eq!(
                baseline,
                std::fs::read(&register).unwrap(),
                "{tag} changed register"
            );
        }
        assert_eq!(rev, c["next"], "after {tag}");
        let table = &file.as_ref().unwrap().table;
        let cols = src["headers"].as_array().unwrap().len();
        assert_eq!(json!(&table.headers[..cols]), src["headers"], "{tag}");
        let rows: Vec<_> = table.rows().iter().map(|r| &r[..cols]).collect();
        assert_eq!(json!(rows), src["rows"], "{tag}");
        let mut stored = overrides::Snapshot::open(&root.0).unwrap().load().unwrap();
        stable(&mut stored);
        assert_eq!(stored["overrides"], c["saved"]["overrides"], "{tag}");
        assert_eq!(
            stored["removedCorrections"], c["saved"]["removedCorrections"],
            "{tag}"
        );
    }
    assert_eq!(
        (calls.len(), errors, changes),
        if with_tour { (11, 1, 2) } else { (65, 29, 5) }
    );
    assert!(mismatches.is_empty(), "{}", mismatches.join("\n"));
}

pub(super) fn differences(path: &str, actual: &Value, expected: &Value, errors: &mut Vec<String>) {
    if actual == expected {
        return;
    }
    match (actual, expected) {
        (Value::Object(a), Value::Object(b)) => {
            for (k, v) in b {
                let p = format!("{path}/{k}");
                if let Some(left) = a.get(k) {
                    differences(&p, left, v, errors)
                } else {
                    errors.push(format!("{p} missing"))
                }
            }
            for k in a.keys().filter(|k| !b.contains_key(*k)) {
                errors.push(format!("{path}/{k} unexpected"))
            }
        }
        (Value::Array(a), Value::Array(b)) if a.len() == b.len() => {
            for (i, (left, right)) in a.iter().zip(b).enumerate() {
                differences(&format!("{path}/{i}"), left, right, errors)
            }
        }
        _ => errors.push(format!("{path}: {actual} != {expected}")),
    }
}
