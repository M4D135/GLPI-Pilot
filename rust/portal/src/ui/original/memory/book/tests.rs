//! Replay real reference operations against an encrypted disposable book.
//! No call to a browser, GLPI, other account, model, UI or OS file dialog.
use super::*;
use std::cell::{Cell, RefCell};
use std::path::PathBuf;

struct Fixture(PathBuf);
impl Fixture {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn file(&self) -> PathBuf {
        self.0.join("memoire-relais").join(FILE)
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
#[derive(Default)]
struct Handles {
    ids: Vec<String>,
    tokens: Vec<String>,
    dates: BTreeMap<String, String>,
}
fn normalize(keys: &mut Vec<String>, name: &str, prefix: &str) -> String {
    if name.is_empty() {
        return String::new();
    }
    assert!(team::identifier(name));
    let i = keys.iter().position(|k| k == name).unwrap_or_else(|| {
        keys.push(name.into());
        keys.len() - 1
    });
    format!("{prefix}{}", i + 1)
}
fn original(v: &mut Value, keys: &[String], prefix: char) {
    if let Some(i) = v
        .as_str()
        .and_then(|s| s.strip_prefix(prefix))
        .and_then(|s| s.parse::<usize>().ok())
    {
        *v = json!(keys[i - 1]);
    }
}
impl Handles {
    fn inputs(&self, args: &Value) -> Value {
        let mut a = args.clone();
        if let Some(id) = a.get_mut("id") {
            original(id, &self.ids, 'm')
        }
        if let Some(ids) = a.get_mut("ids").and_then(Value::as_array_mut) {
            for id in ids {
                original(id, &self.ids, 'm')
            }
        }
        if let Some(key) = a.get_mut("token") {
            original(key, &self.tokens, 'p')
        }
        a
    }
    fn stable(&mut self, v: &mut Value, begin: DateTime<Utc>) {
        if let Some(a) = v.as_array_mut() {
            for x in a {
                self.stable(x, begin)
            }
            return;
        }
        let Some(obj) = v.as_object_mut() else { return };
        for x in obj.values_mut() {
            self.stable(x, begin);
        }
        if let Some(d) = v["date"].as_str() {
            let date = DateTime::parse_from_rfc3339(d).unwrap().with_timezone(&Utc);
            assert!(date >= begin && date <= now());
            let id = v["id"].as_str().unwrap();
            if !id.is_empty() {
                assert_eq!(
                    self.dates
                        .entry(id.into())
                        .or_insert_with(|| d.into())
                        .as_str(),
                    d
                );
            }
            v["date"] = json!(true);
        }
        if let Some(s) = v["expiresAt"].as_str() {
            let expires = DateTime::parse_from_rfc3339(s).unwrap().with_timezone(&Utc);
            let secs = if v["action"] == "keep" { 43200 } else { 600 };
            let issued = expires - chrono::TimeDelta::seconds(secs);
            assert!(issued >= begin && issued <= now());
            v["expiresAt"] = json!(secs);
        }
        if let Some(s) = v["id"].as_str() {
            v["id"] = json!(normalize(&mut self.ids, s, "m"))
        }
        if let Some(s) = v["token"].as_str() {
            v["token"] = json!(normalize(&mut self.tokens, s, "p"))
        }
    }
}
fn yes() -> Local<()> {
    Ok(())
}
mod relay;
fn noop(_: &str, _: &str, _: &[&str]) -> Local<String> {
    Ok(String::new())
}

#[test]
fn relaismemorybook_640_all_operations_state_denials_and_preservation() {
    let data: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/relaismemorybook-session.json"
    )))
    .unwrap();
    let calls = data["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 121);
    let root = Fixture::new();
    let mut handles = Handles::default();
    let mut pending = Pending::default();
    let first = now();
    let mut real = 0;
    let mut denied = 0;
    for (i, c) in calls.iter().enumerate() {
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        let owner = c["owner"].as_str();
        let scope = Scope::new(
            role,
            owner,
            data["site"].as_str().unwrap(),
            "Auteur fictif",
            7,
            1,
        )
        .unwrap();
        let dialogs = Cell::new(0);
        let output = RefCell::new(String::new());
        let export = |bytes: &[u8]| -> Local<Option<String>> {
            dialogs.set(dialogs.get() + 1);
            assert!(bytes.starts_with(&[0xef, 0xbb, 0xbf]));
            if i != 15 {
                return Ok(None);
            }
            let raw = std::str::from_utf8(&bytes[3..]).unwrap();
            let text = raw
                .replace(&view::day(&first.to_rfc3339())?, "@jour")
                .replace(&view::day(&now().to_rfc3339())?, "@jour");
            *output.borrow_mut() = text;
            Ok(Some("souvenirs.txt".into()))
        };
        let hooks = Hooks {
            guard: &yes,
            inspect: &noop,
            confirm: &|_| true,
            export: &export,
            legacy: None,
        };
        let op = c["op"].as_str().unwrap();
        let args = handles.inputs(&c["args"]);
        let snapshot = std::fs::read(root.file()).ok();
        let result = match op {
            "@proposal" => pending.offer(&scope, &args, args["installation"].as_str().unwrap()),
            "@reopen" => {
                pending = Pending::default();
                Ok(Value::Null)
            }
            _ => {
                real += 1;
                pending.request(&root.0, &scope, op, &args, &hooks)
            }
        };
        let (mut value, error) = match result {
            Ok(v) => (v, ""),
            Err(e) => {
                denied += 1;
                (Value::Null, e)
            }
        };
        if !error.is_empty()
            || value["known"] == true
            || value["saved"] == false
            || matches!(
                op,
                "relais.memory.list" | "relais.memory.export" | "@proposal" | "@reopen"
            )
            || op.ends_with(".preview")
        {
            assert_eq!(snapshot, std::fs::read(root.file()).ok(), "state at {i}");
        }
        handles.stable(&mut value, first);
        assert_eq!(error, c["error"].as_str().unwrap(), "error at {i} {op}");
        assert_eq!(value, c["answer"], "result at {i} {op}");
        assert_eq!(json!(dialogs.get()), c["dialogs"], "dialog at {i}");
        assert_eq!(json!(output.into_inner()), c["text"], "export at {i}");
    }
    assert_eq!(
        (real, denied, handles.ids.len(), handles.tokens.len()),
        (115, 39, 26, 15)
    );
}
#[test]
fn relaismemorybook_bound_to_host_never_records_a_refused_or_unconfirmed_note() {
    let root = Fixture::new();
    let site = "https://site.invalid/glpi";
    assert!(matches!(
        Scope::new(Role::User, None, site, "", 3, 1),
        Err(OWNER)
    ));
    let tech = Scope::new(Role::Tech, None, site, "Auteur fictif", 3, 1).unwrap();
    let mut state = Pending::default();
    let hooks = Hooks {
        guard: &yes,
        inspect: &noop,
        confirm: &|_| true,
        export: &|_| Ok(None),
        legacy: None,
    };
    let save = "relais.memory.save";
    let note = json!({"kind":"consigne","text":"Le dossier synthétique reste dans le bureau bleu","confirmed":true});
    let refused = Hooks {
        confirm: &|_| false,
        ..hooks
    };
    assert_eq!(
        state.request(&root.0, &tech, save, &note, &refused),
        Err("Choix annulé.")
    );
    assert!(!root.file().exists());
    let copied = Hooks {
        inspect: &|_, _, _| Err(COPIED),
        ..hooks
    };
    assert_eq!(
        state.request(&root.0, &tech, save, &note, &copied),
        Err(COPIED)
    );
    assert!(!root.file().exists());
    let original = state.request(&root.0, &tech, save, &note, &hooks).unwrap();
    let before = std::fs::read(root.file()).unwrap();
    assert!(!before.windows(11).any(|chunk| chunk == b"Le dossier "));
    let lock = Cell::new(false);
    let revoke = Hooks {
        confirm: &|_| {
            lock.set(true);
            true
        },
        guard: &|| if lock.get() { Err(STALE) } else { Ok(()) },
        ..hooks
    };
    let change = json!({"id":original["item"]["id"],"text":"Vérifier la porte.","confirmed":true});
    assert_eq!(
        state.request(&root.0, &tech, "relais.memory.correct", &change, &revoke),
        Err(STALE)
    );
    assert_eq!(std::fs::read(root.file()).unwrap(), before);
    let preview = state
        .request(
            &root.0,
            &tech,
            "relais.memory.clear.preview",
            &json!({}),
            &hooks,
        )
        .unwrap();
    let token = preview["token"].as_str().unwrap();
    let forget = json!({"confirmed":true,"token":token});
    state.plans.get_mut(token).unwrap().at -= Duration::from_secs(601);
    assert_eq!(
        state.request(&root.0, &tech, "relais.memory.forget", &forget, &hooks),
        Err(PREVIEW_EXPIRED)
    );
    assert_eq!(std::fs::read(root.file()).unwrap(), before);
    let mut damaged = before;
    damaged[0] ^= 1;
    std::fs::write(root.file(), &damaged).unwrap();
    let view = state
        .request(&root.0, &tech, "relais.memory.list", &json!({}), &hooks)
        .unwrap();
    assert_eq!(view, unavailable(DAMAGED, true));
    assert_eq!(
        state.request(&root.0, &tech, save, &note, &hooks),
        Err(DAMAGED)
    );
    assert_eq!(std::fs::read(root.file()).unwrap(), damaged);
}
#[test]
fn relaismemorybook_copy_rules_quota_and_utf16_are_checked_before_persistence() {
    assert!(copies("le poste bleu", "LE POSTE BLEU"));
    assert!(!copies("le poste bleu", "Le poste bleu reste libre"));
    assert!(copies(
        "vérifier le poste bleu dans la salle principale",
        "Réponse : vérifier le poste bleu dans la salle principale avant de sortir"
    ));
    let mut x = Item {
        site: DESK.into(),
        kind: "vocabulaire".into(),
        term: "a𐀀".repeat(27),
        meaning: "appel".into(),
        ..Default::default()
    };
    assert!(x.check().is_err());
    x.term = "a𐀀".repeat(26);
    x.check().unwrap();
    let root = Fixture::new();
    let mut book = Book::open(&root.file()).unwrap();
    let tech = Scope::new(Role::Tech, None, "https://test.invalid", "", 1, 1).unwrap();
    let mut queue = Pending::default();
    let hooks = Hooks {
        guard: &yes,
        inspect: &noop,
        confirm: &|_| true,
        export: &|_| Ok(None),
        legacy: None,
    };
    for i in 0..500 {
        book.items.push(Item {
            kind: "consigne".into(),
            site: DESK.into(),
            text: format!("Phrase {i}"),
            date: now().to_rfc3339(),
            id: team::guid().unwrap(),
            active: true,
            ..Default::default()
        });
    }
    let view = book.preview(&mut queue, &tech, &json!({}), true).unwrap();
    assert_eq!(view["total"], 500);
    assert_eq!(view["items"].as_array().unwrap().len(), 30);
    let extra = json!({"kind":"consigne","text":"Une autre phrase."});
    assert_eq!(book.record(&tech, "save", &extra, None, &hooks), Err(FULL));
}
