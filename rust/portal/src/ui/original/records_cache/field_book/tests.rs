use super::*;
use std::path::PathBuf;
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        Self(std::env::temp_dir().join(format!("glpi-field-{}", team::guid().unwrap())))
    }
    fn store(&self) -> Store {
        Store::open(&self.0, "https://calendar.invalid/glpi/", Role::Tech).unwrap()
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../parity/fielddesk-session.json"
    ))
    .unwrap()
}
fn witness() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../parity/fieldcatalogue-session.json"
    ))
    .unwrap()
}
fn role(c: &Value) -> Role {
    match s(c, "role") {
        "tech" => Role::Tech,
        "admin" => Role::Admin,
        "user" => Role::User,
        _ => panic!("role"),
    }
}
fn same(path: &str, got: &Value, want: &Value) {
    match (got, want) {
        (Value::Object(a), Value::Object(b)) => {
            assert_eq!(
                a.len(),
                b.len(),
                "{path}: keys {:?} vs {:?}",
                a.keys().collect::<Vec<_>>(),
                b.keys().collect::<Vec<_>>()
            );
            for (key, v) in b {
                same(
                    &format!("{path}/{key}"),
                    a.get(key).unwrap_or_else(|| panic!("{path}/{key}")),
                    v,
                )
            }
        }
        (Value::Array(a), Value::Array(b)) => {
            assert_eq!(a.len(), b.len(), "{path}: length");
            for (i, (g, w)) in a.iter().zip(b).enumerate() {
                same(&format!("{path}/{i}"), g, w)
            }
        }
        _ => assert_eq!(got, want, "{path}"),
    }
}
fn check(n: usize, c: &Value, reply: Local<Value>, stable: impl FnOnce(&mut Value)) {
    let tag = format!("#{} {}", n, s(c, "command"));
    match reply {
        Ok(mut v) => {
            assert_eq!(c["error"], "", "{tag}");
            stable(&mut v);
            same(&tag, &v, &c["result"])
        }
        Err(e) => {
            assert_eq!(e, s(c, "error"), "{tag}");
            assert!(c["result"].is_null())
        }
    }
}
fn public(v: &mut Value, fixture: &Value, i: usize) {
    let idx = list(fixture, "catalogues")
        .iter()
        .position(|row| *row == v["catalogue"]);
    if idx.is_none() {
        same(
            &format!("#{i}/catalogue"),
            &v["catalogue"],
            &fixture["catalogues"][0],
        )
    }
    v["catalogue"] = json!(idx.unwrap());
}
#[test]
fn fieldcatalogue_640_compares_33_calls_and_every_state_after_restart() {
    let f = witness();
    let tmp = Temp::new();
    let src = Source::default();
    let mut book = Book::default();
    assert_eq!(f["id"], catalogue_id());
    assert_eq!(list(&f, "calls").len(), 33);
    for (i, c) in list(&f, "calls").iter().enumerate() {
        let mut a = c["input"].clone();
        if let Some(n) = c["catalogue"].as_u64() {
            a["catalogue"] = f["catalogues"][n as usize].clone()
        }
        let req = Request {
            source: &src,
            author: "Test",
            role: role(c),
            command: s(c, "command"),
            args: &a,
        };
        let got = book.commit(&tmp.store(), &req, "fixture", || Ok(()));
        check(i, c, got, |reply| {
            if reply.get("catalogue").is_some() {
                public(reply, &f, i)
            }
        });
        let mut state = catalogue(&tmp.store().preparations(Role::Tech).unwrap()).unwrap();
        public(&mut state, &f, i);
        same(&format!("#{i}/after"), &state, &c["state"]);
    }
}
fn observed(f: &Value, store: &Store) -> Source {
    let case = json!({"home":f["portal"],"source":"browser","headers":f["headers"],"rows":f["rows"],
        "columns":{"id":"ID","title":"Titre","status":"Statut","assignee":"Attribution","group":"Équipes","location":"Lieu",
        "type":"Type","due":"Échéance","description":"Description","requester":"Demandeur"}});
    let mut file = ticket_trace::source(&case).unwrap();
    file.loaded_at = s(f, "extractedAt").to_owned();
    file.browser = Some(archives::site(&ticket_trace::settings(&case)).unwrap());
    Source::read(
        Some(&file),
        &ticket_trace::settings(&case),
        f["rev"].as_u64().unwrap(),
        store,
        Role::Tech,
        None,
    )
    .unwrap()
}
fn stable(v: &mut Value, keys: &mut BTreeMap<String, String>) {
    match v {
        Value::Array(values) => {
            for row in values {
                stable(row, keys)
            }
        }
        Value::Object(obj) => {
            for (k, value) in obj {
                match k.as_str() {
                    "updatedAt" | "observedAtUtc" if !value.is_null() => {
                        assert!(
                            chrono::DateTime::parse_from_rfc3339(value.as_str().unwrap()).is_ok()
                        );
                        *value = json!("<time>");
                    }
                    "token" => {
                        let raw = value.as_str().unwrap();
                        assert!(team::identifier(raw));
                        let name = format!("draft-{}", keys.len());
                        assert!(keys.insert(name.clone(), raw.into()).is_none());
                        *value = json!(name);
                    }
                    _ => stable(value, keys),
                }
            }
        }
        _ => {}
    }
}
#[test]
fn fielddesk_640_compares_48_commands_metadata_revisions_and_totals() {
    let f = fixture();
    let tmp = Temp::new();
    let src = observed(&f, &tmp.store());
    let mut rows = src.tickets.values().cloned().collect::<Vec<_>>();
    rows.sort_by_key(|t| t["rowIndex"].as_u64());
    let mut original = list(&f, "catalog").to_vec();
    original.sort_by_key(|t| t["rowIndex"].as_u64());
    same("catalog", &Value::Array(rows), &Value::Array(original));
    let mut book = Book::default();
    let mut keys = BTreeMap::<String, String>::new();
    assert_eq!(list(&f, "calls").len(), 48);
    for (i, c) in list(&f, "calls").iter().enumerate() {
        let mut a = c["input"].clone();
        if let Some(raw) = keys.get(s(&a, "token")) {
            a["token"] = json!(raw)
        }
        let req = Request {
            source: &src,
            author: "Test",
            role: role(c),
            command: s(c, "command"),
            args: &a,
        };
        let got = if req.role != Role::User && req.command == "printed" {
            let now =
                chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).fixed_offset();
            let desk = printing::Desk {
                base: &tmp.0,
                site: "test",
                role: req.role,
                epoch: 1,
                source: &Value::Null,
                last_sync: &Value::Null,
                zone: "UTC",
                now,
                catalogue: &Value::Null,
                plans: &[],
            };
            book.prints
                .request(&desk, "field.printed", &a, || panic!(), || Ok(()))
        } else {
            book.commit(&tmp.store(), &req, "fixture", || Ok(()))
        };
        check(i, c, got, |reply| {
            if req.command == "open" {
                let got = reply.as_object_mut().unwrap().remove("catalogue").unwrap();
                same("defaults", &got, &witness()["catalogues"][0])
            }
            if req.command == "versions" {
                let current = &mut reply["current"];
                records::validate_document(&current["payload"]).unwrap();
                current.as_object_mut().unwrap().retain(|k, _| {
                    matches!(
                        k.as_str(),
                        "id" | "kind" | "pending" | "revision" | "conflicts"
                    )
                });
            }
            stable(reply, &mut keys)
        });
    }
}
#[test]
fn failed_write_profile_change_and_unavailable_source_do_not_erase_a_draft() {
    let f = fixture();
    let tmp = Temp::new();
    let mut src = observed(&f, &tmp.store());
    let mut book = Book::default();
    let r = Request {
        source: &src,
        role: Role::Tech,
        author: "Test",
        command: "open",
        args: &f["calls"][18]["input"],
    };
    let opened = book.commit(&tmp.store(), &r, "fixture", || Ok(())).unwrap();
    let mut save = f["calls"][24]["input"].clone();
    save["token"] = opened["token"].clone();
    let r = Request {
        args: &save,
        command: "save",
        ..r
    };
    let calls = std::cell::Cell::new(0);
    let fail = || {
        calls.set(calls.get() + 1);
        if calls.get() >= 3 {
            Err(PROFILE)
        } else {
            Ok(())
        }
    };
    assert_eq!(book.commit(&tmp.store(), &r, "fixture", fail), Err(PROFILE));
    assert_eq!(tmp.store().preparations(Role::Tech).unwrap().number(), 0);
    assert_eq!(book.drafts.len(), 1);
    let out = book.commit(&tmp.store(), &r, "fixture", || Ok(())).unwrap();
    assert_eq!(out["saved"], true);
    assert!(book.drafts.is_empty());
    let path = tmp
        .0
        .join(crate::hash("https://calendar.invalid/glpi/"))
        .join("field-private.v1");
    assert!(
        !String::from_utf8_lossy(&std::fs::read(path).unwrap()).contains("Prendre une rallonge")
    );
    src.historical = true;
    let a = json!({"id":out["id"]});
    let r = Request {
        source: &src,
        role: Role::Tech,
        author: "Test",
        command: "open",
        args: &a,
    };
    let opened = book.commit(&tmp.store(), &r, "fixture", || Ok(())).unwrap();
    assert_eq!(opened["snapshotOnly"], true);
    let a = json!({"token":opened["token"],"plan":opened["document"]["plan"]});
    let r = Request {
        command: "save",
        args: &a,
        ..r
    };
    assert!(book.commit(&tmp.store(), &r, "other", || Ok(())).is_err());
    assert!(book.drafts.is_empty());
}

#[test]
fn fieldvisits_640_replays_57_calls_over_ten_appointment_revisions() {
    let f: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/fieldvisits-session.json"
    ))
    .unwrap();
    let tmp = Temp::new();
    let mut src = observed(&f, &tmp.store());
    let mut book = Book::default();
    let mut keys = BTreeMap::<String, String>::new();
    let mut stage = usize::MAX;
    assert_eq!(list(&f, "calls").len(), 57);
    for (i, c) in list(&f, "calls").iter().enumerate() {
        let next = c["stage"].as_u64().unwrap() as usize;
        if stage != next {
            let sample = &f["stages"][next];
            let events = demo::diary::live::schedule::VisitIndex::from_intervention(
                &sample["entry"],
                sample["deleted"] == true,
                &f["window"],
            )
            .unwrap();
            assert_eq!(events.events.len(), list(sample, "events").len());
            for e in list(sample, "events") {
                same(
                    &format!("stage {next}/event"),
                    &events.events[s(e, "key")],
                    e,
                )
            }
            src.attach(events);
            stage = next;
        }
        let mut a = c["input"].clone();
        if let Some(raw) = keys.get(s(&a, "token")) {
            a["token"] = json!(raw)
        }
        let req = Request {
            source: &src,
            author: "Test",
            role: role(c),
            command: s(c, "command"),
            args: &a,
        };
        let got = book.commit(&tmp.store(), &req, "fixture", || Ok(()));
        check(i, c, got, |reply| {
            if req.command == "open" {
                let got = reply.as_object_mut().unwrap().remove("catalogue").unwrap();
                same("defaults", &got, &witness()["catalogues"][0]);
            }
            stable(reply, &mut keys)
        });
    }
    assert_eq!(stage, 9);
}

#[test]
fn kits_reuse_only_compatible_references_and_tours_keep_one_copy_of_each_ticket() {
    let f = fixture();
    let tmp = Temp::new();
    let mut src = observed(&f, &tmp.store());
    let mut book = Book::default();
    let mut call = |command: &str, a: &Value| {
        book.commit(
            &tmp.store(),
            &Request {
                source: &src,
                author: "technicien",
                role: Role::Tech,
                command,
                args: a,
            },
            "test",
            || Ok(()),
        )
    };
    let opened = call("open", &f["calls"][42]["input"]).unwrap();
    let mut save = f["calls"][43]["input"].clone();
    save["token"] = opened["token"].clone();
    call("save", &save).unwrap();
    let opened = call("open", &f["calls"][18]["input"]).unwrap();
    let args = json!({"token":opened["token"]});
    let suggestion = call("kits", &args).unwrap();
    let first = &suggestion["suggestions"][0]["lines"][0];
    assert_eq!(first["referenceId"], "computer-laptop");
    assert_eq!(first["quantity"], 3);
    assert_eq!(first["preparedQuantity"], 0);
    assert_eq!(first["preparedBy"], "");
    assert!(team::identifier(s(first, "id")));
    let mut catalog = call("catalogue.get", &json!({})).unwrap()["catalogue"].take();
    let entries = catalog["references"].as_array_mut().unwrap();
    entries
        .iter_mut()
        .find(|e| e["id"] == "computer-laptop")
        .unwrap()["archived"] = json!(true);
    call(
        "catalogue.save",
        &json!({"catalogue":catalog,"expectedRevision":0}),
    )
    .unwrap();
    assert_eq!(call("kits", &args).unwrap()["suggestions"], json!([]));
    let key = save["plan"]["owner"]["key"].as_str().unwrap();
    let id = "11111111111111111111111111111111";
    let db = tmp.store().preparations(Role::Tech).unwrap();
    let stops = [
        "22222222222222222222222222222222",
        "33333333333333333333333333333333",
    ];
    src.tours
        .push(json!({"id":id,"name":"Circuit","stops":stops}));
    let args = json!({"tourId":id,"selections":[{"id":"invented"}]});
    for stop in stops {
        assert!(src.for_print(&db, &args).is_err());
        let name = format!("tour:{id}:stop:{stop}");
        src.visits.insert(name.clone(),json!({"key":name,"tourId":id,"state":"planned","kind":"intervention","revision":0,
            "title":"Arrêt","tickets":[{"key":key,"id":"43","title":"Courriel"}],"participantKeys":["LUC BRUN"],"siteId":"","location":"Bureau",
            "startUtc":"2026-03-26T09:00:00+00:00","endUtc":"2026-03-26T10:00:00+00:00"}));
    }
    let (plans, routed) = src.for_print(&db, &args).unwrap();
    assert_eq!(plans.len(), 3);
    assert_eq!(plans[2]["document"]["plan"]["id"], save["plan"]["id"]);
    let routed = routed.unwrap();
    assert_eq!(routed["title"], "Fiches de tournée");
    assert_eq!(list(&routed, "selections").len(), 3);
    assert_eq!(db.number(), 2);
}
