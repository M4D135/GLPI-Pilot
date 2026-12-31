use super::*;
use std::fs;
const SITE: &str = "https://fixture.example/glpi";
const HOME: &str = "https://fixture.example/glpi/";
const TECH: Role = Role::Tech;
fn root() -> PathBuf {
    std::env::temp_dir().join(format!("glpi-sharing-{}", team::guid().unwrap()))
}
fn save(s: &Settings, base: &Path) -> Result<()> {
    s.save(base, SITE, TECH, &Settings::default(), || Ok(()))
}
fn shared(dir: &Path) -> Settings {
    team::make_local(dir).unwrap();
    team::Cache::default()
        .exchange(dir, true, false, || Role::Admin)
        .unwrap();
    Settings::parse(
        &json!({"syncMode":"folder","sharedFolder":dir,"intervalMinutes":10,"autoSync":true}),
    )
    .unwrap()
}

#[test]
fn encrypted_settings_are_scoped_validated_and_skip_unknown_secrets() {
    let base = root();
    let local = base.join("selected");
    team::make_local(&local).unwrap();
    let args = json!({"syncMode":"postgres","localFolder":local,"host":"server.invalid","database":"test","username":"tech","sourceTimeZone":"Europe/Paris","sourceDateOrder":"dmy","password":"ignored-field","rememberPassword":true});
    for (field, bad) in [
        ("port", json!(0)),
        ("port", json!(65536)),
        ("intervalMinutes", json!(1441)),
        ("displayName", json!("a\nb")),
        ("syncMode", json!("unknown")),
        ("tlsMode", json!("Disable")),
        ("host", json!("not;a;host")),
        ("sourceTimeZone", json!("Unknown/Zone")),
        ("sourceDateOrder", json!("abc")),
    ] {
        let mut v = args.clone();
        v[field] = bad;
        assert!(Settings::parse(&v).is_err(), "{field}");
    }
    let s = Settings::parse(&args).unwrap();
    assert!(
        s.save(&base, SITE, Role::User, &Settings::default(), || Ok(()))
            .is_err()
    );
    assert!(
        s.save(&base, SITE, TECH, &Settings::default(), || Err("cancel"))
            .is_err()
    );
    assert!(!path(&base, SITE).exists());
    save(&s, &base).unwrap();
    assert_eq!(save(&s, &base), Err(CHANGED));
    assert!(Settings::load(&base, SITE, Role::User).is_err());
    let saved = Settings::load(&base, SITE, TECH).unwrap();
    assert!(saved == s);
    let public = saved.public(true).unwrap();
    assert_eq!(public["hasPassword"], true);
    assert!(public.get("password").is_none());
    assert!(public.get("rememberPassword").is_none());
    assert!(saved.test(None, || TECH).is_err());
    let raw = team::read(&path(&base, SITE), 65536).unwrap();
    assert!(!String::from_utf8_lossy(&raw).contains("server.invalid"));
    let plain: Value = workspace::unseal(&raw).unwrap();
    assert!(!plain.to_string().contains("ignored-field"));
    let other = path(&base, "https://other.invalid");
    team::make_local(other.parent().unwrap()).unwrap();
    team::write(&other, &raw, false).unwrap();
    assert!(Settings::load(&base, "https://other.invalid", TECH).is_err());
    let lib = Library::open(&base, SITE, TECH).unwrap();
    assert!(lib.directory.starts_with(local));
    assert!(lib.directory.join("tickets.redb").is_file());
    drop(lib);
    fs::remove_dir_all(base).unwrap();
}

#[test]
fn sync_exchanges_tickets_and_meetings_without_replay_or_silent_rebinding() {
    let base = root();
    let folder = base.join("shared");
    let prefs = shared(&folder);
    assert_eq!(prefs.test(None, || TECH).unwrap()["success"], true);
    let a = base.join("A");
    let b = base.join("B");
    let sync = |p: &Path| prefs.sync(p, SITE, TECH, None, || TECH);
    for home in [&a, &b] {
        save(&prefs, home).unwrap();
        sync(home).unwrap();
    }
    let doc = crate::document::sample();
    {
        let lib = Library::open(&a, SITE, TECH).unwrap();
        lib.stage(&doc, || TECH).unwrap();
        let mut store = workspace::Store::open(&a, HOME, TECH).unwrap();
        store.cache().unwrap().meeting(16,"Visite réseau\n2027-01-05T09:00;2027-01-05T10:00;Europe/Paris;tech;;;planned;weekly;1;3;2;\nNote publique").unwrap();
        store.save(TECH, false).unwrap();
    }
    assert!(prefs.sync(&a, SITE, TECH, None, || Role::User).is_err());
    // One ticket and one visit leave the two queues. Reading the registers
    // back counts both documents, as the 6.4 label does.
    let first = sync(&a).unwrap();
    assert_eq!(first["sent"], 1);
    assert_eq!(first["exchanged"], json!({"sent":2,"received":2}));
    let again = sync(&a).unwrap();
    assert_eq!(again["sent"], 0);
    assert_eq!(again["exchanged"], json!({"sent":0,"received":0}));
    assert_eq!(
        sync(&b).unwrap()["exchanged"],
        json!({"sent":0,"received":2})
    );
    {
        let lib = Library::open(&b, SITE, TECH).unwrap();
        assert_eq!(
            lib.latest(&doc.seed.ticket.id).unwrap().content_hash,
            doc.content_hash
        );
        let mut store = workspace::Store::open(&b, HOME, TECH).unwrap();
        assert_eq!(store.cache().unwrap().items.len(), 1);
    }
    fs::rename(&folder, base.join("previous")).unwrap();
    shared(&folder);
    assert_eq!(sync(&a), Err(OTHER));
    fs::remove_dir_all(base).unwrap();
}

#[test]
fn shared_append_before_local_ack_resumes_once_with_the_same_mutation() {
    let base = root();
    let folder = base.join("shared");
    let prefs = shared(&folder);
    let home = base.join("A");
    save(&prefs, &home).unwrap();
    let sync = || prefs.sync(&home, SITE, TECH, None, || TECH);
    sync().unwrap();
    let mutation = {
        let lib = Library::open(&home, SITE, TECH).unwrap();
        lib.stage(&crate::document::sample(), || TECH).unwrap();
        lib.pending("42").unwrap().id
    };
    let journal = folder.join("GLPI-Pilot-Shared").join("tickets");
    let first = journal.join("00000000000000000001.json");
    // Simulate loss of authorization after the external write but before
    // the local transaction can record its receipt.
    assert!(
        prefs
            .sync(&home, SITE, TECH, None, || if first.is_file() {
                Role::User
            } else {
                TECH
            })
            .is_err()
    );
    let bytes = team::read(&first, 16 * 1024 * 1024).unwrap();
    assert_eq!(
        Library::open(&home, SITE, TECH)
            .unwrap()
            .pending("42")
            .unwrap()
            .id,
        mutation
    );
    assert_eq!(sync().unwrap()["pendingTickets"], 0);
    assert_eq!(sync().unwrap()["sent"], 0);
    assert_eq!(team::read(&first, 16 * 1024 * 1024).unwrap(), bytes);
    assert!(!journal.join("00000000000000000002.json").exists());
    assert!(
        Library::open(&home, SITE, TECH)
            .unwrap()
            .latest("42")
            .is_ok()
    );
    fs::remove_dir_all(base).unwrap();
}

#[test]
fn sync_timing_survives_reopen_and_never_crosses_replicas() {
    let base = root();
    let dir = base.join("local");
    let prefs = shared(&base.join("shared"));
    save(&prefs, &dir).unwrap();
    let open = || workspace::Store::open(&dir, HOME, TECH).unwrap();
    let next = Some("2030-01-01T10:00:00Z".to_owned());
    let show = |p: &Settings, who: Role| p.timing(&dir, SITE, &open(), who, next.clone());
    assert!(show(&prefs, TECH)["lastSuccess"].is_null());
    let result = prefs.sync(&dir, SITE, TECH, None, || TECH).unwrap();
    assert_eq!(result["success"], true);
    // Nothing was queued: the first exchange only reads the new register.
    assert_eq!(result["exchanged"]["sent"], 0);
    assert_eq!(Outcome::of(Err(crate::team::IO)), Outcome::Unreachable);
    assert_eq!(Outcome::of(Err(OTHER)), Outcome::Unreadable);
    let mut shown = json!({});
    Outcome::of(Ok(
        &json!({"exchanged":{"sent":3,"received":4},"pendingTickets":1,"pendingTeam":1}),
    ))
    .show(false, &mut shown);
    assert_eq!(
        shown["label"],
        "Synchronisé · 3 envois, 4 réceptions · 2 en attente"
    );
    Outcome::Interrupted.show(true, &mut shown);
    assert_eq!(shown["state"], "paused");
    Outcome::Unreachable.show(true, &mut shown);
    assert_eq!(
        shown["label"],
        "Central indisponible · modifications conservées localement"
    );
    let status = show(&prefs, TECH);
    assert_eq!(status["state"], "idle");
    assert_eq!(status["nextSync"], json!(next));
    let good = status["lastSuccess"].as_str().unwrap();
    assert!(chrono::DateTime::parse_from_rfc3339(good).is_ok());
    let file = dir.join(hash(SITE)).join("sharing-success.v1");
    let before = fs::read(&file).unwrap();
    assert!(!before.windows(good.len()).any(|b| b == good.as_bytes()));
    assert!(prefs.sync(&dir, SITE, TECH, None, || Role::User).is_err());
    assert_eq!(before, fs::read(&file).unwrap());
    assert_eq!(show(&prefs, TECH), status);
    for hidden in [
        show(&prefs, Role::User),
        show(&shared(&base.join("other")), TECH),
    ] {
        assert!(hidden["lastSuccess"].is_null() && hidden["nextSync"].is_null());
    }
    let mut manual = prefs.clone();
    manual.auto_sync = false;
    assert!(show(&manual, TECH)["nextSync"].is_null());
    assert_eq!(show(&manual, TECH)["lastSuccess"], good);
    assert!(prefs.timing(&dir, SITE, &open(), TECH, None)["nextSync"].is_null());
    fs::write(&file, b"broken").unwrap();
    assert_eq!(show(&prefs, TECH)["state"], "attention");
    assert!(show(&prefs, TECH)["lastSuccess"].is_null());
    assert_eq!(fs::read(&file).unwrap(), b"broken");
    fs::remove_dir_all(&base).unwrap();
}

#[test]
fn exchangedesk_640_library_state_after_success_unavailable_and_damaged_share() {
    let cases: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/exchangedesk-session.json"
    )))
    .unwrap();
    let base = root();
    let mut prefs = shared(&base.join("shared"));
    prefs.auto_sync = false;
    let visits = cases["visits"].as_array().unwrap();
    assert_eq!(visits.len(), 12);
    let (mut outcome, mut counts, mut seen) = (None, (0, 0), 0);
    for c in visits {
        let phase = c["phase"].as_str().unwrap();
        if c["op"] == "library.sync" {
            // A request cancelled before its admission exchanged nothing.
            if c["cancelled"] == true {
                continue;
            }
            let next = if c["failed"] == true {
                Outcome::of(Err(if phase == "unavailable" {
                    team::IO
                } else {
                    team::INVALID
                }))
            } else {
                let n = if phase == "sent" { 2 } else { 1 };
                counts = (n, n);
                Outcome::of(Ok(&json!({"exchanged":{"sent":n,"received":n}})))
            };
            outcome = Some(next);
            continue;
        }
        let last = outcome
            .is_some()
            .then(|| "2026-01-02T10:00:00+00:00".to_owned());
        let timing = exchange_clock(true, false, last, None);
        let shown = outcome.as_ref().map(|outcome| Shown {
            outcome,
            counts,
            at: "2026-01-02T10:00:05Z",
        });
        let count = |key: &str| c["sync"][key].as_u64().unwrap();
        let mut view = prefs.exchange_state(
            &timing,
            shown,
            count("pendingTickets"),
            count("pendingContributions"),
        );
        // The reference keeps only the presence of the attempt time and of
        // the parser detail of a damaged register.
        if !view["lastAttempt"].is_null() {
            view["lastAttempt"] = json!("@time");
        }
        if view["state"] == "attention" && view["lastError"] != "" {
            view["lastError"] = json!("@detail");
        }
        assert_eq!(view, c["sync"], "{phase}");
        seen += 1;
    }
    assert_eq!(seen, 7);
    let local =
        Settings::default().exchange_state(&exchange_clock(false, false, None, None), None, 3, 0);
    assert_eq!(local["state"], "local");
    assert_eq!(local["label"], "Données enregistrées sur ce poste");
    assert_eq!(local["pending"], 3);
    fs::remove_dir_all(&base).unwrap();
}
