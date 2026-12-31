//! Replay the 6.4 in-process replica trace against actual encrypted workspace
//! files and an isolated shared-folder journal. No configured server is used.
use super::super::tests::compare;
use super::session::{Fixture, normalize};
use super::*;
use crate::{library::sharing::Settings, ui::original::records_cache::people};

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../../../parity/calendareditor-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

mod advice;
mod coverage;
mod roles;
mod routes;
struct Bench {
    sites: Value,
    zone: String,
    file: Fixture,
    settings: Settings,
    session: Edits,
    revision: u64,
    notices: Vec<Value>,
}
fn source<'a>(plan: &'a Plan, personal: &'a str, revision: u64) -> view::Context<'a> {
    view::Context {
        plan,
        tours: None,
        settings: &Value::Null,
        catalog: &[],
        due: &[],
        teams: &[],
        personal,
        loaded: false,
        revision,
        now: "2030-01-03T11:00:00Z".parse().unwrap(),
        zone: "Europe/Paris",
        simulated: false,
    }
}
impl Bench {
    fn new() -> Self {
        Self::at("https://agenda.example/")
    }
    fn at(home: &'static str) -> Self {
        let mut file = Fixture::new();
        file.1 = home;
        let folder = file.0.join("peer");
        std::fs::create_dir(&folder).unwrap();
        let settings =
            Settings::parse(&json!({"syncMode":"folder","sharedFolder":folder})).unwrap();
        let mut store = file.open();
        assert!(settings.calendar_author(&store).is_err());
        store.attach(&folder, true, || Role::Admin).unwrap();
        store.save(Role::Admin, true).unwrap();
        assert_eq!(settings.calendar_author(&store).unwrap(), "Technicien");
        assert!(Settings::default().calendar_author(&store).is_err());
        Self {
            file,
            settings,
            session: Edits::default(),
            revision: 0,
            notices: Vec::new(),
            zone: "Europe/Paris".into(),
            sites: Value::Null,
        }
    }
    fn persisted(&self, ids: &Value) -> Value {
        let store = self.file.open();
        let (cache, _) = store.calendar_cache();
        let mut records = vec![];
        for id in ids.as_array().unwrap() {
            let Some(item) = current(cache, id.as_str().unwrap()) else {
                continue;
            };
            let mut raw = serde_json::to_value(item).unwrap();
            if item.kind == "calendar-intervention" {
                raw["payload"]["revision"] = json!(item.local_revision());
            }
            normalize(&mut raw);
            records.push(raw);
        }
        Value::Array(records)
    }
    fn call(&mut self, operation: &str, args: &Value, role: Role) -> Local<Value> {
        self.notices.clear();
        slots::access(role)?;
        let mut store = self.file.open();
        if operation == "sync" {
            let pushed = store.calendar_cache().0.pending.len();
            store.sync(true, || role)?;
            store.save(role, false)?;
            let book = store.calendar_cache().0;
            assert_eq!(book.calendar_group_count(), 0);
            return Ok(json!({"pushed":pushed,"pending":book.pending.len()}));
        }
        let author = self.settings.calendar_author(&store)?;
        let mut roster = store.identity_roster(role)?;
        let name = format!("calendar.{operation}");
        let mut notice =
            |topic: &str, payload: Value| self.notices.push(json!({"name":topic,"data":payload}));
        match operation {
            "resource.save" => {
                let edit = resources::Edit::parse(args, "Europe/Paris")?;
                let (reply, changed) =
                    resources::save_shared(&store, role, &mut roster, edit, author, || Ok(()))?;
                if changed {
                    self.revision += 1;
                }
                if args["chooseAsMe"] == true {
                    notice("workplace.changed", json!({"revision":self.revision}));
                }
                notice(
                    "calendar.changed",
                    json!({"resource":reply["resource"]["key"]}),
                );
                return Ok(reply);
            }
            "identity" => {
                let old = roster.calendar_personal().ok().map(str::to_owned);
                let out = store.choose_calendar_person(
                    role,
                    &mut roster,
                    args,
                    author,
                    || Ok(()),
                    (None, &self.sites, &self.zone),
                )?;
                let changed = old.as_deref() != roster.calendar_personal().ok();
                if changed {
                    self.revision += 1;
                }
                for &topic in people::identity_events(changed) {
                    match topic {
                        "workplace.changed" => notice(topic, json!({"revision":self.revision})),
                        "calendar.changed" => {
                            notice(topic, json!({"identity":out["personalTechnician"]}))
                        }
                        _ => (),
                    }
                }
                return Ok(out);
            }
            _ => (),
        }
        let (book, mode) = store.agenda_snapshot(role)?;
        if operation == "item" {
            return lookup(&book, requested_id(role, args)?);
        }
        let mut plan = Plan::collect(&book, mode)?;
        plan.directory = store.calendar_directory(role, None)?;
        resources::attach(&mut plan, &roster)?;
        let mut ctx = source(
            &plan,
            roster.calendar_personal().unwrap_or_default(),
            self.revision,
        );
        ctx.settings = &self.sites;
        ctx.zone = &self.zone;
        if matches!(operation, "get" | "summary") {
            return ctx.render(&name, args, None);
        }
        self.session.bind(crate::hash(
            json!([
                store.scope(),
                author,
                role,
                0,
                book.identity,
                store.destination()
            ])
            .to_string(),
        ));
        let tx = Transaction {
            view: ctx,
            store: &store,
            cache: &book,
            author,
            role,
        };
        let answer = self.session.perform(&tx, &name, args, || Ok(()))?;
        if answer["saved"] == true {
            notice("calendar.changed", self.session.notice(&name, args));
        }
        Ok(answer)
    }
}

#[test]
fn calendar_editor_640_shared_trace_reopened_after_each_command() {
    let mut bench = Bench::new();
    let data = reference();
    let calls = data["calls"].as_array().unwrap();
    let mut tokens = BTreeMap::<String, String>::new();
    let mut previous = json!([]);
    assert_eq!(calls.len(), 62);
    assert_eq!(calls.iter().filter(|c| c["op"] == "sync").count(), 8);
    for (i, c) in calls.iter().enumerate() {
        let name = c["op"].as_str().unwrap();
        let role = match c["role"].as_str().unwrap() {
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            "user" => Role::User,
            _ => panic!(),
        };
        let mut a = c["input"].clone();
        if let Some(key) = a["token"].as_str().and_then(|k| tokens.get(k)) {
            a["token"] = json!(key);
        }
        assert_eq!(c["revision"], bench.revision, "before {i}");
        match bench.call(name, &a, role) {
            Ok(mut value) => {
                assert_eq!(c["error"], "", "case {i} {name}");
                if let Some(key) = c["remember"].as_str() {
                    let field = if value["undoToken"].is_null() {
                        "token"
                    } else {
                        "undoToken"
                    };
                    let token = value[field].as_str().unwrap();
                    assert!(team::identifier(token) && !tokens.values().any(|t| t == token));
                    assert!(tokens.insert(key.into(), token.into()).is_none());
                    value[field] = json!(key);
                }
                normalize(&mut value);
                compare(&format!("answer {i} {name}"), &value, &c["answer"]);
            }
            Err(error) => {
                assert_eq!(error, c["error"], "case {i} {name}");
                assert!(c["answer"].is_null());
            }
        }
        assert_eq!(bench.revision, c["next"], "after {i}");
        assert_eq!(
            bench
                .file
                .open()
                .identity_roster(Role::Tech)
                .unwrap()
                .personal()
                .unwrap_or_default(),
            c["personal"],
            "selection {i}"
        );
        compare(&format!("notices {i}"), &json!(bench.notices), &c["events"]);
        let saved = bench.persisted(&data["ids"]);
        let delta = if previous == saved {
            &Value::Null
        } else {
            &saved
        };
        compare(&format!("records {i} {name}"), delta, &c["saved"]);
        previous = saved;
    }
    assert_eq!(tokens.len(), 7);
}

#[test]
fn calendar_editor_new_team_cannot_publish_private_appointments_or_identity() {
    let file = Fixture::new();
    let mut session = Edits::default();
    let role = Role::Tech;
    let data = reference();
    let id = data["ids"][0].as_str().unwrap();
    let result = file
        .call(&mut session, "save", &data["calls"][13]["input"], role)
        .unwrap();
    assert_eq!(result["saved"], true);
    let mut store = file.open();
    let mut local = store.identity_roster(role).unwrap();
    local
        .select_identity(Some(("PRIVATE", "Profil local")))
        .unwrap();
    store.save_identity(role, &local).unwrap();
    let folder = file.0.join("peer");
    std::fs::create_dir(&folder).unwrap();
    store.attach(&folder, true, || Role::Admin).unwrap();
    store.save(Role::Admin, true).unwrap();
    drop(store);
    let mut store = file.open();
    let team = store.identity_roster(role).unwrap();
    assert!(team.personal().is_err() && team.identity_rows().next().is_none());
    assert!(store.save_identity(role, &local).is_err());
    {
        let (book, mode) = store.agenda_snapshot(role).unwrap();
        assert_eq!(mode, "folder");
        assert_eq!(lookup(&book, id), Err(MISSING));
        assert!(book.pending.is_empty());
    }
    store.sync(true, || role).unwrap();
    assert!(store.calendar_cache().0.items.is_empty());
    store.detach(role).unwrap();
    store.save(role, false).unwrap();
    drop(store);
    let store = file.open();
    assert_eq!(
        store.identity_roster(role).unwrap().personal().unwrap(),
        "PRIVATE"
    );
    let (book, mode) = store.agenda_snapshot(role).unwrap();
    assert_eq!(mode, "local");
    assert_eq!(lookup(&book, id).unwrap()["revision"], 1);
    assert_eq!(book.pending.len(), 1);
}

#[test]
fn calendar_editor_coalesces_participant_and_visit_and_replays_lost_receipt() {
    let mut bench = Bench::new();
    let calls = reference();
    let mut a = calls["calls"][13]["input"].clone();
    a["intervention"]["participantKeys"] = json!(["ESSAI AGENDA"]);
    let mut result = bench.call("save", &a, Role::Tech).unwrap();
    if result["saved"] != true {
        a["allowConflicts"] = json!(true);
        a["conflictFingerprint"] = result["conflictFingerprint"].clone();
        result = bench.call("save", &a, Role::Tech).unwrap();
    }
    assert_eq!(result["saved"], true);
    assert_eq!(bench.file.open().calendar_cache().0.pending.len(), 2);
    let mut update = calls["calls"][48]["input"].clone();
    update["expectedRevision"] = json!(1);
    let result = bench.call("resource.save", &update, Role::Admin).unwrap();
    assert_eq!(result["revision"], 2);
    let mut shadow = bench.file.open().calendar_cache().0.clone();
    let folder = bench.file.0.join("peer");
    // Remote mutation acknowledged but data not yet checkpointed locally.
    shadow
        .exchange(&folder, false, true, || Role::Tech)
        .unwrap();
    assert!(shadow.pending.is_empty());
    assert_eq!(shadow.items.len(), 2);
    assert_eq!(
        bench.call("sync", &json!({}), Role::Tech).unwrap(),
        json!({"pushed":2,"pending":0})
    );
    let store = bench.file.open();
    let cache = store.calendar_cache().0;
    for (key, row) in &shadow.items {
        let saved = &cache.items[key];
        assert_eq!(saved.central_revision, row.central_revision);
        // A replay of the wire journal uses escaped UTF-16 for non-ASCII
        // text. Compare the entire decoded public and private envelopes.
        assert_eq!(
            serde_json::to_value(saved).unwrap(),
            serde_json::to_value(row).unwrap()
        );
    }
    let count = std::fs::read_dir(folder.join("GLPI-Pilot-Shared").join("team"))
        .unwrap()
        .flatten()
        .filter(|entry| entry.file_name().to_string_lossy().starts_with("0000"))
        .count();
    assert_eq!(
        count, 1,
        "a follow-up edit may not split a two-member transaction"
    );
}

#[test]
fn calendar_editor_profile_revoked_at_commit_cannot_publish_or_record_undo() {
    let mut bench = Bench::new();
    let data = reference();
    let store = bench.file.open();
    let (book, mode) = store.agenda_snapshot(Role::Tech).unwrap();
    let plan = Plan::collect(&book, mode).unwrap();
    let tx = Transaction {
        view: source(&plan, "", 0),
        store: &store,
        cache: &book,
        role: Role::Tech,
        author: "Technicien",
    };
    let checks = std::cell::Cell::new(0);
    let result = bench
        .session
        .perform(&tx, "calendar.save", &data["calls"][13]["input"], || {
            checks.set(checks.get() + 1);
            if checks.get() == 3 {
                Err(PROFILE)
            } else {
                Ok(())
            }
        });
    assert_eq!(result, Err(PROFILE));
    assert!(bench.session.undos.is_empty());
    drop(book);
    drop(store);
    assert!(bench.file.open().calendar_cache().0.pending.is_empty());
}
