use super::super::update::Index;
use super::*;
use std::path::PathBuf;
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-collection-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn open(&self, ctx: &Context) -> Library {
        Library::open(&self.0, &ctx.installation, Role::Tech).unwrap()
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn ledger() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/captureledger-session.json"
    )))
    .unwrap()
}
fn row(source: &Value, k: &str, id: &str) -> Doc {
    let doc = source[k]
        .as_array()
        .unwrap()
        .iter()
        .find(|v| v["seed"]["ticket"]["id"] == id)
        .unwrap();
    Doc::parse(&doc.to_string(), source["site"].as_str().unwrap()).unwrap()
}
fn index<'a>(ctx: &'a Context, seeds: &'a [Doc], option: &str) -> Index<'a> {
    Index {
        installation: &ctx.installation,
        scope: if option == "other" {
            "scope-b"
        } else {
            "scope-a"
        },
        label: "Équipe locale fictive",
        all_statuses: option != "filtered",
        seeds,
        limitations: &[],
        selection: None,
    }
}
fn save(j: &Journal<'_>, owner: &Lease, source: &Value, id: &str) -> Result<()> {
    let s = row(source, "seeds", id);
    let b = row(source, "reads", id);
    let revision = j.observe(owner, &s)?;
    j.save(owner, &s, &b, revision)
}
fn normalize(v: &mut Value, id: &str, alias: &Value) {
    if let Some(rows) = v.as_array_mut() {
        for x in rows {
            normalize(x, id, alias)
        }
    }
    let interrupted = v["code"] == "interrupted";
    if let Some(row) = v.as_object_mut() {
        for (k, x) in row {
            if k == "runId" && x.as_str() == Some(id) && !id.is_empty() {
                *x = alias.clone()
            } else if matches!(k.as_str(), "updatedAt" | "startedAt") || k == "at" && interrupted {
                chrono::DateTime::parse_from_rfc3339(x.as_str().unwrap()).unwrap();
                *x = json!("<time>");
            } else {
                normalize(x, id, alias)
            }
        }
    }
}
#[test]
fn collectiondesk_handlers_events_rights_and_receipt_match_64() {
    let evidence: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/collectiondesk-session.json"
    )))
    .unwrap();
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    assert_eq!(ctx.installation, evidence["site"].as_str().unwrap());
    let tmp = Temp::new();
    let mut db = tmp.open(&ctx);
    let mut lease = None;
    let mut desk = Desk::default();
    let mut id = String::new();
    let mut stage = "";
    let session = evidence["sessionId"].as_str().unwrap();
    let mut rejected = 0;
    let mut count = 0;
    for c in evidence["calls"].as_array().unwrap() {
        count += 1;
        if stage != c["stage"].as_str().unwrap() {
            stage = c["stage"].as_str().unwrap();
            let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
            match stage {
                "empty" | "foreign" | "file" => (),
                "active" => {
                    let owner = j.begin(&ctx, "all", "", None, false).unwrap();
                    j.freeze(&owner, &Plan::default()).unwrap();
                    id = owner.id().into();
                    desk = Desk::start(&ctx, session, &id).unwrap();
                    let _ = desk.take_progress();
                    lease = Some(owner);
                }
                "stopped" => {
                    assert_eq!(desk.outcome(), Some("stopped"));
                    let owner = lease.take().unwrap();
                    for entry in evidence["entries"].as_array().unwrap() {
                        j.append(&owner, &serde_json::from_value(entry.clone()).unwrap())
                            .unwrap()
                    }
                    j.finish(&owner, "stopped", &[SUSPENDED.into()]).unwrap();
                    drop(owner);
                    desk = Desk::default();
                    drop(db);
                    db = tmp.open(&ctx);
                }
                "unconfirmed" => {
                    let (owner, _) = j.resume(&id, &ctx, "scope-a").unwrap();
                    j.index(&owner, index(&ctx, &[row(&data, "seeds", "1")], ""))
                        .unwrap();
                    save(&j, &owner, &data, "1").unwrap();
                    lease = Some(owner);
                }
                "completed" => {
                    let owner = lease.take().unwrap();
                    j.confirm(&owner, &row(&data, "seeds", "1"), true).unwrap();
                    j.verified(&owner, true, true).unwrap();
                    j.finish(&owner, "completed", &[]).unwrap();
                    let mut report = j.report(&id).unwrap();
                    assert!(j.completion(&owner, &mut report).unwrap());
                }
                "interrupted" => {
                    desk = Desk::preparation(&ctx, session, true);
                    let _ = desk.take_progress();
                }
                _ => panic!("unknown fixture stage"),
            }
        }
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            "user" => Role::User,
            _ => panic!(),
        };
        let mut current = ctx.clone();
        if stage == "foreign" {
            current.fingerprint = "b".repeat(64)
        }
        let j = if role == Role::User {
            None
        } else {
            Some(db.journal(role, &|| Ok(())).unwrap())
        };
        let revision = evidence["rev"].as_u64().unwrap() + u64::from(stage == "file");
        let access = Access {
            role,
            revision,
            available: stage != "file",
            context: Some(&current),
            journal: j.as_ref(),
            scope: Some("scope-a"),
            list: None,
        };
        let mut input = c["input"].clone();
        if input["runId"] == evidence["runId"] {
            input["runId"] = json!(id)
        }
        let op = format!("library.collection.{}", c["command"].as_str().unwrap());
        let reply = desk.request(&access, &op, &input);
        let (mut value, error) = match reply {
            Ok(v) => (v, ""),
            Err(e) => {
                rejected += 1;
                (Value::Null, e)
            }
        };
        let mut progress = json!(desk.take_progress().into_iter().collect::<Vec<_>>());
        normalize(&mut value, &id, &evidence["runId"]);
        normalize(&mut progress, &id, &evidence["runId"]);
        let outcome = json!({"result":value,"error":error,"active":desk.active(),"cancelled":desk.outcome().is_some(),"intent":desk.intent,"progress":progress});
        for key in [
            "result",
            "error",
            "active",
            "cancelled",
            "intent",
            "progress",
        ] {
            assert_eq!(outcome[key], c[key], "#{} {stage} {op} {key}", count)
        }
    }
    assert_eq!((count, rejected), (69, 31));
}
#[test]
fn collectionrecovery_real_lease_and_receipts_after_two_stops() {
    let reference: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/collectionrecovery-session.json"
    )))
    .unwrap();
    let data = ledger();
    let ctx: Context = serde_json::from_value(reference["context"].clone()).unwrap();
    let tmp = Temp::new();
    let mut db = tmp.open(&ctx);
    let mut lease = {
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let owner = j.begin(&ctx, "all", "", None, false).unwrap();
        j.freeze(&owner, &Plan::default()).unwrap();
        Some(owner)
    };
    let run = lease.as_ref().unwrap().id().to_string();
    let mut count = 0;
    for c in reference["calls"].as_array().unwrap() {
        count += 1;
        let action = c["action"].as_str().unwrap();
        let ids = c["ids"].as_str().unwrap();
        let option = c["option"].as_str().unwrap();
        if action == "resume" && lease.is_none() {
            drop(db);
            db = tmp.open(&ctx)
        }
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let seeds: Vec<_> = ids
            .split(',')
            .filter(|s| !s.is_empty())
            .map(|id| {
                if id == "altered" {
                    Doc::parse(&reference["altered"].to_string(), &ctx.installation).unwrap()
                } else {
                    row(&data, "seeds", id)
                }
            })
            .collect();
        let step = (|| -> Result<Value> {
            if action == "resume" {
                let mut next = ctx.clone();
                if option == "other" {
                    next.fingerprint = "b".repeat(64)
                }
                let (o, _) = j.resume(&run, &next, "scope-a")?;
                lease = Some(o);
                return Ok(json!(false));
            }
            let owner = lease.as_ref().unwrap();
            match action {
                "index" => j.index(owner, index(&ctx, &seeds, option))?,
                "save" => save(&j, owner, &data, ids)?,
                "finish" => {
                    j.finish(owner, option, &[])?;
                    drop(lease.take())
                }
                "reconcile" => return Ok(json!(j.reconcile(owner, index(&ctx, &seeds, option))?)),
                "required" => return Ok(json!(j.required(owner)?)),
                "confirm" => j.confirm(owner, &seeds[0], true)?,
                "reuse" => j.reuse_on_resume(owner, &seeds[0])?,
                "verify" => j.verified(owner, true, true)?,
                _ => panic!("unexpected reference operation"),
            }
            Ok(Value::Null)
        })();
        let (actual, error) = match step {
            Ok(v) => (v, ""),
            Err(e) => (Value::Null, e),
        };
        assert_eq!(error, c["error"].as_str().unwrap(), "#{} {action}", count);
        assert_eq!(actual, c["result"], "#{} {action}", count);
        let mut report = j.report(&run).unwrap();
        assert_eq!(report["runId"], run);
        report["runId"] = json!("run");
        let start =
            chrono::DateTime::parse_from_rfc3339(report["startedAt"].as_str().unwrap()).unwrap();
        report["startedAt"] = json!(true);
        if let Some(stop) = report["completedAt"].as_str() {
            assert!(chrono::DateTime::parse_from_rfc3339(stop).unwrap() >= start);
            report["completedAt"] = json!(true)
        }
        assert_eq!(report, c["report"], "#{} {action}", count);
        assert_eq!(
            j.entries(&run, 0, 50, false).unwrap(),
            c["entries"],
            "#{} {action}",
            count
        );
    }
    assert_eq!(count, 25);
}
#[test]
fn collectiondesk_queue_cannot_widen_and_failed_guards_roll_back() {
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    let tmp = Temp::new();
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let owner = j.begin(&ctx, "all", "", None, false).unwrap();
    let id = owner.id().to_owned();
    let mut plan = Plan {
        list_scope: None,
        ids: Some(BTreeSet::from(["1".into()])),
        scope: json!({"enabled":true}),
        inventory: json!({"installation":ctx.installation,"sourceUrl":format!("{}/front/ticket.php",ctx.installation),"selected":1,"contextMatches":true}),
    };
    j.freeze(&owner, &plan).unwrap();
    let s = row(&data, "seeds", "1");
    j.index(&owner, index(&ctx, std::slice::from_ref(&s), ""))
        .unwrap();
    let mut desk = Desk::start(&ctx, &"f".repeat(32), owner.id()).unwrap();
    desk.note(&j, &owner, Notice::Started(false)).unwrap();
    assert_eq!(j.freeze(&owner, &plan), Err(SELECTION));
    let calls = std::cell::Cell::new(0);
    let changed = || {
        calls.set(calls.get() + 1);
        if calls.get() >= 4 {
            Err(DENIED)
        } else {
            Ok(())
        }
    };
    let denied = db.journal(Role::Tech, &changed).unwrap();
    assert_eq!(
        denied.append(&owner, &events::Item::new(Notice::Verification)),
        Err(DENIED)
    );
    j.finish(&owner, "paused", &[]).unwrap();
    drop(owner);
    desk.end("paused");
    let view = Access {
        role: Role::Tech,
        revision: 7,
        available: true,
        context: Some(&ctx),
        journal: Some(&j),
        scope: Some("scope-a"),
        list: None,
    };
    let cmd = "library.collection.resumePreview";
    let a = json!({"runId":id});
    let preview = desk.request(&view, cmd, &a).unwrap();
    assert_eq!(preview["scope"], plan.scope);
    assert_eq!(preview["matches"], true);
    assert_eq!(preview["windowSize"], 25);
    assert_eq!(
        desk.request(
            &Access {
                scope: None,
                ..view
            },
            cmd,
            &a
        ),
        Err(NO_SESSION)
    );
    assert_eq!(
        desk.request(
            &Access {
                scope: Some("scope-b"),
                ..view
            },
            cmd,
            &a
        )
        .unwrap()["matches"],
        false
    );
    assert_eq!(
        desk.request(&view, "library.collection.events", &a)
            .unwrap()["total"],
        1
    );
    assert!(j.resume(&id, &ctx, "scope-b").is_err());
    let (owner, saved) = j.resume(&id, &ctx, "scope-a").unwrap();
    assert_eq!(saved.ids, plan.ids);
    let other = row(&data, "seeds", "3");
    assert_eq!(
        j.reconcile(&owner, index(&ctx, &[s, other], "")),
        Err(SELECTION)
    );
    let before = j.report(&id).unwrap();
    assert_eq!(before["targeted"], 1);
    plan.inventory["sourceUrl"] = json!("https://other.invalid/private");
    assert_eq!(plan.validate(&ctx), Err(SELECTION));
}

#[test]
fn events_offline_reads_stored_pages_without_live_context() {
    let evidence: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/collectiondesk-session.json"
    )))
    .unwrap();
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    let tmp = Temp::new();
    let db = tmp.open(&ctx);
    let id = {
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let owner = j.begin(&ctx, "all", "", None, false).unwrap();
        j.freeze(&owner, &Plan::default()).unwrap();
        for entry in evidence["entries"].as_array().unwrap() {
            j.append(&owner, &serde_json::from_value(entry.clone()).unwrap())
                .unwrap();
        }
        j.finish(&owner, "stopped", &[SUSPENDED.into()]).unwrap();
        let id = owner.id().to_string();
        drop(owner);
        id
    };
    drop(db);
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let access = |role: Role| Access {
        role,
        revision: 1,
        available: false,
        context: None,
        journal: Some(&j),
        scope: None,
        list: None,
    };
    let mut desk = Desk::default();
    let page = desk
        .request(
            &access(Role::Tech),
            "library.collection.events",
            &json!({"runId": id}),
        )
        .unwrap();
    assert_eq!(page["runId"], id);
    assert_eq!(page["total"], 3);
    assert_eq!(page["persisted"], true);
    assert_eq!(
        page["items"]
            .as_array()
            .unwrap()
            .iter()
            .map(|i| i["code"].as_str().unwrap())
            .collect::<Vec<_>>(),
        ["collection-stopped", "read-timeout", "index-start"]
    );
    let latest = desk
        .request(
            &access(Role::Tech),
            "library.collection.events",
            &json!({"offset": 1, "limit": 1}),
        )
        .unwrap();
    assert_eq!(latest["runId"], id);
    assert_eq!(latest["items"][0]["code"], "read-timeout");
    assert_eq!(
        desk.request(
            &access(Role::Tech),
            "library.collection.events",
            &json!({"runId": "f".repeat(32)}),
        ),
        Err(FOREIGN)
    );
    assert_eq!(
        desk.request(
            &access(Role::User),
            "library.collection.events",
            &json!({"runId": id}),
        ),
        Err(DENIED)
    );
}

#[test]
fn saved_summary_fills_get_model_from_newest_finished_run() {
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    let tmp = Temp::new();
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let mut model =
        json!({"state":{"options":{}},"installation":ctx.installation,"available":false});
    j.saved_summary(&mut model).unwrap();
    assert_eq!(model.get("report"), None);
    let owner = j.begin(&ctx, "all", "", None, false).unwrap();
    j.freeze(&owner, &Plan::default()).unwrap();
    j.index(&owner, index(&ctx, &[row(&data, "seeds", "1")], ""))
        .unwrap();
    save(&j, &owner, &data, "1").unwrap();
    j.confirm(&owner, &row(&data, "seeds", "1"), true).unwrap();
    j.verified(&owner, true, true).unwrap();
    j.finish(&owner, "completed", &[]).unwrap();
    let id = owner.id().to_string();
    drop(owner);
    let mut model = json!({"state":{},"installation":ctx.installation,"available":false});
    j.saved_summary(&mut model).unwrap();
    assert_eq!(model["report"]["runId"], id);
    assert_eq!(model["state"]["runId"], id);
    assert_eq!(model["state"]["state"], "completed");
    assert_eq!(model["state"]["held"], false);
    assert_eq!(model["availability"]["observed"], 1);
    assert_eq!(model["readiness"]["isReady"], true);
    assert_eq!(model["available"], false);
}

#[test]
fn saved_plan_restores_frozen_scope_and_recomputes_coverage() {
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    let tmp = Temp::new();
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    assert!(j.saved_plan(&ctx).unwrap().is_none());
    let owner = j.begin(&ctx, "all", "", None, false).unwrap();
    let plan = Plan {
        list_scope: None,
        ids: Some(["1".to_string()].into_iter().collect()),
        scope: json!({"enabled":true,"text":"imprimante"}),
        inventory: json!({"selected":1,"installation":ctx.installation.clone(),"sourceUrl":format!("{}/front/ticket.php", ctx.installation)}),
    };
    j.freeze(&owner, &plan).unwrap();
    j.index(&owner, index(&ctx, &[row(&data, "seeds", "1")], ""))
        .unwrap();
    let saved = j.saved_plan(&ctx).unwrap().expect("frozen plan");
    assert_eq!(saved.run_id, owner.id());
    assert_eq!(saved.scope["enabled"], true);
    assert_eq!(saved.coverage["selected"], 1);
    assert_eq!(saved.coverage["missing"], 1);
    save(&j, &owner, &data, "1").unwrap();
    let saved = j.saved_plan(&ctx).unwrap().expect("frozen plan");
    assert_eq!(saved.coverage["complete"], 0);
    assert_eq!(saved.coverage["unconfirmed"], 1);
    assert_eq!(saved.coverage["missing"], 0);
    j.confirm(&owner, &row(&data, "seeds", "1"), true).unwrap();
    let saved = j.saved_plan(&ctx).unwrap().expect("frozen plan");
    assert_eq!(saved.coverage["complete"], 1);
    assert_eq!(saved.coverage["missing"], 0);
    let foreign = Context {
        fingerprint: "b".repeat(64),
        ..ctx.clone()
    };
    assert!(j.saved_plan(&foreign).unwrap().is_none());
}

#[test]
fn collectionplanner_640_rerates_frozen_dates_and_reader_compatibility() {
    let source: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/collectionplanner-session.json"
    )))
    .unwrap();
    let data = ledger();
    let checks = source["classifications"].as_array().unwrap();
    assert_eq!(checks.len(), 10);
    for case in checks {
        let id = case["id"].as_str().unwrap();
        let mode = case["mode"].as_str().unwrap();
        let run = "b".repeat(32);
        let mut stored = row(&data, "reads", id).capture_provisional(&run).unwrap();
        if mode != "pending" {
            assert!(stored.capture_confirm(&run).unwrap())
        }
        if mode == "conflict" {
            stored = stored.with_disputes(1).unwrap()
        }
        let modified = case["lastModifiedRaw"].as_str().unwrap();
        let reliable = case["lastModifiedReliable"].as_bool().unwrap().then(|| {
            (
                chrono::DateTime::parse_from_rfc3339(case["lastModifiedAt"].as_str().unwrap())
                    .unwrap(),
                if case["lastModifiedPrecision"] == "minutes" {
                    60
                } else {
                    1
                },
            )
        });
        let reader = case["reader"].as_str().unwrap();
        let seed = Doc::from_index(
            &stored.installation,
            reader,
            crate::document::IndexRow {
                id: id.parse().unwrap(),
                headers: &["ID".into()],
                cells: &[id.into()],
                title: "Fiche",
                status: "Résolu",
                category: "",
                modified,
                reliable,
            },
        )
        .unwrap();
        let now = chrono::DateTime::parse_from_rfc3339("2026-01-17T00:00:00+00:00").unwrap();
        let state = crate::document::Modification::classify(
            seed.capture_modification().as_ref(),
            (mode != "absent").then_some(&stored),
            reader,
            now,
        )
        .unwrap();
        assert_eq!(state, case["state"], "{mode}");
    }
}

#[test]
fn saved_summary_reopens_exact_run_with_changed_date_and_no_online_selection() {
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    let tmp = Temp::new();
    let id;
    {
        let db = tmp.open(&ctx);
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let owner = j.begin(&ctx, "all", "", None, false).unwrap();
        id = owner.id().to_owned();
        j.freeze(&owner, &Plan{
            list_scope:None,ids:Some(["1".to_string()].into_iter().collect()),
            scope:json!({"enabled":true,"text":"date"}),
            inventory:json!({"selected":1,"installation":ctx.installation,"sourceUrl":format!("{}/front/ticket.php",ctx.installation)})
        }).unwrap();
        j.index(&owner, index(&ctx, &[row(&data, "seeds", "1")], ""))
            .unwrap();
        save(&j, &owner, &data, "1").unwrap();
        let changed = Doc::from_index(
            &ctx.installation,
            &ctx.reader_signature,
            crate::document::IndexRow {
                id: 1,
                headers: &["ID".into()],
                cells: &["1".into()],
                title: "Fiche synthétique 1",
                status: "Résolu",
                category: "Matériel",
                modified: "2026-01-17 09:00:00",
                reliable: Some((
                    chrono::DateTime::parse_from_rfc3339("2026-01-17T09:00:00Z").unwrap(),
                    1,
                )),
            },
        )
        .unwrap();
        j.confirm(&owner, &changed, true).unwrap();
        j.verified(&owner, true, true).unwrap();
        j.finish(&owner, "completed", &[]).unwrap();
    }
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let later = j.begin(&ctx, "all", "", None, false).unwrap();
    let mut result = json!({"state":{},"available":false});
    j.saved_summary(&mut result).unwrap();
    assert_eq!(result["available"], false);
    assert_eq!(result["state"]["scopeRunId"], id);
    assert_eq!(result["scope"]["text"], "date");
    assert_eq!(result["coverage"]["changed"], 1);
    assert_eq!(result["coverage"]["complete"], 0);
    assert_eq!(result["coverage"]["toRead"], 1);
    assert_eq!(result["inventory"]["selected"], 1);
    assert_eq!(j.report(later.id()).unwrap()["status"], "running");
}

#[test]
fn savedcollection_640_uses_only_the_sealed_installation_and_never_resumes() {
    replay_saved(
        include_str!("../../../../../parity/savedcollection-session.json"),
        "completed",
    );
}

#[test]
fn savedcollection_640_reads_running_paused_stopped_and_interrupted_without_mutation() {
    for (source, phase) in [
        (
            include_str!("../../../../../parity/savedrunning-session.json"),
            "running",
        ),
        (
            include_str!("../../../../../parity/savedpaused-session.json"),
            "paused",
        ),
        (
            include_str!("../../../../../parity/savedstopped-session.json"),
            "stopped",
        ),
        (
            include_str!("../../../../../parity/savedinterrupted-session.json"),
            "interrupted",
        ),
    ] {
        replay_saved(source, phase);
    }
}

fn replay_saved(source: &str, phase: &str) {
    fn project(actual: &Value, keys: &[&str]) -> Value {
        Value::Object(
            keys.iter()
                .map(|k| ((*k).into(), actual[*k].clone()))
                .collect(),
        )
    }
    let evidence: Value = serde_json::from_str(source).unwrap();
    let data = ledger();
    let ctx: Context = serde_json::from_value(data["context"].clone()).unwrap();
    assert_eq!(ctx.installation, evidence["site"]);
    let tmp = Temp::new();
    let role = Role::Tech;
    assert!(
        Library::for_saved_source(&tmp.0, &ctx.installation, role)
            .unwrap()
            .is_none()
    );
    let id;
    {
        let db = tmp.open(&ctx);
        let j = db.journal(role, &|| Ok(())).unwrap();
        let lease = j.begin(&ctx, "all", "", None, false).unwrap();
        id = lease.id().to_owned();
        for entry in evidence["entries"].as_array().unwrap() {
            j.append(&lease, &serde_json::from_value(entry.clone()).unwrap())
                .unwrap();
        }
        j.index(&lease, index(&ctx, &[row(&data, "seeds", "1")], ""))
            .unwrap();
        save(&j, &lease, &data, "1").unwrap();
        if phase == "completed" {
            j.confirm(&lease, &row(&data, "seeds", "1"), true).unwrap();
            j.verified(&lease, true, true).unwrap();
        }
        if phase != "running" {
            j.finish(&lease, phase, &[]).unwrap();
        }
    }
    let db = Library::for_saved_source(&tmp.0, &ctx.installation, role)
        .unwrap()
        .unwrap();
    let j = db.journal(role, &|| Ok(())).unwrap();
    assert!(
        Library::for_saved_source(&tmp.0, "https://other.invalid/new", role)
            .unwrap()
            .is_none()
    );
    let calls = evidence["items"].as_array().unwrap();
    assert_eq!(calls.len(), 10);
    for step in calls {
        let op = step["op"].as_str().unwrap();
        assert!(offline::READ.contains(&op));
        let mut input = step["input"].clone();
        if input["runId"] == evidence["runId"] {
            input["runId"] = json!(id);
        }
        let result = offline::stored(&j, role, 2, op, &input);
        assert_eq!(
            result.as_ref().err().copied().unwrap_or(""),
            step["error"],
            "{op}"
        );
        let mut v = result.unwrap_or(Value::Null);
        normalize(&mut v, &id, &evidence["runId"]);
        let report = |r: &Value| project(r, &["status", "runId", "targeted", "isSuccessful"]);
        let actual = match op {
            "library.collection.get" | "library.collection.scope" => {
                let mut model = project(
                    &v,
                    &[
                        "installation",
                        "available",
                        "offlineSavedRun",
                        "automaticBlocked",
                        "automaticBlockReason",
                        "catalog",
                        "coverage",
                        "inventory",
                        "message",
                    ],
                );
                model["state"] = project(&v["state"], &["state", "runId"]);
                model["report"] = report(&v["report"]);
                model["availability"] = project(
                    &v["availability"],
                    &[
                        "runId",
                        "observed",
                        "stored",
                        "missing",
                        "confirmed",
                        "unconfirmed",
                    ],
                );
                model["readiness"] = project(
                    &v["readiness"],
                    &["isReady", "missingContent", "incomplete", "unconfirmed"],
                );
                model
            }
            "library.capture.latest" => report(&v),
            _ => v,
        };
        assert_eq!(actual, step["result"], "{op} / {phase}");
        assert_eq!(offline::stored(&j, Role::User, 2, op, &input), Err(DENIED));
        assert_eq!(j.report(&id).unwrap()["status"], phase);
    }
    if phase != "completed" {
        return;
    }
    let active = j.begin(&ctx, "all", "", None, false).unwrap();
    let model = offline::stored(&j, role, 2, "library.collection.get", &json!({})).unwrap();
    assert_eq!(model["report"]["runId"], active.id());
    assert_eq!(model["automaticBlocked"], true);
    let earlier = offline::stored(
        &j,
        role,
        2,
        "library.collection.events",
        &json!({"runId":id}),
    )
    .unwrap();
    assert_eq!(earlier["runId"], id);
    assert_eq!(earlier["total"], 3);
    let recent = offline::stored(&j, role, 2, "library.collection.events", &json!({})).unwrap();
    assert_eq!(recent["runId"], active.id());
    assert_eq!(recent["total"], 0);
    assert_eq!(j.report(active.id()).unwrap()["status"], "running");
}

impl Journal<'_> {
    pub(crate) fn previous_success_fixture(&self, ctx: &Context, at: &str) {
        chrono::DateTime::parse_from_rfc3339(at).unwrap();
        self.edit(|table, _| {
            put(
                table,
                &format!("capture-v1/success/{}", ctx.fingerprint),
                &at,
            )
        })
        .unwrap();
    }
}

#[test]
fn old_frozen_plans_never_infer_a_list_match_from_a_live_session() {
    let source = ledger();
    let ctx: Context = serde_json::from_value(source["context"].clone()).unwrap();
    let tmp = Temp::new();
    let db = tmp.open(&ctx);
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let owner = j.begin(&ctx, "all", "", None, false).unwrap();
    let legacy:Plan=serde_json::from_value(json!({"ids":["1"],"scope":{"enabled":true},
        "inventory":{"selected":1,"installation":ctx.installation,"sourceUrl":format!("{}/front/ticket.php",ctx.installation),
        "contextMatches":true,"currentEntities":["Ancienne"]}})).unwrap();
    j.freeze(&owner, &legacy).unwrap();
    j.index(&owner, index(&ctx, &[row(&source, "seeds", "1")], ""))
        .unwrap();
    j.finish(&owner, "stopped", &[]).unwrap();
    let run = j.find(owner.id()).unwrap();
    let view = InventoryView {
        entities: vec!["Actuelle".into()],
        scope: Some(crate::hash("scope-a")),
    };
    let answer = j.preview(&run, Some("scope-a"), Some(&view)).unwrap();
    assert_eq!(answer["matches"], true);
    assert_eq!(answer["inventory"]["currentEntities"], json!(["Actuelle"]));
    assert_eq!(answer["inventory"]["contextMatches"], Value::Null);
    let cached = j.saved_plan(&ctx).unwrap().unwrap();
    assert_eq!(cached.inventory["currentEntities"], json!([]));
    assert_eq!(cached.inventory["contextMatches"], Value::Null);
    assert_eq!(j.preview(&run, None, Some(&view)), Err(NO_SESSION));
}
