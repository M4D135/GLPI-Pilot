//! Replay actual SQLite/6.4 transitions against an isolated encrypted redb.
use super::update::Index;
use super::*;
use glpi_pilot::permissions::Profile;
use std::path::PathBuf;
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let p = std::env::temp_dir().join(format!("glpi-ledger-{}", team::guid().unwrap()));
        std::fs::create_dir(&p).unwrap();
        Self(p)
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn sample() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/captureledger-session.json"
    )))
    .unwrap()
}
fn key(site: &str, id: &str) -> String {
    format!("{}:ticket:{id}", &hash(site)[..24])
}
fn row(source: &Value, name: &str, id: &str) -> Result<Doc> {
    let d = source[name]
        .as_array()
        .unwrap()
        .iter()
        .find(|d| d["seed"]["ticket"]["id"] == id)
        .unwrap();
    Doc::parse(&d.to_string(), source["site"].as_str().unwrap())
}
#[derive(Default)]
struct Runs {
    owners: BTreeMap<String, Lease>,
    ids: BTreeMap<String, String>,
}
impl Runs {
    fn id(&self, name: &str) -> String {
        self.ids.get(name).cloned().unwrap_or_else(|| name.into())
    }
    fn normalize(&self, result: &mut Value) {
        if let Some(id) = result["runId"].as_str() {
            let alias = self
                .ids
                .iter()
                .find(|(_, value)| value.as_str() == id)
                .unwrap()
                .0;
            let started =
                chrono::DateTime::parse_from_rfc3339(result["startedAt"].as_str().unwrap())
                    .unwrap();
            result["runId"] = json!(alias);
            result["startedAt"] = json!(true);
            if let Some(end) = result["completedAt"].as_str() {
                assert!(chrono::DateTime::parse_from_rfc3339(end).unwrap() >= started);
                result["completedAt"] = json!(true)
            }
        }
    }
    fn step(&mut self, db: &Library, source: &Value, c: &Value) -> Result<Value> {
        let action = c["action"].as_str().unwrap();
        let name = c["run"].as_str().unwrap();
        let option = c["option"].as_str().unwrap();
        let list = c["list"].as_str().unwrap();
        let run_id = self.id(name);
        let role =
            Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), c["role"].as_str())
                .active();
        let mut ctx: Context = serde_json::from_value(source["context"].clone()).unwrap();
        if c["ctx"] == "wide" {
            ctx.reader_signature = ALL_READER.into()
        }
        if c["ctx"] == "other" {
            ctx.fingerprint = "b".repeat(64)
        }
        let parts: Vec<_> = list.split(',').filter(|s| !s.is_empty()).collect();
        let targets: Vec<_> = parts
            .iter()
            .map(|id| Target {
                ticket_key: key(&ctx.installation, id),
                ticket_id: (*id).to_owned(),
            })
            .collect();
        if matches!(action, "latest" | "entries") {
            let (offset, limit) = match option {
                "page" => (1, 2),
                "invalid" => (-1, 50),
                _ => (0, 50),
            };
            return db.original_read(
                &format!("library.capture.{action}"),
                &json!({"runId":run_id,"offset":offset,"limit":limit,"retryOnly":option=="retry"}),
                role,
                &|| Ok(()),
            );
        }
        let guard = || Ok(());
        let ledger = db.journal(role, &guard)?;
        match action {
            "begin" => {
                let parent = self.id(c["parent"].as_str().unwrap());
                let missing = option == "missing";
                let token = ledger.begin(
                    &ctx,
                    if missing { "retry" } else { option },
                    &parent,
                    (!parts.is_empty()).then_some(targets.as_slice()),
                    missing,
                )?;
                assert!(
                    team::identifier(token.id()) && !self.ids.values().any(|id| id == token.id())
                );
                self.ids.insert(name.into(), token.id().into());
                self.owners.insert(name.into(), token);
                return Ok(json!(name));
            }
            "get" => return ledger.report(&run_id),
            "deferrals" => {
                return Ok(json!(ledger
                    .deferrals(&ctx)?
                    .into_iter()
                    .map(|(ticket_id, d)| json!({"ticketId":ticket_id,"reason":d.reason,"excluded":d.excluded,"passes":d.passes}))
                    .collect::<Vec<_>>()));
            }
            "wide" => return Ok(json!(ledger.all_tabs(&run_id, &ctx)?)),
            "targets" => return Ok(json!(ledger.targets(&run_id, &ctx, option == "missing")?)),
            "abandon" => {
                drop(self.owners.remove(name).unwrap());
            }
            _ => {
                let owner = self.owners.get(name).unwrap();
                let ticket = key(&ctx.installation, list);
                match action {
                    "index" => {
                        let seeds = parts
                            .iter()
                            .map(|id| row(source, "seeds", id))
                            .collect::<Result<Vec<_>>>()?;
                        ledger.index(
                            owner,
                            Index {
                                installation: if option == "other" {
                                    "https://other.invalid"
                                } else {
                                    &ctx.installation
                                },
                                scope: if option == "scope" {
                                    "scope-b"
                                } else {
                                    "scope-a"
                                },
                                label: "Équipe locale fictive",
                                all_statuses: option != "filtered",
                                seeds: &seeds,
                                limitations: &[
                                    "Index synthétique.".into(),
                                    "".into(),
                                    "Index synthétique.".into(),
                                ],
                                selection: (option == "expand").then_some(targets.as_slice()),
                            },
                        )?;
                    }
                    "reading" => ledger.reading(owner, &ticket)?,
                    "failure" => ledger.failure(owner, &ticket, option)?,
                    "reuse" => ledger.reuse(owner, &row(source, "seeds", list)?)?,
                    "save" => {
                        let mut seed = row(source, "seeds", list)?;
                        if option == "altered" {
                            seed = seed.capture_altered_seed()
                        }
                        let revision = ledger.observe(owner, &seed)?;
                        ledger.save(owner, &seed, &row(source, "reads", list)?, revision)?;
                    }
                    "confirm" => ledger.confirm(
                        owner,
                        &row(source, "seeds", list)?,
                        option != "unverified",
                    )?,
                    "verify" => ledger.verified(owner, option != "failed", option == "ok")?,
                    "finish" => ledger.finish(
                        owner,
                        option,
                        &["".into(), "Limite locale.".into(), "Limite locale.".into()],
                    )?,
                    _ => panic!("unknown operation: {action}"),
                }
            }
        }
        Ok(Value::Null)
    }
}

#[test]
fn captureledger_640_reopen_paginate_freeze_recover_and_recheck() {
    let root = Temp::new();
    let source = sample();
    let site = source["site"].as_str().unwrap();
    let mut db = Library::open(&root.0, site, Role::Tech).unwrap();
    let mut runs = Runs::default();
    let calls = source["calls"].as_array().unwrap();
    let mut refused = 0usize;
    for (i, c) in calls.iter().enumerate() {
        let result = if c["action"] == "reopen" {
            drop(db);
            db = Library::existing_local(&root.0, site, Role::Tech)
                .unwrap()
                .unwrap();
            Ok(Value::Null)
        } else {
            runs.step(&db, &source, c)
        };
        match result {
            Ok(mut value) => {
                assert_eq!(c["error"], "", "{i}: {}", c["action"]);
                runs.normalize(&mut value);
                assert_eq!(value, c["answer"], "{i}: {}", c["action"])
            }
            Err(e) => {
                assert_eq!(c["error"], e, "{i}: {}", c["action"]);
                assert_eq!(c["answer"], Value::Null);
                refused += 1;
            }
        }
    }
    assert_eq!((calls.len(), refused, runs.ids.len()), (110, 27, 7));
    assert_eq!(db.local_ids().unwrap().len(), 4);
    assert!(db.keys("pending/").unwrap().is_empty());
    assert_eq!(
        db.original_read(
            "library.search",
            &json!({"resolvedOnly":true}),
            Role::Tech,
            &|| Ok(())
        )
        .unwrap()["total"],
        2
    );
    drop(db);
    let reopened = Library::existing_local(&root.0, site, Role::Tech)
        .unwrap()
        .unwrap();
    let fourth = runs.id("fourth");
    assert_eq!(
        reopened
            .journal(Role::Tech, &|| Ok(()))
            .unwrap()
            .report(&fourth)
            .unwrap()["isSuccessful"],
        true
    );
}

#[test]
fn captureledger_rollback_on_revocation_and_retention() {
    let root = Temp::new();
    let source = sample();
    let ctx: Context = serde_json::from_value(source["context"].clone()).unwrap();
    let db = Library::open(&root.0, &ctx.installation, Role::Tech).unwrap();
    let guard = || Ok(());
    assert!(db.journal(Role::User, &guard).is_err());
    let ledger = db.journal(Role::Tech, &guard).unwrap();
    let owner = ledger.begin(&ctx, "all", "", None, false).unwrap();
    let seed = row(&source, "seeds", "1").unwrap();
    ledger
        .index(
            &owner,
            Index {
                installation: &ctx.installation,
                scope: "scope-a",
                label: "Jeu local",
                all_statuses: true,
                seeds: std::slice::from_ref(&seed),
                limitations: &[],
                selection: None,
            },
        )
        .unwrap();
    assert!(
        db.journal(Role::Admin, &guard)
            .unwrap()
            .reading(&owner, &seed.key)
            .is_err()
    );
    let revision = ledger.observe(&owner, &seed).unwrap();
    let late = std::cell::Cell::new(0usize);
    let revoke = || {
        late.set(late.get() + 1);
        if late.get() >= 5 {
            Err("revoked")
        } else {
            Ok(())
        }
    };
    let cancelled = db.journal(Role::Tech, &revoke).unwrap();
    assert_eq!(
        cancelled.save(
            &owner,
            &seed,
            &row(&source, "reads", "1").unwrap(),
            revision
        ),
        Err("revoked")
    );
    assert!(db.local_copy("1").unwrap().unwrap().read_at.is_none());
    assert_eq!(ledger.report(owner.id()).unwrap()["read"], 0);
    ledger.finish(&owner, "cancelled", &[]).unwrap();
    for _ in 0..LIMIT {
        let r = ledger.begin(&ctx, "incremental", "", None, false).unwrap();
        ledger.finish(&r, "stopped", &[]).unwrap();
    }
    assert_eq!(ledger.catalog().unwrap().len(), LIMIT);
    assert_eq!(ledger.report(owner.id()), Err(UNKNOWN));
    assert!(
        db.keys(&format!("capture-v1/{}/", owner.id()))
            .unwrap()
            .is_empty()
    );
}
#[test]
fn captureledger_crosses_encrypted_pages_and_refuses_unverified_freshness() {
    let root = Temp::new();
    let source = sample();
    let ctx: Context = serde_json::from_value(source["context"].clone()).unwrap();
    let db = Library::open(&root.0, &ctx.installation, Role::Tech).unwrap();
    let guard = || Ok(());
    let ledger = db.journal(Role::Tech, &guard).unwrap();
    let owner = ledger.begin(&ctx, "incremental", "", None, false).unwrap();
    let first = row(&source, "seeds", "1").unwrap();
    let seeds = (1..=PAGE + 3)
        .map(|id| first.capture_example(id))
        .collect::<Vec<_>>();
    ledger
        .index(
            &owner,
            Index {
                installation: &ctx.installation,
                scope: "scope-a",
                label: "Jeu local",
                all_statuses: true,
                seeds: &seeds,
                limitations: &[],
                selection: None,
            },
        )
        .unwrap();
    let revision = ledger.observe(&owner, &first).unwrap();
    ledger
        .save(
            &owner,
            &first,
            &row(&source, "reads", "1").unwrap(),
            revision,
        )
        .unwrap();
    ledger.confirm(&owner, &first, false).unwrap();
    ledger
        .failure(&owner, &seeds[PAGE].key, "browser-unavailable")
        .unwrap();
    ledger.verified(&owner, true, false).unwrap();
    ledger.finish(&owner, "completed", &[]).unwrap();
    let page = ledger.entries(owner.id(), PAGE - 1, 2, true).unwrap();
    assert_eq!(page["total"], seeds.len() as u64);
    assert_eq!(page["items"][0]["ticketId"], PAGE.to_string());
    assert_eq!(page["items"][1]["category"], "browser-unavailable");
    assert_eq!(
        ledger.entries(owner.id(), 0, 1, false).unwrap()["items"][0]["category"],
        "scope-not-confirmed"
    );
    assert!(!db.local_copy("1").unwrap().unwrap().confirmed());
    assert_eq!(
        ledger.targets(owner.id(), &ctx, true).unwrap().len(),
        PAGE + 2
    );
    assert_eq!(ledger.report(owner.id()).unwrap()["isSuccessful"], false);
}
