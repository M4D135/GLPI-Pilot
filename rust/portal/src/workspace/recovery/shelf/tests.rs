//! The only directories opened here are fresh disposable roots. This suite
//! deliberately never calls Host::new, work::local, policy::profile or sync.
use super::*;

const HOME: &str = "https://backups.invalid/glpi/";
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let root = std::env::temp_dir().join(format!("glpi-bk-{}", &team::guid().unwrap()[..16]));
        fs::create_dir(&root).unwrap();
        Self(root)
    }
    fn open(&self) -> Shelf {
        let mut store = Store::open(&self.0, HOME, ADMIN).unwrap();
        if store.data.cache.identity.is_empty() {
            store.data.cache.identity = "registre".into();
            store.save(ADMIN, true).unwrap();
        }
        Shelf::open(store, ADMIN, crate::hash(HOME)).unwrap()
    }
}
fn technician(tmp: &Temp) -> Shelf {
    let profile = glpi_pilot::permissions::Profile::from_assignment(
        Some((Role::Tech, Role::Tech, false)),
        None,
    );
    let store = Store::open(&tmp.0, HOME, profile.active()).unwrap();
    Shelf::technician(store, profile).unwrap()
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn note(i: usize) -> Item {
    let mut row = Item::new(
        "note",
        &format!("Note témoin {i}"),
        &format!("Texte synthétique {i}"),
        "",
        "",
    )
    .unwrap();
    row.id = format!("{i:032x}");
    row
}
fn settings(label: &str) -> Preferences {
    Preferences {
        pilot: Some(json!({"label":label})),
        ..Preferences::default()
    }
}
fn label<'a>(names: &'a BTreeMap<String, String>, raw: &str) -> &'a str {
    if raw.is_empty() {
        return "";
    }
    names
        .iter()
        .find(|(_, v)| v.as_str() == raw)
        .unwrap()
        .0
        .as_str()
}
fn bind(s: &Shelf, names: &mut BTreeMap<String, String>, alias: &str) {
    let mut entries = s.listed().unwrap();
    entries.retain(|(n, _, _)| !names.values().any(|known| known == n));
    assert_eq!(entries.len(), 1);
    let name = entries.pop().unwrap().0;
    assert!(desk_name(&name));
    assert!(names.insert(alias.into(), name).is_none());
}
fn normalize(s: &Shelf, v: &mut Value, names: &BTreeMap<String, String>) {
    let state = if v.get("state").is_some() {
        &mut v["state"]
    } else {
        v
    };
    if state.get("copies").is_none() {
        return;
    }
    let mut last: Option<chrono::DateTime<chrono::FixedOffset>> = None;
    for row in state["copies"].as_array_mut().unwrap() {
        let name = row["name"].as_str().unwrap();
        let alias = label(names, name);
        let path = s.directory().join(name);
        let bytes = fs::metadata(&path).unwrap().len();
        assert!(bytes > 0);
        assert_eq!(row["bytes"], bytes);
        let time =
            chrono::DateTime::parse_from_rfc3339(row["createdAt"].as_str().unwrap()).unwrap();
        assert!(last.is_none_or(|t| t >= time));
        last = Some(time);
        if row["readable"] == true {
            assert_eq!(s.point(name).unwrap().created, row["createdAt"]);
            for key in ["previousVersion", "beforeVersion"] {
                if row[key] != "" {
                    assert_eq!(row[key], BUILD);
                    row[key] = json!("@version");
                }
            }
        }
        row["name"] = json!(alias);
        row["bytes"] = json!(1);
        row["createdAt"] = json!("@time");
    }
    for k in ["refused", "requested"] {
        state[k] = json!(label(names, state[k].as_str().unwrap()));
    }
}
fn rows(s: &Shelf, expected: &Value, step: usize) {
    // SQLite enqueues each of its fixture seeds and increments row revisions
    // locally. Rust preserves central revisions until a real sync. Compare
    // the effective content, then verify the native outbox independently.
    let actual = effective(&s.store.data.cache);
    assert_eq!(actual.len(), expected.as_array().unwrap().len(), "#{step}");
    for row in expected.as_array().unwrap() {
        let r = actual[row["id"].as_str().unwrap()];
        assert_eq!(row["title"], r.title, "#{step}");
        assert_eq!(row["deleted"], r.deleted, "#{step}");
    }
}
fn request(
    s: &mut Shelf,
    review: &mut Option<Review>,
    prefs: &Preferences,
    revision: u64,
    op: &str,
    a: &Value,
) -> Result<Value> {
    s.request(
        Session {
            review,
            epoch: 7,
            revision,
            current: prefs,
        },
        op,
        a,
        |_| true,
        || true,
    )
}
#[test]
fn backupdesk_admin_responses_effects_and_local_outbox() {
    replay(false);
}
#[test]
fn backupdesk_technician_responses_effects_and_local_outbox() {
    // The independently re-recorded 6.4 run with a hard technician
    // ceiling is identical after replacing just the admin audience.
    replay(true);
}
fn replay(technical: bool) {
    let oracle: Value = serde_json::from_str(include_str!(
        "../../../../../parity/backupdesk-session.json"
    ))
    .unwrap();
    let calls = oracle["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 53);
    let tmp = Temp::new();
    let mut s = tmp.open();
    if technical {
        // Register setup is complete. Open a separate empty profile, never
        // seed a technician run by handing it an administrator's archive.
        drop(s);
        s = technician(&tmp);
    }
    let mut rollbacks = BTreeSet::<String>::new();
    let mut names = BTreeMap::<String, String>::new();
    let mut prefs = Preferences::default();
    let mut review = None;
    let mut revision = 1;
    let mut compared = 0;
    for (step, c) in calls.iter().enumerate() {
        if c["role"] == "user" || !technical && c["role"] != "admin" {
            continue;
        }
        match c["setup"].as_str().unwrap() {
            "notes" => {
                for i in 1..=4 {
                    let n = note(i);
                    s.store.data.cache.items.insert(n.id.clone(), n);
                }
                s.store.save(s.role, !technical).unwrap();
            }
            "settings" => prefs = settings("Réglages témoins"),
            "second" => {
                s.store.data.cache.items.clear();
                for i in 1..=3 {
                    let mut n = note(i);
                    if i == 2 {
                        n.title.push_str(" modifiée")
                    }
                    n.deleted = i == 3;
                    n.central_revision = 8;
                    s.store.data.cache.items.insert(n.id.clone(), n);
                }
                s.store.save(s.role, !technical).unwrap();
            }
            "long" => {
                let mut copy = s.record(&prefs).unwrap();
                copy.items = (5..=57).map(note).collect();
                let mut future = note(58);
                future.kind = "future".into();
                copy.preserved.push(future);
                assert!(s.keep(&copy, &|| true).unwrap());
                bind(&s, &mut names, "@long");
            }
            "broken" => {
                let name = format!("bureau-{}.v2", crate::hash("invalid"));
                let path = s.directory().join(name);
                team::write(&path, b"broken", false).unwrap();
                File::options()
                    .write(true)
                    .open(path)
                    .unwrap()
                    .set_modified(SystemTime::now() + Duration::from_secs(60))
                    .unwrap();
                bind(&s, &mut names, "@broken");
            }
            "" => {}
            other => panic!("Unexpected setup {other}"),
        }
        let mut args = c["args"].clone();
        if let Some(name) = args["name"].as_str().and_then(|k| names.get(k)) {
            args["name"] = json!(name);
        }
        let op = format!("backup.{}", c["command"].as_str().unwrap());
        if step == 41 {
            // The original bridge permits an unreviewed duplicate request.
            // This bridge consumes the review and requires a fresh one.
            assert_eq!(
                request(&mut s, &mut review, &prefs, revision, &op, &args),
                Err(STALE)
            );
            request(
                &mut s,
                &mut review,
                &prefs,
                revision,
                "backup.preview",
                &args,
            )
            .unwrap();
        }
        let safety = if technical && c["answer"]["restored"].as_u64().is_some_and(|n| n > 0) {
            Some(s.record(&prefs).unwrap().name().unwrap())
        } else {
            None
        };
        let result = request(&mut s, &mut review, &prefs, revision, &op, &args);
        if let Some(name) = safety {
            let tag = format!("@safety-{step}");
            let saved = s.point(&name).unwrap();
            assert!(saved.settings == prefs);
            assert_eq!(saved.items.len(), if step == 34 { 2 } else { 3 });
            assert_eq!(saved.name().unwrap(), name);
            assert!(rollbacks.insert(tag.clone()));
            bind(&s, &mut names, &tag);
            assert_eq!(names[&tag], name);
        }
        let made = c["made"].as_str().unwrap();
        if !made.is_empty() {
            bind(&s, &mut names, made);
        }
        match result {
            Ok(mut value) => {
                if value["restored"].as_u64().unwrap_or_default() > 0 {
                    revision += 1;
                }
                normalize(&s, &mut value, &names);
                // The native technician keeps a visible, recoverable safety
                // copy before each real write. Verify those extra rows and
                // compare every other field against 6.4 without exceptions.
                if technical
                    && let Some(entries) = value.get_mut("copies").and_then(Value::as_array_mut)
                {
                    let mut extra = BTreeSet::new();
                    entries.retain(|entry|{
                        let alias=entry["name"].as_str().unwrap();
                        if !rollbacks.contains(alias){return true}
                        assert_eq!(*entry,json!({"name":alias,"createdAt":"@time","beforeVersion":"@version","previousVersion":"@version",
                            "files":2,"bytes":1,"hasWorkspace":true,"readable":true}));
                        assert!(extra.insert(alias.to_owned()));
                        false
                    });
                    assert_eq!(extra, rollbacks);
                }
                assert_eq!(c["error"], "", "#{step} {op}");
                assert_eq!(value, c["answer"], "#{step} {op}");
            }
            Err(error) => {
                assert_eq!(c["error"], error, "#{step} {op}");
                assert!(c["answer"].is_null());
            }
        }
        rows(&s, &c["rows"], step);
        assert_eq!(
            c["requested"],
            label(
                &names,
                s.index
                    .requested
                    .as_ref()
                    .map(|r| r.name.as_str())
                    .unwrap_or("")
            )
        );
        assert_eq!(c["refused"], label(&names, &s.index.refused));
        assert_eq!(
            s.store.data.cache.pending.len(),
            if step >= 36 {
                3
            } else if step >= 34 {
                1
            } else {
                0
            },
            "#{step}"
        );
        compared += 1;
    }
    assert_eq!(compared, if technical { 43 } else { 38 });
    assert_eq!(
        s.store.archive_files().unwrap().len(),
        if technical { 0 } else { 2 }
    );
    assert_eq!(rollbacks.len(), if technical { 2 } else { 0 });
    drop(s);
    let s = if technical {
        technician(&tmp)
    } else {
        tmp.open()
    };
    assert!(s.queued());
    assert_eq!(s.store.data.cache.pending.len(), 3);
    for (id, change) in &s.store.data.cache.pending {
        assert_eq!(change.base_revision, if id == &note(4).id { 0 } else { 8 });
        assert!(!change.item.deleted);
    }
    assert_eq!(
        s.store.data.cache.items[&note(2).id].title,
        "Note témoin 2 modifiée"
    );
    assert!(s.store.data.cache.items[&note(3).id].deleted);
}
#[test]
fn backupdesk_confirmation_replay_conflict_and_bad_copy() {
    let tmp = Temp::new();
    let mut s = tmp.open();
    let prefs = settings("Privé");
    let mut review = None;
    let n = note(7);
    s.store.data.cache.items.insert(n.id.clone(), n.clone());
    let refused = s.request(
        Session {
            review: &mut review,
            epoch: 7,
            revision: 1,
            current: &prefs,
        },
        "backup.create",
        &json!({}),
        |_| false,
        || true,
    );
    assert_eq!(refused, Err("Sauvegarde annulée."));
    assert!(s.listed().unwrap().is_empty());
    let result = s.create(&prefs, &|| true).unwrap();
    let name = result["state"]["copies"][0]["name"].as_str().unwrap();
    let a = json!({"name":name,"confirmed":true});
    let body = team::read(&s.directory().join(name), LIMIT).unwrap();
    assert!(!String::from_utf8_lossy(&body).contains("Privé"));
    s.store.data.cache.items.clear();
    assert_eq!(
        request(&mut s, &mut review, &prefs, 1, "backup.restore", &a),
        Err(STALE)
    );
    request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    assert_eq!(
        request(&mut s, &mut review, &prefs, 2, "backup.restore", &a),
        Err(STALE)
    );
    let preview = request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    assert_eq!(preview["missing"], 1);
    assert_eq!(
        s.request(
            Session {
                review: &mut review,
                epoch: 7,
                revision: 1,
                current: &prefs
            },
            "backup.restore",
            &a,
            |_| false,
            || true
        ),
        Err(CANCEL)
    );
    assert_eq!(
        s.request(
            Session {
                review: &mut review,
                epoch: 8,
                revision: 1,
                current: &prefs
            },
            "backup.restore",
            &a,
            |_| panic!("stale review"),
            || true
        ),
        Err(STALE)
    );
    request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    if let Some(expired) = Instant::now().checked_sub(Duration::from_secs(601)) {
        review.as_mut().unwrap().created = expired;
        assert_eq!(
            request(&mut s, &mut review, &prefs, 1, "backup.restore", &a),
            Err(STALE)
        );
    }
    request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    s.store.data.cache.conflicts.insert(n.id.clone(), n.clone());
    assert_eq!(
        request(&mut s, &mut review, &prefs, 1, "backup.restore", &a),
        Err(STALE)
    );
    let blocked = request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    assert_eq!(blocked["newer"], 1);
    assert_eq!(blocked["missing"], 0);
    s.store.data.cache.conflicts.clear();
    let mut newer = n.clone();
    newer.body = "ne pas écraser".into();
    s.store.data.cache.stage(newer.change().unwrap()).unwrap();
    let blocked = request(&mut s, &mut review, &prefs, 1, "backup.preview", &a).unwrap();
    assert_eq!(blocked["newer"], 1);
    assert_eq!(blocked["changed"], 0);
    assert!(s.store.archive_files().unwrap().is_empty());
    let path = s.directory().join(name);
    let mut broken = body.clone();
    broken[0] ^= 1;
    team::write(&path, &broken, true).unwrap();
    assert_eq!(s.state().unwrap()["copies"][0]["readable"], false);
    assert_eq!(
        request(&mut s, &mut review, &prefs, 1, "backup.preview", &a),
        Err(CORRUPT)
    );
    assert_eq!(
        request(&mut s, &mut review, &prefs, 1, "backup.settings", &a),
        Err(CORRUPT)
    );
    assert!(!s.queued());
    assert_eq!(name_len("🧭".repeat(100)), Err(ABSENT));
    assert_eq!(name_len("🧭".repeat(101)), Err(BAD_NAME));
    fn name_len(s: String) -> Result<()> {
        if !desk_name(super::name(&json!({"name":s}))?) {
            return Err(ABSENT);
        }
        Ok(())
    }
}
#[test]
fn backupdesk_settings_request_restart_verified_safety_and_refusal() {
    let tmp = Temp::new();
    let mut s = tmp.open();
    let wanted = settings("A");
    let current = settings("B");
    let list = s.create(&wanted, &|| true).unwrap();
    let name = list["state"]["copies"][0]["name"].as_str().unwrap();
    let args = json!({"name":name,"confirmed":true});
    let queue = |s: &mut Shelf| {
        let mut review = None;
        request(s, &mut review, &current, 1, "backup.preview", &args).unwrap();
        assert_eq!(
            s.request(
                Session {
                    review: &mut review,
                    epoch: 7,
                    revision: 1,
                    current: &current
                },
                "backup.settings",
                &args,
                |_| false,
                || true
            ),
            Err(CANCEL)
        );
        assert!(!s.queued());
        request(s, &mut review, &current, 1, "backup.settings", &args).unwrap();
    };
    queue(&mut s);
    drop(s);
    let mut s = tmp.open();
    let stale = settings("C");
    assert!(
        s.take_request(|_| Ok((stale.clone(), stale.clone())), &|| true)
            .is_err()
    );
    assert_eq!(s.state().unwrap()["refused"], name);
    assert!(!s.queued());
    drop(s);
    let mut s = tmp.open();
    assert!(
        s.take_request(|_| panic!("must not retry"), &|| true)
            .unwrap()
            .is_none()
    );
    queue(&mut s);
    drop(s);
    let mut s = tmp.open();
    let saved = s
        .take_request(|_| Ok((current.clone(), current.clone())), &|| true)
        .unwrap()
        .unwrap();
    assert!(saved == wanted);
    let safety = s.record(&current).unwrap().name().unwrap();
    assert!(s.point(&safety).unwrap().settings == current);
    assert_eq!(s.state().unwrap()["refused"], name);
    s.applied(&|| true).unwrap();
    assert_eq!(s.state().unwrap()["refused"], "");
    queue(&mut s);
    drop(s);
    let store = Store::open(&tmp.0, HOME, ADMIN).unwrap();
    let mut other = Shelf::open(store, ADMIN, crate::hash("another profile")).unwrap();
    assert!(
        other
            .take_request(|_| panic!("wrong profile"), &|| true)
            .is_err()
    );
    assert!(!other.queued());
    drop(other);
    let store = Store::open(&tmp.0, HOME, ADMIN).unwrap();
    assert!(Shelf::open(store, Role::Tech, crate::hash(HOME)).is_err());
    let mut s = tmp.open();
    queue(&mut s);
    let path = s.directory().join(name);
    team::write(&path, b"broken", true).unwrap();
    assert!(
        s.take_request(|_| Ok((current.clone(), current.clone())), &|| true)
            .is_err()
    );
    assert_eq!(s.state().unwrap()["refused"], name);
    assert!(!s.queued());
}
#[test]
fn backupdesk_capacity_and_loss_of_authorization_keep_all_copies() {
    let tmp = Temp::new();
    let mut s = tmp.open();
    let mut review = None;
    let proposal = settings("first");
    let dropped = std::cell::Cell::new(false);
    assert!(
        s.request(
            Session {
                review: &mut review,
                epoch: 1,
                revision: 1,
                current: &proposal
            },
            "backup.create",
            &json!({}),
            |_| {
                dropped.set(true);
                true
            },
            || !dropped.get()
        )
        .is_err()
    );
    assert!(s.listed().unwrap().is_empty());
    for i in 0..MAX {
        s.create(&settings(&i.to_string()), &|| true).unwrap();
    }
    let before = s.state().unwrap();
    assert!(s.create(&settings("extra"), &|| true).is_err());
    assert_eq!(s.state().unwrap(), before);
    assert!(s.create(&settings("0"), &|| true).is_ok());
    let name = before["copies"][0]["name"].as_str().unwrap();
    let args = json!({"name":name,"confirmed":true});
    request(&mut s, &mut review, &proposal, 1, "backup.preview", &args).unwrap();
    request(&mut s, &mut review, &proposal, 1, "backup.settings", &args).unwrap();
    assert!(
        s.take_request(|_| Ok((proposal.clone(), proposal.clone())), &|| true)
            .is_err()
    );
    assert!(!s.queued());
    assert_eq!(s.state().unwrap()["refused"], name);
}

#[test]
fn backupdesk_technician_and_admin_do_not_share_files_or_restore_requests() {
    use glpi_pilot::permissions::Profile;
    let tmp = Temp::new();
    let mut admin = tmp.open();
    let mut review = None;
    let prefs = settings("A");
    let name = request(
        &mut admin,
        &mut review,
        &prefs,
        1,
        "backup.create",
        &json!({}),
    )
    .unwrap()["state"]["copies"][0]["name"]
        .clone();
    let args = json!({"name":name,"confirmed":true});
    request(&mut admin, &mut review, &prefs, 1, "backup.preview", &args).unwrap();
    request(&mut admin, &mut review, &prefs, 1, "backup.settings", &args).unwrap();
    let path = admin.directory();
    assert!(admin.queued());
    drop(admin);
    let mut tech = technician(&tmp);
    assert_ne!(tech.directory(), path);
    assert!(!tech.queued());
    assert_eq!(tech.state().unwrap()["copies"], json!([]));
    assert_eq!(
        request(&mut tech, &mut review, &prefs, 1, "backup.preview", &args),
        Err(ABSENT)
    );
    let after = std::cell::Cell::new(true);
    let result = tech.request(
        Session {
            review: &mut review,
            epoch: 7,
            revision: 1,
            current: &prefs,
        },
        "backup.create",
        &json!({}),
        |_| {
            after.set(false);
            true
        },
        || after.get(),
    );
    assert_eq!(result, Err(STALE));
    assert_eq!(tech.state().unwrap()["copies"], json!([]));
    let copy = request(
        &mut tech,
        &mut review,
        &prefs,
        1,
        "backup.create",
        &json!({}),
    )
    .unwrap();
    let tech_name = &copy["state"]["copies"][0]["name"];
    assert_ne!(tech_name, &name);
    let own = json!({"name":tech_name,"confirmed":true});
    request(&mut tech, &mut review, &prefs, 1, "backup.preview", &own).unwrap();
    request(&mut tech, &mut review, &prefs, 1, "backup.settings", &own).unwrap();
    assert!(tech.queued());
    drop(tech);
    // A narrowed administrator and a fixed technician have different
    // Windows assignments even if their current UI audience is identical.
    let profile = Profile::from_assignment(Some((ADMIN, Role::Tech, false)), None);
    let other = Shelf::technician(
        Store::open(&tmp.0, HOME, profile.active()).unwrap(),
        profile,
    )
    .unwrap();
    assert!(other.listed().unwrap().is_empty());
    assert!(!other.queued());
    drop(other);
    let denied = Profile::from_assignment(None, Some("tech"));
    assert!(Shelf::technician(Store::open(&tmp.0, HOME, Role::Tech).unwrap(), denied).is_err());
    let mut admin = tmp.open();
    assert!(admin.queued());
    assert_eq!(admin.state().unwrap()["requested"], name);
    assert_eq!(
        request(&mut admin, &mut review, &prefs, 1, "backup.preview", &own),
        Err(ABSENT)
    );
    drop(admin);
    let tech = technician(&tmp);
    assert_eq!(&tech.state().unwrap()["requested"], tech_name);
    assert!(tech.store.archive_files().unwrap().is_empty());
}
