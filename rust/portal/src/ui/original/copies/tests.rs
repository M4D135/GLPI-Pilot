//! SessionHost recorded only private, short-lived CSV and TSV outputs.
//! Exercise the real path checks and write-once publication, without any UI.
use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use std::collections::BTreeMap;
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let dir =
            std::env::temp_dir().join(format!("glpi-relais-copies-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn target(&self, name: &str) -> PathBuf {
        assert!(
            !name.is_empty() && !name.contains(['\\', '/', ':']) && name != "." && name != ".."
        );
        self.0.join(name)
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn owner(role: Role) -> Local<Owner> {
    access(role)?;
    Owner::new("https://fictif.invalid/glpi", role, false, false)
}
#[test]
fn relais_copies_64_two_real_exports_and_failed_confirmations() {
    let capture: Value = serde_json::from_str(include_str!(
        "../../../../../parity/relaiscopies-session.json"
    ))
    .unwrap();
    let dir = Temp::new();
    let sources = capture["files"].as_object().unwrap();
    for (name, body) in sources {
        // Unsupported extensions must be refused without even opening a file.
        if !name.ends_with(".exe") {
            std::fs::write(dir.target(name), body.as_str().unwrap()).unwrap();
        }
    }
    let mut slot = None;
    let mut ids = BTreeMap::<String, String>::new();
    let mut failures = 0;
    let mut exports = 0;
    let calls = capture["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 68);
    for (i, step) in calls.iter().enumerate() {
        let role = match step["role"].as_str().unwrap() {
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            "user" => Role::User,
            _ => panic!(),
        };
        let mut a = step["args"].clone();
        for key in ["id", "token"] {
            if let Some(value) = a[key].as_str().and_then(|k| ids.get(k)) {
                a[key] = json!(value);
            }
        }
        let mut dialogs = 0;
        let command = step["command"].as_str().unwrap();
        let pick = step["pick"].as_str().unwrap();
        let save = step["save"].as_str().unwrap();
        let reply = access(role).and_then(|()| match command {
            "link" => relais_live::State::default()
                .check_public_link(&owner(role)?, a["url"].as_str().unwrap())
                .map(|()| Value::Null),
            "browse" | "web" => relais_live::approved_public_question(&a).map(|_| Value::Null),
            _ => request(
                &mut slot,
                2,
                &format!("relais.files.{command}"),
                &a,
                || owner(role),
                |dialog| {
                    let name = match dialog {
                        Dialog::Open => pick,
                        Dialog::Save(_) => {
                            dialogs += 1;
                            save
                        }
                        _ => panic!("Unexpected OS request at {i}"),
                    };
                    Ok((!name.is_empty()).then(|| Input::File(dir.target(name))))
                },
            ),
        });
        assert_eq!(dialogs, step["dialogs"], "step {i}");
        match reply {
            Ok(mut value) => {
                assert_eq!(step["error"], "", "step {i}");
                for key in ["id", "token"] {
                    if let Some(id) = value[key].as_str() {
                        assert!(team::identifier(id) && !ids.values().any(|old| old == id));
                        let name = step["answer"][key].as_str().unwrap().to_string();
                        assert!(ids.insert(name.clone(), id.into()).is_none());
                        value[key] = json!(name);
                    }
                }
                assert_eq!(value, step["answer"], "step {i}");
            }
            Err(error) => {
                assert_eq!(step["error"], error, "step {i}");
                failures += 1;
            }
        }
        if !save.is_empty() && !sources.contains_key(save) {
            if step["written"] != "" {
                assert_eq!(
                    std::fs::read(dir.target(save)).unwrap(),
                    STANDARD.decode(step["written"].as_str().unwrap()).unwrap()
                );
                exports += 1;
                // Opening a folder is scoped to the saved copy, never to a web path.
                let id = slot.as_ref().unwrap().id.clone();
                request(
                    &mut slot,
                    2,
                    "relais.files.folder",
                    &json!({"id":id,"path":"ignored"}),
                    || owner(role),
                    |dialog| {
                        assert!(matches!(dialog,Dialog::Reveal(p) if p==dir.0.as_path()));
                        Ok(Some(Input::Shown))
                    },
                )
                .unwrap();
            } else {
                assert!(!dir.target(save).exists());
            }
        }
    }
    assert_eq!((failures, exports), (42, 2));
    for (name, body) in sources {
        if !name.ends_with(".exe") {
            assert_eq!(
                std::fs::read_to_string(dir.target(name)).unwrap(),
                body.as_str().unwrap()
            );
        }
    }
}
#[test]
fn clipboard_is_one_shot_revocation_and_cancel_preserve_state() {
    let mut slot = None;
    let desk = || owner(Role::Tech);
    let load = "relais.files.load";
    let args = json!({"source":"clipboard","text":"ignore","path":"ignore"});
    assert_eq!(
        request(&mut slot, 2, load, &args, desk, |_| Ok(None)).unwrap(),
        json!({"cancelled":true})
    );
    let revoked = std::cell::Cell::new(false);
    let outcome = request(
        &mut slot,
        2,
        load,
        &args,
        || {
            owner(if revoked.get() {
                Role::Admin
            } else {
                Role::Tech
            })
        },
        |dialog| {
            assert!(matches!(dialog, Dialog::Paste));
            revoked.set(true);
            Ok(Some(Input::Text(Zeroizing::new("A;B\n1;2".into()))))
        },
    );
    assert!(outcome.is_err() && slot.is_none());
    let file = request(&mut slot, 2, load, &args, desk, |_| {
        Ok(Some(Input::Text(Zeroizing::new("Nom;B\nFictif;2".into()))))
    })
    .unwrap();
    assert_eq!(file["rows"], 1);
    let assist = json!({"id":file["id"],"question":"Masquer"});
    let advice = request(
        &mut slot,
        2,
        "relais.files.assist",
        &assist,
        desk,
        |_| panic!(),
    )
    .unwrap();
    assert_eq!(advice["columns"], json!([0]));
    assert_eq!(advice["scrub"], true);
    assert_eq!(
        request(
            &mut slot,
            3,
            "relais.files.assist",
            &assist,
            desk,
            |_| panic!()
        ),
        Err(STALE)
    );
    assert!(slot.is_none());
}
