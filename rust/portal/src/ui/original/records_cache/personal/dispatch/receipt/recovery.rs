//! C# 6.4 and native tests in independent, encrypted disposable stores.
//! No WebView and no call to a transport in these tests.
use super::*;
use std::cell::{Cell, RefCell};

const BASE: &str = "https://confirmation.invalid/glpi/";
fn probe() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../../parity/receiptrecovery-session.json"
    ))
    .unwrap()
}

struct Isolated(std::path::PathBuf);
impl Isolated {
    fn seed(data: &Value, rows: &Value) -> Self {
        let path = std::env::temp_dir().join(format!("glpi-receipt-{}", team::guid().unwrap()));
        std::fs::create_dir(&path).unwrap();
        let db = Self(path);
        let store = db.open();
        let mut row = ticket(
            &json!({"key":data["key"],"id":"42","url":data["ticket"]["url"],"title":"Fiche isolée"}),
        );
        row["followupDraft"] = data["draft"].clone();
        row["lastActionReceipt"] = json!("Ancien reçu");
        let mut doc = fresh();
        doc["tickets"] = json!([row]);
        valid(&doc).unwrap();
        let registry = json!({"adapters":[],"receipts":rows});
        store
            .commit_private(
                Role::Tech,
                &store.private_records(Role::Tech, fresh).unwrap(),
                doc,
                None,
                Some(registry),
                || Ok(()),
            )
            .unwrap();
        db
    }
    fn open(&self) -> Store {
        Store::open(&self.0, BASE, Role::Tech).unwrap()
    }
    fn after(&self) -> Personal {
        self.open().private_records(Role::Tech, fresh).unwrap()
    }
}
impl Drop for Isolated {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

struct Fixture {
    file: LocalFileState,
    settings: Value,
    session: Value,
}
impl Fixture {
    fn new(verified: bool) -> Self {
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into()],
                vec![vec!["42".into(), "Observation A".into()]],
            )
            .unwrap(),
            false,
        );
        file.browser = Some(BASE.into());
        let url = format!("{BASE}front/ticket.php");
        Self {
            file,
            settings: json!({"portalUrl":url}),
            session: json!({"provenance":{"sourceKind":"browser","scopeVerified":true,"searchVerified":verified,"requestedUrl":url}}),
        }
    }
    fn work(&self, role: Role) -> Work<'_> {
        Work {
            role,
            revision: 7,
            file: Some(&self.file),
            settings: &self.settings,
            auto_read: false,
            identity: "",
            now: DateTime::parse_from_rfc3339("2026-01-18T12:32:56+01:00").unwrap(),
        }
    }
}
fn compared(mut result: Value) -> Value {
    fn normalize(row: &mut Value) {
        for k in ["requestedAt", "finishedAt", "reviewedAt"] {
            if !row[k].is_null() {
                assert!(instant(&row[k]).is_some());
                row[k] = json!(true);
            }
        }
    }
    if result.is_array() {
        for row in result.as_array_mut().unwrap() {
            normalize(row);
        }
    } else if let Some(list) = result.get_mut("receipts").and_then(Value::as_array_mut) {
        for row in list {
            normalize(row);
        }
    } else if result.is_object() {
        normalize(&mut result);
    }
    result
}

#[test]
fn receipt_recovery_replays_35_calls_roles_stages_and_protected_drafts_after_reopen() {
    let data = probe();
    let mut total = 0;
    let mut refused = 0;
    let mut stopped = 0;
    let key = data["key"].as_str().unwrap();
    let preview = &data["preview"];
    for case in data["cases"].as_array().unwrap() {
        let db = Isolated::seed(&data, &case["before"]);
        let fixture = Fixture::new(case["mode"] != "unverified");
        let mut armed = true;
        for call in case["calls"].as_array().unwrap() {
            total += 1;
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = fixture.work(role);
            let store = db.open();
            let before = store.private_records(Role::Tech, fresh).unwrap();
            let doc = &before.document;
            let mut profiles = before.registry.clone();
            let ctx = Context {
                work: &work,
                doc,
                session: &fixture.session,
                registry: &before.registry,
            };
            let op = call["op"].as_str().unwrap();
            let args = &call["input"];
            let stages = RefCell::new(Vec::new());
            let invoke = || -> Local<Value> {
                match op {
                    "workplace.actions.confirm" => {
                        ctx.consume(args, |id| {
                            if !armed || preview["token"] != id {
                                return None;
                            }
                            armed = false;
                            Some((key.to_owned(), work.now + chrono::TimeDelta::minutes(2), ()))
                        })?;
                        let tx = Transaction {
                            key,
                            response: preview,
                            store: &store,
                            before: &before,
                        };
                        ctx.transact(
                            tx,
                            &|| Ok(()),
                            &|| Ok(()),
                            |id, stage| {
                                let persisted = store.private_records(role, fresh)?;
                                let saved = persisted.registry["receipts"]
                                    .as_array()
                                    .unwrap()
                                    .last()
                                    .unwrap();
                                assert_eq!(
                                    saved["state"],
                                    if stage == "sending" { "pending" } else { stage }
                                );
                                assert_eq!(saved["id"], id);
                                assert_eq!(saved["finishedAt"].is_null(), stage == "sending");
                                if stage != "sending" {
                                    assert!(
                                        instant(&saved["finishedAt"])
                                            >= instant(&saved["requestedAt"])
                                    );
                                }
                                stages
                                    .borrow_mut()
                                    .push(json!({"ticketKey":key,"stage":stage,"receiptId":id}));
                                Ok(())
                            },
                            |_, _| {
                                Outcome::attached(None, |_| {
                                    panic!("missing browser must never submit")
                                })
                            },
                        )
                    }
                    "workplace.actions.get" => adapters::request(
                        &work,
                        op,
                        args,
                        doc,
                        &fixture.session,
                        &Value::Null,
                        &mut profiles,
                    ),
                    "workplace.actions.review" => {
                        let row = receipts::review(&work, args, doc, &mut profiles)?;
                        store.commit_private(
                            role,
                            &before,
                            doc.clone(),
                            None,
                            Some(profiles),
                            || Ok(()),
                        )?;
                        Ok(row)
                    }
                    _ => panic!("unexpected command"),
                }
            };
            let answer = invoke();
            drop(store);
            let after = db.after();
            assert_eq!(call["remaining"], armed, "slot {total}");
            assert_eq!(call["stages"], json!(stages.into_inner()), "events {total}");
            assert_eq!(
                call["rows"],
                compared(after.registry["receipts"].clone()),
                "journal {total}"
            );
            assert_eq!(
                call["legacyReceipt"], after.document["tickets"][0]["lastActionReceipt"],
                "legacy {total}"
            );
            assert_eq!(
                call["draft"], after.document["tickets"][0]["followupDraft"],
                "draft {total}"
            );
            match answer {
                Ok(v) => {
                    if v["state"] == "notSent" {
                        stopped += 1;
                    }
                    assert_eq!(call["error"], "");
                    assert_eq!(call["result"], compared(v), "response {total}");
                }
                Err(error) => {
                    refused += 1;
                    assert_eq!(call["error"], error, "error {total}");
                    assert!(call["result"].is_null());
                    assert!(after == before);
                }
            }
        }
    }
    assert_eq!((total, refused, stopped), (35, 24, 2));
}

#[test]
fn receipt_recovery_replays_draft_matching_and_utf16_limits() {
    let data = probe();
    let matches = data["matches"].as_array().unwrap();
    assert_eq!(matches.len(), 42);
    for case in matches {
        assert_eq!(
            case["matched"],
            matching_draft(
                case["sent"].as_str().unwrap(),
                case["draft"].as_str().unwrap()
            )
        );
    }
    let limits = data["limits"].as_array().unwrap();
    assert_eq!(limits.len(), 4);
    for case in limits {
        let size = case["size"].as_u64().unwrap() as usize;
        let content = format!("{}🙂", "x".repeat(size - 2));
        let clipped = sections::clip([content.as_str()], 39000).0;
        assert_eq!(json!(clipped.encode_utf16().count()), case["length"]);
        assert!(clipped.ends_with(case["tail"].as_str().unwrap()));
    }
}

#[test]
fn receipt_recovery_after_interruption_never_replays_even_when_history_matches() {
    let source = probe();
    let fixture = Fixture::new(true);
    let work = fixture.work(Role::Tech);
    let response = &source["preview"];
    let key = source["key"].as_str().unwrap();
    let ack = json!({"ticketKey":key,"receiptId":response["token"]});
    for (mode, attempts, state) in [
        ("cancelled", 0, ""),
        ("stage", 0, "pending"),
        ("revoked", 1, "pending"),
        ("response-lost", 1, "unknown"),
        ("confirmed", 1, "verified"),
    ] {
        let db = Isolated::seed(&source, &json!([]));
        let store = db.open();
        let before = store.private_records(Role::Tech, fresh).unwrap();
        let ctx = Context {
            work: &work,
            doc: &before.document,
            session: &fixture.session,
            registry: &before.registry,
        };
        let count = Cell::new(0);
        let tx = Transaction {
            key,
            response,
            store: &store,
            before: &before,
        };
        let result = ctx.transact(
            tx,
            &|| (mode != "cancelled").then_some(()).ok_or(PROFILE),
            &|| (mode != "revoked").then_some(()).ok_or(PROFILE),
            |_, phase| {
                (mode != "stage" || phase != "sending")
                    .then_some(())
                    .ok_or(PROFILE)
            },
            |saved, _| {
                let durable = store.private_records(Role::Tech, fresh).unwrap();
                assert!(&durable == saved);
                assert_eq!(durable.registry["receipts"][0]["state"], "pending");
                assert_eq!(
                    durable.document["tickets"][0]["followupDraft"],
                    source["draft"]
                );
                count.set(count.get() + 1);
                if mode == "confirmed" {
                    Outcome::Verified
                } else {
                    Outcome::Unknown
                }
            },
        );
        assert_eq!(
            result.is_ok(),
            matches!(mode, "confirmed" | "response-lost")
        );
        drop(store);
        let resumed = db.after();
        assert_eq!(count.get(), attempts);
        if state.is_empty() {
            assert!(before == resumed);
            continue;
        }
        let registry = &resumed.registry;
        let doc = &resumed.document;
        assert_eq!(registry["receipts"][0]["state"], state);
        assert_eq!(registry["receipts"].as_array().unwrap().len(), 1);
        let draft = &doc["tickets"][0]["followupDraft"];
        if state == "verified" {
            assert_eq!(draft, "");
            assert!(!has_unresolved(registry, key).unwrap());
            continue;
        }
        assert_eq!(*draft, source["draft"]);
        let next = Context {
            doc,
            registry,
            ..ctx
        };
        let proposal = json!({"ticketKey":key,"value":"Encore","adapterKey":"followup"});
        assert!(
            next.preview(
                &proposal,
                &Value::Null,
                || panic!("cleared without review"),
                |_| panic!("observed without review"),
                team::guid().unwrap()
            )
            .is_err()
        );
        let attempt = json!({"ticketKey":key,"token":"other","confirmed":true});
        assert_eq!(
            next.consume(&attempt, |_| Some((
                key.into(),
                work.now + chrono::TimeDelta::minutes(1),
                ()
            ))),
            Err("Un précédent envoi reste à vérifier.")
        );
        let recheck::Check::Read(check) =
            recheck::prepare(&work, &ack, doc, registry, &fixture.session).unwrap()
        else {
            panic!("marker should allow one private read");
        };
        let text = response["after"].as_str().unwrap();
        for (history, hint) in [
            (vec![text], "Référence et texte retrouvés ensemble"),
            (vec![], "Référence absente"),
            (vec![text, text], "Référence repérée"),
            (
                vec!["Autre [Référence GLPI Pilot : aaaaaaaaaaaa]"],
                "Référence repérée",
            ),
        ] {
            let rows = history
                .iter()
                .map(|entry| json!(["Suivi", "Date", "Auteur", entry]))
                .collect::<Vec<_>>();
            let mut body = json!({"ticket":source["ticket"],"sections":[{"kind":"timeline","data":{"rows":rows}}]});
            assert!(
                check.finish(&body).unwrap()["message"]
                    .as_str()
                    .unwrap()
                    .starts_with(hint)
            );
            body["ticket"]["id"] = json!("43");
            assert!(check.finish(&body).is_err());
            assert!(db.after() == resumed);
            assert!(has_unresolved(registry, key).unwrap());
        }
        assert_eq!(count.get(), attempts);
    }
}
