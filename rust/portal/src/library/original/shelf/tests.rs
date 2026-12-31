//! The same isolated subscription as LibraryShelf.cs: ceiling Tech, optional
//! preference User or Admin, no real GLPI origin or external navigation.
use super::*;
use glpi_pilot::permissions::Profile;
use std::path::PathBuf;
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let path = std::env::temp_dir().join(format!("glpi-shelf-{}", team::guid().unwrap()));
        std::fs::create_dir(&path).unwrap();
        Self(path)
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn reference() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/libraryshelf-session.json"
    )))
    .unwrap()
}
fn seed(db: &Library, rows: &[Value]) {
    let mut batch = vec![];
    for v in rows {
        let d = Doc::parse(&v.to_string(), &db.state.site).unwrap();
        let k = format!("import/{}", d.seed.ticket.id);
        batch.push((k.clone(), encoded(&k, &d).unwrap()));
    }
    db.commit(&batch, None, || Role::Tech).unwrap();
}
fn dispute(db: &Library, v: &Value) {
    let incoming = Doc::parse(&v["incoming"].to_string(), &db.state.site).unwrap();
    let id = &incoming.seed.ticket.id;
    let current = db.local_copy(id).unwrap().unwrap();
    let crate::document::Merge(_, reason, conflict) =
        crate::document::merge(Some(current), &incoming).unwrap();
    assert!(conflict);
    assert_eq!(v["reason"], reason);
    let alternative = format!("alternative/{id}/{}", incoming.content_hash);
    let key = format!("receipt/{alternative}");
    let info = Receipt::new(&alternative, reason);
    let batch = [
        (
            alternative.clone(),
            encoded(&alternative, &incoming).unwrap(),
        ),
        (key.clone(), encoded(&key, &info).unwrap()),
    ];
    db.commit(&batch, None, || Role::Tech).unwrap();
}
fn compare(actual: &Value, expected: &Value, i: usize) {
    let mut actual = actual.clone();
    if let Some(rows) = actual.get_mut("rows").and_then(Value::as_array_mut) {
        for (j, row) in rows.iter_mut().enumerate() {
            let score = row["score"].as_f64().unwrap();
            let wanted = &expected["rows"][j]["score"];
            let delta = (score - wanted.as_f64().unwrap()).abs();
            assert!(delta < 1e-12, "{i} row {j} BM25 {score} ≠ {wanted}");
            row["score"] = wanted.clone();
        }
    }
    assert_eq!(&actual, expected, "libraryshelf call {i}");
}
#[test]
fn libraryshelf_640_encrypted_roundtrip_and_published_projection() {
    let root = Temp::new();
    let sample = reference();
    let site = sample["site"].as_str().unwrap();
    let documents = sample["documents"].as_array().unwrap();
    let conflicts = sample["conflicts"].as_array().unwrap();
    let calls = sample["calls"].as_array().unwrap();
    let mut db = Library::open(&root.0, site, Role::Tech).unwrap();
    let (mut docs, mut disputes, mut refused, mut navigations, mut changes) =
        (0usize, 0usize, 0usize, 0usize, 0usize);
    let mut observed = None;
    for (i, c) in calls.iter().enumerate() {
        let n = c["count"].as_u64().unwrap() as usize;
        let m = c["conflictCount"].as_u64().unwrap() as usize;
        if docs != n || disputes != m {
            if n > docs {
                seed(&db, &documents[docs..n])
            }
            for item in &conflicts[disputes..m] {
                dispute(&db, item)
            }
            drop(db);
            db = Library::existing_local(&root.0, site, Role::Tech)
                .unwrap()
                .unwrap();
            docs = n;
            disputes = m;
        }
        let role =
            Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), c["role"].as_str())
                .active();
        let op = format!("library.{}", c["command"].as_str().unwrap());
        let mut result = db.original_read(&op, &c["args"], role, &|| Ok(()));
        if op == "library.open"
            && let Ok(request) = &result
        {
            // Same explicit refusal as the reference SessionHost. No ShellExecute.
            assert_eq!(request, &json!({"number":42}));
            navigations += 1;
            result = Err("No external navigation in the session fixture.");
        }
        match result {
            Err(e) => {
                assert_eq!(c["error"], e, "call {i} {op}");
                assert!(c["answer"].is_null());
                refused += 1;
            }
            Ok(mut value) => {
                assert_eq!(c["error"], "", "call {i} {op}");
                if op == "library.get" {
                    value = json!({"stats":value["stats"],"sources":value["sources"],"team":value["team"],"administration":value["administration"]})
                }
                if op == "library.conflicts" {
                    for row in value.as_array_mut().unwrap() {
                        let id = row["id"].as_str().unwrap().to_owned();
                        let at = row["recordedAt"].as_str().unwrap().to_owned();
                        assert!(DateTime::parse_from_rfc3339(&at).is_ok() && !id.is_empty());
                        let stamp = (id, at);
                        assert_eq!(observed.get_or_insert(stamp.clone()), &stamp);
                        row["id"] = json!("conflict-1");
                        row["recordedAt"] = json!("2026-01-16T14:00:00+00:00");
                    }
                }
                if op == "library.loadRecords" {
                    // The original-window test separately installs and checks these rows.
                    changes += 1;
                }
                compare(&value, &c["answer"], i);
            }
        }
        if op != "library.loadRecords" || c["error"] != "" {
            assert_eq!(c["events"], json!([]), "call {i} {op}");
            assert_eq!(c["delta"], 0);
        }
    }
    assert_eq!((calls.len(), refused, navigations, changes), (74, 31, 1, 3));
    assert_eq!(db.local_ids().unwrap().len(), docs);
    assert_eq!(db.keys("alternative/").unwrap().len(), disputes);
    assert!(db.keys("pending/").unwrap().is_empty());
}
#[test]
fn libraryshelf_isolation_utf16_profile_and_cancel_between_fragments() {
    let root = Temp::new();
    let sample = reference();
    let site = sample["site"].as_str().unwrap();
    assert!(Library::open(&root.0, site, Role::User).is_err());
    let db = Library::open(&root.0, site, Role::Tech).unwrap();
    seed(&db, sample["documents"].as_array().unwrap());
    assert_eq!(
        db.original_read("library.get", &json!({}), Role::Admin, &|| Ok(()))
            .unwrap()["administration"],
        true
    );
    let other = "https://other.invalid/support";
    let key = format!("{}:ticket:42", &hash(other)[..24]);
    let read = |op: &str, a: Value| db.original_read(op, &a, Role::Tech, &|| Ok(()));
    assert_eq!(read("library.ticket", json!({"key":key})), Err(MISSING));
    assert_eq!(
        read("library.conflicts", json!({"key":key})).unwrap(),
        json!([])
    );
    assert!(
        read(
            "library.reference",
            json!({"id":"42","url":format!("{other}/front/ticket.form.php?id=42")})
        )
        .is_err()
    );
    assert_eq!(
        read("library.search", json!({"text":"📎".repeat(1001)})),
        Err("Champ texte invalide : text")
    );
    assert_eq!(
        read("library.search", json!({"text":"📎".repeat(1000)})).unwrap()["total"],
        0
    );
    let checks = std::cell::Cell::new(0usize);
    let result = db.original_read(
        "library.search",
        &json!({"text":"rouleau"}),
        Role::Tech,
        &|| {
            checks.set(checks.get() + 1);
            if checks.get() > 4 {
                Err("revoked")
            } else {
                Ok(())
            }
        },
    );
    assert_eq!(result, Err("revoked"));
    assert_eq!(
        read("library.search", json!({"resolvedOnly":true})).unwrap()["total"],
        1
    );
    dispute(&db, &sample["conflicts"][0]);
    assert_eq!(
        read(
            "library.resolution",
            json!({"key":sample["documents"][0]["key"]})
        )
        .unwrap()["candidatesFound"],
        0
    );
    assert_eq!(
        read("library.search", json!({"resolvedOnly":true})).unwrap()["total"],
        0
    );
    assert!(db.keys("pending/").unwrap().is_empty());
}

#[test]
fn libraryshelf_preindex_keeps_private_results_ranking_and_citations() {
    let root = Temp::new();
    let sample = reference();
    let site = sample["site"].as_str().unwrap();
    let db = Library::open(&root.0, site, Role::Tech).unwrap();
    let rows = sample["documents"].as_array().unwrap();
    let (one, rest) = rows.split_first().unwrap();
    seed(&db, rest);
    let d = Doc::parse(&one.to_string(), site).unwrap();
    let key = format!("capture-body/{}", d.seed.ticket.id);
    db.commit(&[(key.clone(), encoded(&key, &d).unwrap())], None, || {
        Role::Tech
    })
    .unwrap();
    let search = || {
        sample["calls"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|s| s["command"] == "search" || s["command"] == "resolution")
            .map(|s| {
                db.original_read(
                    &format!("library.{}", s["command"].as_str().unwrap()),
                    &s["args"],
                    Role::Tech,
                    &|| Ok(()),
                )
            })
            .collect::<Vec<_>>()
    };
    let unindexed = search();
    let step = |op| db.history_command(op, Role::Tech, &|| Ok(())).unwrap();
    assert_eq!(step("library.history.resume")["indexed"], 0);
    assert_eq!(step("advance")["indexed"], rows.len());
    let mut ids = db.local_ids().unwrap();
    let (docs, tokens) = db
        .exclude_misses(&mut ids, Role::Tech, &["zzzzzxxxnonexistent"], "", &|| {
            Ok(())
        })
        .unwrap();
    assert!(docs > 0 && tokens > 0 && ids.len() < rows.len());
    assert_eq!(search(), unindexed);
    let epoch = crate::library::history::IMPORT_EPOCH;
    db.commit(
        &[(
            epoch.into(),
            encoded(epoch, &team::guid().unwrap()).unwrap(),
        )],
        None,
        || Role::Tech,
    )
    .unwrap();
    assert_eq!(step("library.history.get")["indexed"], 0);
    assert_eq!(search(), unindexed);
}
