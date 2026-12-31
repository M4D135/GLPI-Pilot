use super::super::tests::compare;
use super::*;

pub(super) fn normalize(node: &mut Value) {
    match node {
        Value::Array(values) => values.iter_mut().for_each(normalize),
        Value::Object(row) => {
            for (field, v) in row {
                if matches!(field.as_str(), "updatedAt" | "createdAt" | "atUtc") {
                    v.as_str().unwrap().parse::<Instant>().unwrap();
                    *v = json!("<time>");
                } else {
                    normalize(v)
                }
            }
        }
        _ => (),
    }
}
fn state(cache: &Cache) -> Value {
    let mut list = vec![];
    for (id, delta) in &cache.pending {
        let item = &delta.item;
        let mut envelope = serde_json::to_value(item).unwrap();
        let mut record = envelope["payload"].take();
        record["revision"] = json!(item.local_revision());
        normalize(&mut record);
        list.push(
            json!({"id":id,"record":record,"revision":item.local_revision(),
            "pending":true,"author":item.author,"deleted":item.deleted}),
        );
    }
    Value::Array(list)
}

pub(super) struct Fixture(pub(super) std::path::PathBuf, pub(super) &'static str);
impl Fixture {
    pub(super) fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-transaction-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir, "https://agenda.example/")
    }
    pub(super) fn open(&self) -> Store {
        Store::open(&self.0, self.1, Role::Tech).unwrap()
    }
    pub(super) fn call(
        &self,
        session: &mut Edits,
        op: &str,
        a: &Value,
        role: Role,
    ) -> Local<Value> {
        slots::access(role)?;
        let store = self.open();
        let (book, mode) = store.agenda_snapshot(role)?;
        if op == "item" {
            return lookup(&book, requested_id(role, a)?);
        }
        let plan = Plan::collect(&book, mode)?;
        let tx = Transaction {
            view: view::Context {
                plan: &plan,
                tours: None,
                settings: &Value::Null,
                catalog: &[],
                due: &[],
                teams: &[],
                personal: "",
                loaded: false,
                revision: 0,
                now: "2030-01-03T11:00:00Z".parse().unwrap(),
                zone: "Europe/Paris",
                simulated: false,
            },
            store: &store,
            cache: &book,
            author: "Technicien",
            role,
        };
        session.perform(&tx, &format!("calendar.{op}"), a, || Ok(()))
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn cases() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../../../parity/agendachanges-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

#[test]
fn private_agenda_640_replays_33_edits_with_file_reopened_after_each_decision() {
    let source = cases();
    let calls = source["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 33);
    let f = Fixture::new();
    let mut session = Edits::default();
    let mut tokens = BTreeMap::<String, String>::new();
    for (i, c) in calls.iter().enumerate() {
        let mut a = c["input"].clone();
        if let Some(token) = a["token"].as_str().and_then(|k| tokens.get(k)) {
            a["token"] = json!(token)
        }
        let role = if c["role"] == "tech" {
            Role::Tech
        } else {
            Role::User
        };
        session.bind("fixture".to_owned());
        let reply = f.call(&mut session, c["op"].as_str().unwrap(), &a, role);
        assert_eq!(c["delta"], 0);
        match reply {
            Ok(mut value) => {
                assert_eq!(c["error"], "", "case {i}");
                if let Some(key) = c["remember"].as_str() {
                    let name = if value["undoToken"].is_null() {
                        "token"
                    } else {
                        "undoToken"
                    };
                    let token = value[name].as_str().unwrap();
                    assert!(team::identifier(token));
                    assert!(!tokens.values().any(|v| v == token));
                    tokens.insert(key.to_owned(), token.into());
                    value[name] = json!(key);
                }
                normalize(&mut value);
                compare(&format!("case {i}"), &value, &c["answer"]);
            }
            Err(e) => assert_eq!(e, c["error"], "case {i}"),
        }
        let store = f.open();
        let (book, _) = store.agenda_snapshot(Role::Tech).unwrap();
        compare(&format!("state {i}"), &state(&book), &c["state"]);
    }
}

#[test]
fn split_and_undo_both_fragments_together_preserve_ordinal_and_exception() {
    let f = Fixture::new();
    let mut session = Edits::default();
    let calls = cases();
    let apply = |s: &mut Edits, op: &str, args: &Value| f.call(s, op, args, Role::Tech).unwrap();
    let first = apply(&mut session, "save", &calls["calls"][22]["input"]);
    let mut series = first["item"]["intervention"].clone();
    let id = series["id"].clone();
    let remove = json!({"id":id,"expectedRevision":1,"scope":"occurrence","originalStartLocal":"2040-01-24T10:00"});
    apply(&mut session, "remove", &remove);
    series["startLocal"] = json!("2040-01-17T13:00");
    series["endLocal"] = json!("2040-01-17T14:00");
    let result = apply(
        &mut session,
        "save",
        &json!({"intervention":series,"expectedRevision":2,
        "scope":"following","originalStartLocal":"2040-01-17T10:00"}),
    );
    assert_eq!(result["items"].as_array().unwrap().len(), 2);
    let next = &result["item"]["intervention"];
    assert_eq!(next["occurrenceOffset"], 2);
    assert_eq!(next["seriesId"], id);
    assert_eq!(
        next["exceptions"][0]["originalStartLocal"],
        "2040-01-24T13:00"
    );
    assert_eq!(next["exceptions"][0]["cancelled"], true);
    apply(&mut session, "undo", &json!({"token":result["undoToken"]}));
    let restored = apply(&mut session, "item", &json!({"id":id}));
    assert_eq!(restored["intervention"]["recurrence"]["count"], 4);
    assert_eq!(
        f.call(&mut session, "item", &json!({"id":next["id"]}), Role::Tech),
        Err(MISSING)
    );
}

#[test]
fn undo_and_shift_lose_authority_at_source_change() {
    let f = Fixture::new();
    let mut session = Edits::default();
    let src = cases();
    let calls = &src["calls"];
    let result = f
        .call(&mut session, "save", &calls[3]["input"], Role::Tech)
        .unwrap();
    let shift = f
        .call(&mut session, "shift", &calls[10]["input"], Role::Tech)
        .unwrap();
    session.bind("another installation".into());
    assert_eq!(
        f.call(
            &mut session,
            "undo",
            &json!({"token":result["undoToken"]}),
            Role::Tech
        ),
        Err(EXPIRED)
    );
    assert_eq!(
        f.call(
            &mut session,
            "shift",
            &json!({"token":shift["token"]}),
            Role::Tech
        ),
        Err(MOVED)
    );
}
