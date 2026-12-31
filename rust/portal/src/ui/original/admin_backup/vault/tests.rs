use super::*;
const HOME: &str = "https://backups.invalid/glpi/";

#[test]
fn backupdesk_profile_gate_and_events() {
    let oracle: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/backupdesk-session.json"
    ))
    .unwrap();
    let mut users = 0;
    let mut admin = 0;
    let mut tech = 0;
    let mut events = 0;
    for c in oracle["calls"].as_array().unwrap() {
        match c["role"].as_str().unwrap() {
            "user" => {
                users += 1;
                assert_eq!(c["error"], access(Role::User, false).unwrap_err());
            }
            "tech" => {
                tech += 1;
                assert!(access(Role::Tech, false).is_ok());
            }
            "admin" => {
                admin += 1;
                assert!(access(ADMIN, false).is_ok());
            }
            other => panic!("role {other}"),
        }
        let mut emitted = vec![];
        if let Some(n) = c["answer"]["restored"].as_u64() {
            assert_eq!(c["command"], "restore");
            emitted.extend(
                notifications(n)
                    .into_iter()
                    .map(|(name, data)| json!({"name":name,"data":data})),
            );
            events += 1;
        }
        assert_eq!(json!(emitted), c["events"]);
    }
    assert_eq!((admin, users, tech, events), (38, 10, 5, 3));
    assert_eq!(access(ADMIN, true), Err(ERR_DEMO_BACKUP));
    assert_eq!(access(Role::Tech, true), Err(ERR_DEMO_BACKUP));
}
fn document(site: &Site, text: &str) -> Value {
    let id = 48;
    let key = crate::hash(format!("{}front/ticket.form.php\n{id}", site.home()));
    let mut row = personal::ticket(
        &json!({"id":id.to_string(),"url":site.ticket(id),"key":key,"title":"Non exporté"}),
    );
    row["notes"] = json!(text);
    row["followupDraft"] = json!("Brouillon privé hors copie");
    let mut document = personal::fresh();
    document["tickets"] = json!([row]);
    document
}
#[test]
fn backupdesk_private_projection_rejects_mismatched_ticket_or_settings() {
    let site = Site::parse(HOME).unwrap();
    let mut document = document(&site, "Confidentiel");
    let saved = notes(&document, &site).unwrap();
    assert_eq!(saved.values().next().unwrap(), "Confidentiel");
    let body = serde_json::to_string(&saved).unwrap();
    for field in [HOME, "Brouillon privé", "Non exporté"] {
        assert!(!body.contains(field));
    }
    let other = Site::parse("https://backups.invalid/autre/").unwrap();
    assert_eq!(notes(&document, &other), Err(SCOPE));
    assert_eq!(update_notes(&personal::fresh(), &site, &saved), Err(SCOPE));
    document["tickets"][0]["notes"] = json!("🧭".repeat(4001));
    assert!(notes(&document, &site).is_err());
    document["tickets"][0]["notes"] = json!("");
    document["tickets"][0]["key"] = json!(crate::hash("invalid"));
    assert!(notes(&document, &site).is_err());
    let mut settings = preferences::defaults();
    settings["portalUrl"] = json!(HOME);
    let mut payload = projection(&settings).unwrap();
    assert!(payload["settings"].get("portalUrl").is_none());
    payload["settings"]["portalUrl"] = json!("https://other.invalid/");
    assert!(checked_profile(&settings, &payload).is_err());
}
#[test]
fn backupdesk_restart_encrypted_settings_and_personal_write_compensation() {
    restart(ADMIN);
    restart(Role::Tech);
}
fn restart(role: Role) {
    let base = std::env::temp_dir().join(format!("glpi-bk-{}", &team::guid().unwrap()[..16]));
    fs::create_dir(&base).unwrap();
    let site = Site::parse(HOME).unwrap();
    let profile = Profile::from_assignment(Some((role, role, false)), None);
    let mut settings = preferences::defaults();
    settings["portalUrl"] = json!(HOME);
    let mut source = settings.clone();
    source["sitePatchAppliedHash"] = json!("a".repeat(64));
    let old = document(&site, "État en cours");
    let wanted = document(&site, "Note sauvegardée");
    let original = Preferences {
        pilot: Some(projection(&source).unwrap()),
        notes: notes(&wanted, &site).unwrap(),
    };
    let mut shelf = open(&base, &site, profile).unwrap();
    let blank = shelf.store.private_records(role, personal::fresh).unwrap();
    shelf
        .store
        .save_private_records(role, &blank, old.clone(), || Ok(()))
        .unwrap();
    let mut review = None;
    let current = capture(&shelf.store, role, &site, &settings, true).unwrap();
    let call = |s: &mut Shelf, review: &mut Option<_>, p: &Preferences, op: &str, a: &Value| {
        s.request(
            Session {
                review,
                current: p,
                epoch: 1,
                revision: 1,
            },
            op,
            a,
            |_| true,
            || true,
        )
        .unwrap()
    };
    let copy = call(
        &mut shelf,
        &mut review,
        &original,
        "backup.create",
        &json!({}),
    );
    let name = &copy["state"]["copies"][0]["name"];
    let args = json!({"name":name,"confirmed":true});
    for succeed in [false, true] {
        let preview = call(&mut shelf, &mut review, &current, "backup.preview", &args);
        assert_eq!(preview["hasSettings"], true);
        assert_eq!(preview["hasWorkspace"], false);
        call(&mut shelf, &mut review, &current, "backup.settings", &args);
        assert_eq!(
            shelf
                .store
                .private_records(role, personal::fresh)
                .unwrap()
                .document,
            old
        );
        drop(shelf);
        let mut other = open(
            &base,
            &Site::parse("https://backups.invalid/other/").unwrap(),
            profile,
        )
        .unwrap();
        assert!(!other.queued());
        assert!(
            other
                .request(
                    Session {
                        review: &mut None,
                        epoch: 1,
                        revision: 1,
                        current: &current
                    },
                    "backup.preview",
                    &args,
                    |_| true,
                    || true
                )
                .is_err()
        );
        drop(other);
        shelf = open(&base, &site, profile).unwrap();
        let prefs = shelf
            .take_request(
                |store| {
                    let now = capture(store, role, &site, &settings, true)?;
                    Ok((now.clone(), now))
                },
                &|| true,
            )
            .unwrap()
            .unwrap();
        let path = base.join("pilot-test.v1");
        let result = apply(
            &shelf.store,
            role,
            &site,
            &settings,
            prefs,
            &|| true,
            |next| {
                assert_eq!(next["portalUrl"], HOME);
                if !succeed {
                    return Err("écriture refusée");
                }
                team::write(&path, &pilot::snapshot(next)?, false)
            },
        );
        let saved = shelf.store.private_records(role, personal::fresh).unwrap();
        if succeed {
            result.unwrap();
            shelf.applied(&|| true).unwrap();
            assert_eq!(saved.document, wanted);
            let restored =
                pilot::restore(&settings, &team::read(&path, 8 * 1024 * 1024).unwrap()).unwrap();
            assert_eq!(
                restored["sitePatchAppliedHash"],
                source["sitePatchAppliedHash"]
            );
        } else {
            assert_eq!(result, Err("écriture refusée"));
            assert!(!path.exists());
            assert_eq!(saved.document, old);
            assert!(!shelf.queued());
            let state = call(&mut shelf, &mut review, &current, "backup.list", &json!({}));
            assert_eq!(&state["refused"], name);
            assert_eq!(state["copies"].as_array().unwrap().len(), 2);
        }
    }
    drop(shelf);
    let mut reopened = open(&base, &site, profile).unwrap();
    assert_eq!(
        reopened
            .store
            .private_records(role, personal::fresh)
            .unwrap()
            .document,
        wanted
    );
    assert!(!reopened.queued());
    let state = call(
        &mut reopened,
        &mut review,
        &current,
        "backup.list",
        &json!({}),
    );
    assert_eq!(state["refused"], "");
    drop(reopened);
    fs::remove_dir_all(&base).unwrap();
}
