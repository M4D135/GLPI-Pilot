//! Same command transitions as QueryEdits.cs, over two disposable encrypted
//! profile stores. No host files, browser, model, UI automation or remote URL.
use super::*;
use demo::requetes::{changes, revision};
use std::collections::BTreeSet;
use std::path::PathBuf;

struct Private(PathBuf);
impl Private {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-queries-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        let base = Self(dir);
        for role in [Role::Tech, Role::Admin] {
            // The 6.4 fixture starts with an empty library, not the 80 templates.
            base.store(role)
                .change("queries-v1", |old: Option<Vec<Value>>| {
                    assert!(old.is_none());
                    Ok(((), Some(Vec::new())))
                })
                .unwrap();
        }
        base
    }
    fn store(&self, role: Role) -> history::Store<fn() -> bool> {
        history::Store::new(&self.0, role, (|| true) as fn() -> bool).unwrap()
    }
    fn read(&self, role: Role) -> Vec<Value> {
        self.store(role)
            .change("queries-v1", |old: Option<Vec<Value>>| {
                Ok((old.unwrap(), None))
            })
            .unwrap()
    }
    fn protected(&self) -> [Vec<u8>; 2] {
        ["technician", "admin"].map(|role| {
            std::fs::read(
                self.0
                    .join("history-grid")
                    .join(role)
                    .join("queries-v1.bin"),
            )
            .unwrap()
        })
    }
}
impl Drop for Private {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn oracle() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/queryedits-session.json"
    )))
    .unwrap()
}
// SavedQuery.Percentile is a double even when System.Text.Json emits 90.
fn canonical(v: &mut Value) {
    match v {
        Value::Array(a) => a.iter_mut().for_each(canonical),
        Value::Object(o) => {
            if let Some(n) = o.get_mut("percentile") {
                *n = json!(n.as_f64().unwrap());
            }
            o.values_mut().for_each(canonical);
        }
        _ => {}
    }
}
fn check(mut value: Value, want: &Value, n: usize) {
    let mut expected = want.clone();
    canonical(&mut value);
    canonical(&mut expected);
    assert_eq!(value, expected, "step {n}");
}
#[derive(Default)]
struct Handles {
    runs: Vec<Value>,
    previews: Vec<Value>,
    seen: BTreeSet<String>,
}
impl Handles {
    fn input(&self, v: &Value) -> Value {
        let mut a = v.clone();
        for (k, map) in [("runId", &self.runs), ("previewId", &self.previews)] {
            if let Some(i) = a[k].as_u64() {
                a[k] = map[i as usize].clone();
            }
        }
        a
    }
    fn output(&mut self, op: &str, mut v: Value) -> Value {
        if op == "queries.list" {
            return json!({"queries":v["queries"],"maximum":v["maximum"]});
        }
        for (key, map) in [("runId", &mut self.runs), ("previewId", &mut self.previews)] {
            if let Some(id) = v.get_mut(key) {
                let raw = id.as_str().unwrap();
                assert!(team::identifier(raw) && self.seen.insert(raw.to_owned()));
                map.push(id.clone());
                *id = json!(map.len() - 1);
            }
        }
        if op == "queries.preview" {
            return json!({"runId":v["runId"],"revision":v["revision"],"definition":v["definition"],"rows":v["rows"]});
        }
        v
    }
}
#[test]
fn queryedits_640_encrypted_roundtrip_formulas_packs_renames_and_role_boundaries() {
    let data = oracle();
    let cases = data["calls"].as_array().unwrap();
    let root = Private::new();
    let table = List::from_snapshot(
        serde_json::from_value(data["headers"].clone()).unwrap(),
        serde_json::from_value(data["rows"].clone()).unwrap(),
    )
    .unwrap();
    let mapping =
        Mapping::restored(&json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}))
            .unwrap();
    let session = json!({"historical":true,"date":data["extractedAt"],"complete":data["complete"]});
    let mut state = Queries::original();
    let mut handles = Handles::default();
    let mut rev = data["initial"].as_u64().unwrap();
    let mut denied = 0;
    let mut visited = BTreeSet::new();
    for (n, c) in cases.iter().enumerate() {
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        let op = c["op"].as_str().unwrap();
        let args = handles.input(&c["input"]);
        let previous = root.protected();
        let next = revision(op, rev).unwrap();
        let result = demo::tableaux::check_access(role, op).and_then(|_| {
            state.bind_profile(role, 14);
            persisted(&root.store(role), &mut state, next != rev, |s| match op {
                "queries.import.preview" => {
                    let bytes = serde_json::to_vec(&c["file"]).unwrap();
                    s.preview_pack(&args, Some(&bytes))
                }
                "queries.import.commit" => s.commit_pack(&args),
                _ => s.with_source(Some(&table), &mapping, &session, op, &args, rev),
            })
        });
        let mut notifications = vec![];
        let (output, reason) = match result {
            Ok((answer, changed)) => {
                if changed {
                    rev = next;
                }
                notifications.extend(
                    changes(op)
                        .iter()
                        .copied()
                        .filter(|v| changed || *v != "session.changed"),
                );
                (handles.output(op, answer), String::new())
            }
            Err(e) => {
                denied += 1;
                let reason = state.message(e).unwrap_or_else(|| e.to_owned());
                assert!(state.message(e).is_none());
                (Value::Null, reason)
            }
        };
        assert_eq!(reason, c["error"].as_str().unwrap(), "refusal {n}");
        assert_eq!(rev, c["revision"].as_u64().unwrap(), "revision {n}");
        assert_eq!(json!(notifications), c["events"], "events {n}");
        check(output, &c["result"], n);
        if !notifications.contains(&"session.changed") {
            assert_eq!(previous, root.protected(), "unexpected write {n}");
        }
        let current = c["state"].as_u64().unwrap() as usize;
        visited.insert(current);
        let role = if role == Role::Admin {
            Role::Admin
        } else {
            Role::Tech
        };
        let restored = root.read(role);
        let mut again = Queries::original();
        again.refresh(Some(restored)).unwrap();
        check(json!(again.library()), &data["states"][current], n);
        assert!(
            root.read(if role == Role::Admin {
                Role::Tech
            } else {
                Role::Admin
            })
            .is_empty(),
            "profile isolation {n}"
        );
    }
    assert_eq!(
        (
            cases.len(),
            denied,
            visited.len(),
            handles.runs.len(),
            handles.previews.len()
        ),
        (90, 59, 11, 1, 2)
    );
}

#[test]
fn queryedits_refuses_a_peer_replacement_an_expired_profile_and_a_revoked_save() {
    let root = Private::new();
    let data = oracle();
    let pack = serde_json::to_vec(&data["calls"][74]["file"]).unwrap();
    let tech = Role::Tech;
    let store = root.store(tech);
    let mut state = Queries::original();
    state.bind_profile(tech, 14);
    let preview = |s: &mut Queries| s.preview_pack(&json!({}), Some(&pack));
    let operation = |handle: &Value| json!({"previewId":handle["previewId"]});
    let first = persisted(&store, &mut state, false, preview).unwrap().0;
    state.bind_profile(tech, 15);
    let stale = "L’aperçu d’import est périmé. Prévisualisez à nouveau le pack.";
    assert_eq!(
        persisted(&store, &mut state, true, |s| s
            .commit_pack(&operation(&first))),
        Err(stale)
    );
    let second = persisted(&store, &mut state, false, preview).unwrap().0;
    state.bind_profile(Role::Admin, 15);
    assert_eq!(
        persisted(&root.store(Role::Admin), &mut state, true, |s| s
            .commit_pack(&operation(&second))),
        Err(stale)
    );
    state.bind_profile(tech, 15);
    let active = persisted(&store, &mut state, false, preview).unwrap().0;
    let mut peer = Queries::original();
    let save = |s: &mut Queries, index: usize| {
        s.with_source(
            None,
            &Default::default(),
            &json!({}),
            "queries.save",
            &data["calls"][index]["input"],
            1,
        )
    };
    persisted(&store, &mut peer, true, |s| save(s, 0)).unwrap();
    let prior = root.protected();
    assert_eq!(
        persisted(&store, &mut state, true, |s| s
            .commit_pack(&operation(&active))),
        Err(stale)
    );
    let allowed = std::cell::Cell::new(true);
    let restricted = history::Store::new(&root.0, tech, || allowed.get()).unwrap();
    assert!(
        persisted(&restricted, &mut state, true, |s| {
            let result = save(s, 8)?;
            allowed.set(false);
            Ok(result)
        })
        .is_err()
    );
    assert_eq!(root.protected(), prior);
    persisted(&store, &mut state, false, |_| Ok(())).unwrap();
    check(json!(state.library()), &data["states"][1], 0);
    assert!(root.read(Role::Admin).is_empty());
}

#[test]
fn queryedits_only_native_names_are_accepted_on_real_sources_but_old_entries_can_be_repaired() {
    let data = oracle();
    let table = List::from_snapshot(
        serde_json::from_value(data["headers"].clone()).unwrap(),
        serde_json::from_value(data["rows"].clone()).unwrap(),
    )
    .unwrap();
    let session = json!({"historical":true,"date":data["extractedAt"],"complete":data["complete"]});
    let source = Mapping::default();
    let root = Private::new();
    let store = root.store(Role::Tech);
    let mut state = Queries::original();
    let mut legacy = data["calls"][0]["input"].clone();
    legacy["query"]["groupBy"] = "role:modified".into();
    store
        .change("queries-v1", |_: Option<Vec<Value>>| {
            Ok(((), Some(vec![legacy["query"].clone()])))
        })
        .unwrap();
    state.refresh(Some(root.read(Role::Tech))).unwrap();
    assert_eq!(state.library().len(), 1);
    let prior = root.protected();
    let mut invalid_base = data["calls"][0]["input"].clone();
    invalid_base["query"]["baseProbe"] = "overdue-pending".into();
    for (mut input, field, value, refusal) in [
        (
            invalid_base,
            "BaseProbe",
            "overdue-pending",
            "La base de la requête doit être une cohorte native de lignes, jamais une autre requête.",
        ),
        (
            legacy.clone(),
            "GroupBy",
            "role:modified",
            "Les champs de calcul et regroupement doivent désigner un rôle, une colonne exacte ou un champ calculé.",
        ),
    ] {
        input["revision"] = json!(1);
        for op in ["queries.save", "queries.preview"] {
            let denied = persisted(&store, &mut state, op == "queries.save", |s| {
                s.with_source(Some(&table), &source, &session, op, &input, 1)
            });
            assert_eq!(denied, Err(refusal));
        }
        let mut pack = data["calls"][74]["file"].clone();
        pack["Queries"][0][field] = value.into();
        let bytes = serde_json::to_vec(&pack).unwrap();
        assert_eq!(state.preview_pack(&json!({}), Some(&bytes)), Err(refusal));
        assert_eq!(prior, root.protected());
    }
    legacy["query"]["groupBy"] = "role:updated".into();
    let (_, changed) = persisted(&store, &mut state, true, |s| {
        s.with_source(Some(&table), &source, &session, "queries.save", &legacy, 1)
    })
    .unwrap();
    assert!(changed);
    let saved = root.read(Role::Tech);
    assert_eq!(saved.len(), 1);
    assert_eq!(saved[0]["groupBy"], "role:updated");
    assert_eq!(saved[0]["id"], legacy["query"]["id"]);
}
