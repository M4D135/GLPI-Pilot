use super::*;
const SITE: &str = "https://equipe.invalid/desk/";

struct Fixture(PathBuf);
impl Fixture {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-team-{}", team::guid().unwrap()));
        fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn open(&self) -> Store {
        Store::open(&self.0, SITE, Role::Tech).unwrap()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn normalize(item: &mut Value, ids: &mut Vec<String>) {
    let id = item["id"].as_str().unwrap().to_owned();
    assert!(team::identifier(&id));
    if !ids.contains(&id) {
        ids.push(id.clone())
    }
    item["id"] = json!(ids.iter().position(|v| v == &id).unwrap());
    let fields = item.as_object_mut().unwrap();
    let mut stamp = |key: &str| {
        let v = fields.remove(key).unwrap();
        chrono::DateTime::parse_from_rfc3339(v.as_str().unwrap()).unwrap()
    };
    assert!(stamp("updatedAt") >= stamp("createdAt"));
}

#[test]
fn teamdesk_reopens_and_compares_every_result_and_refusal() {
    let calls: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/teamdesk-session.json"
    )))
    .unwrap();
    let temp = Fixture::new();
    let mut ids = Vec::<String>::new();
    assert_eq!(calls.as_array().unwrap().len(), 38);
    for (n, test) in calls.as_array().unwrap().iter().enumerate() {
        let mut a = test["input"].clone();
        for path in ["/id", "/item/id"] {
            if let Some(v) = a.pointer_mut(path)
                && let Some(i) = v.as_u64()
            {
                *v = json!(ids[i as usize]);
            }
        }
        let role = Role::parse(test["role"].as_str().unwrap()).unwrap();
        let db = temp.open();
        let path = db.root.join(PRIVATE);
        let before = fs::read(&path).ok();
        let op = test["op"].as_str().unwrap();
        match db.contribution(role, "Atelier", op, &a, |_| Ok(false), || Ok(())) {
            Ok(mut actual) => {
                assert_eq!(test["error"], "", "{n}");
                if let Some(rows) = actual.get_mut("items").and_then(Value::as_array_mut) {
                    for item in rows {
                        normalize(item, &mut ids)
                    }
                } else {
                    normalize(&mut actual, &mut ids)
                }
                assert_eq!(actual, test["result"], "{n} {op}");
            }
            Err(e) => {
                assert_eq!(e, test["error"], "{n} {op}");
                assert_eq!(before, fs::read(&path).ok());
            }
        }
        if let Ok(bytes) = fs::read(&path) {
            assert!(!bytes.windows(7).any(|s| s == b"Atelier"));
        }
    }
    assert_eq!(ids.len(), 4);
    let export = String::from_utf8(temp.open().contribution_export(Role::Tech).unwrap()).unwrap();
    assert_eq!(export.lines().count(), 4);
    assert!(!export.contains(&ids[0]));
    assert!(export.contains(&ids[3]));
}
#[test]
fn teamdesk_restrictions_and_private_text_never_enters_registry() {
    let temp = Fixture::new();
    let mut db = temp.open();
    let value = json!({"item":{"title":"Privé","ticketKey":"verified:42"}});
    let changed = std::cell::Cell::new(false);
    let guard = || {
        if changed.replace(true) {
            Err(DENIED)
        } else {
            Ok(())
        }
    };
    let op = "workspace.save";
    assert!(
        db.contribution(Role::Tech, "Atelier", op, &value, |_| Ok(true), guard)
            .is_err()
    );
    assert!(!db.root.join(PRIVATE).exists());
    let ok = |s: &str| Ok(s == "verified:42");
    let saved = db
        .contribution(Role::Tech, "Atelier", op, &value, ok, || Ok(()))
        .unwrap();
    let other = Store::open(&temp.0, "https://autre.invalid/", Role::Tech).unwrap();
    assert!(
        other
            .contributions(Role::Tech)
            .unwrap()
            .get(saved["id"].as_str().unwrap())
            .is_err()
    );
    assert!(db.contribution_export(Role::User).is_err());
    db.data.cache.identity = "a".repeat(32);
    db.data.folder = temp.0.join("non-contacte");
    assert_eq!(db.contributions(Role::Tech).unwrap().pending_count(), 0);
    let team = db
        .contribution(
            Role::Tech,
            "Atelier",
            op,
            &json!({"item":{"title":"Public"}}),
            ok,
            || Ok(()),
        )
        .unwrap();
    drop(db);
    let db = temp.open();
    let list = db.contributions(Role::Tech).unwrap();
    assert_eq!(list.pending_count(), 1);
    assert!(list.get(saved["id"].as_str().unwrap()).is_err());
    assert_eq!(
        list.get(team["id"].as_str().unwrap()).unwrap().title,
        "Public"
    );
    assert_eq!(json!(list.get(team["id"].as_str().unwrap()).unwrap()), team);
    assert!(!temp.0.join("non-contacte").exists());
    assert!(
        db.contribution(
            Role::Tech,
            "Atelier",
            "workspace.remove",
            &json!({"id":team["id"],"expectedRevision":1}),
            ok,
            || Ok(())
        )
        .is_err()
    );
}

#[test]
fn teamdesk_search_matches_punctuation_and_accents() {
    let temp = Fixture::new();
    let db = temp.open();
    db.contribution(
        Role::Tech,
        "Atelier",
        "workspace.save",
        &json!({"item":{"title":"Chaine XR45","body":"préparation d’écran"}}),
        |_| Ok(false),
        || Ok(()),
    )
    .unwrap();
    let hits = db
        .contribution(
            Role::Tech,
            "Atelier",
            "workspace.list",
            &json!({"text":"chaîne-XR45 écran"}),
            |_| Ok(false),
            || Ok(()),
        )
        .unwrap();
    assert_eq!(hits["total"], 1);
}
