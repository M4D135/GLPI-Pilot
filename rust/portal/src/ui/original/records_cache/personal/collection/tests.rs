use super::*;

fn cases() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/scopeplanner-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> (LocalFileState, Value, Value) {
    let list = List::from_snapshot(
        serde_json::from_value(case["headers"].clone()).unwrap(),
        serde_json::from_value(case["rows"].clone()).unwrap(),
    )
    .unwrap();
    let mut file = LocalFileState::new("GLPI inventaire fictif".into(), list, false);
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["columnMappings"]}))
            .unwrap();
    if case["mode"] != "local" {
        file.browser = Some("https://scopes.invalid/glpi/".into())
    }
    file.loaded_at = case["extractedAt"].as_str().unwrap().into();
    let settings = json!({"portalUrl":case["sourceUrl"]});
    let source = json!({"sourceUrl":case["sourceUrl"],"complete":case["complete"],"expectedTotal":case["expectedTotal"],
        "provenance":{"requestedUrl":case["sourceUrl"],"scopeFingerprint":case["scopeFingerprint"],
        "sourceKind":case["sourceKind"],"searchVerified":true,"scopeVerified":case["scopeVerified"],"runId":case["runId"]}});
    (file, settings, source)
}
fn input<'a>(case: &Value, file: &'a LocalFileState, settings: &'a Value) -> Work<'a> {
    Work {
        role: Role::Tech,
        settings,
        auto_read: false,
        revision: case["revision"].as_u64().unwrap(),
        file: (case["mode"] != "missing").then_some(file),
        identity: "",
        now: instant(&case["extractedAt"]).unwrap(),
    }
}
fn digest(v: &Value) -> String {
    let s = v.as_str().unwrap();
    assert!(s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit()));
    s.into()
}

#[test]
fn scopeplanner_640_replays_52_calls_and_checks_consistent_distinct_fingerprints() {
    assert_eq!(replay(&cases(), None), (52, 26));
}

fn replay(
    reference: &Value,
    journal: Option<(&crate::library::Library, &crate::library::capture::Context)>,
) -> (usize, usize) {
    let (mut calls, mut refusals) = (0, 0);
    // Each implementation serializes its own rules before hashing them.
    // Check the correspondence in both directions, including reused sources.
    let mut forward = HashMap::new();
    let mut reverse = HashMap::new();
    for case in reference["cases"].as_array().unwrap() {
        let (file, settings, source) = setup(case);
        let mut other = settings.clone();
        other["activeSourceId"] = json!("second-source");
        let mut work = input(case, &file, &settings);
        let mut session = Session::default();
        let mut serial = 0;
        for (i, c) in case["calls"].as_array().unwrap().iter().enumerate() {
            calls += 1;
            work.settings = if c["otherSource"] == true {
                &other
            } else {
                &settings
            };
            work.role = match c["role"].as_str().unwrap() {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                _ => Role::User,
            };
            let deferred = journal.filter(|_| c["name"] == "preview").map(|(db, ctx)| {
                db.journal(work.role, &|| Ok(()))
                    .unwrap()
                    .deferrals(ctx)
                    .unwrap()
            });
            let ctx = Context {
                work: &work,
                source: &source,
                zone: "",
                order: "",
                lookup: &|id| journal.map_or(Ok(None), |(db, _)| db.inventory_copy(id)),
                deferred: deferred.as_ref(),
                saved: None,
            };
            let op = format!("library.collection.{}", c["name"].as_str().unwrap());
            let tag = format!("{} {i} {op}", case["mode"]);
            let r = session.request(&ctx, &op, &c["input"], || {
                serial += 1;
                Ok(format!("{serial:032x}"))
            });
            if c["error"] != "" {
                refusals += 1;
                assert_eq!(json!(r.unwrap_err()), c["error"], "{tag}");
                continue;
            }
            let mut found = r.unwrap_or_else(|e| panic!("{tag} {e}"));
            for p in [
                "/catalog/sourceFingerprint",
                "/inventory/sourceFingerprint",
                "/inventory/scopeFingerprint",
            ] {
                if let Some(expected) = c["result"].pointer(p) {
                    let actual = found.pointer_mut(p).unwrap();
                    let key = digest(expected);
                    let val = digest(actual);
                    assert_eq!(
                        forward.entry(key.clone()).or_insert_with(|| val.clone()),
                        &val,
                        "{tag} {p}"
                    );
                    assert_eq!(
                        reverse.entry(val).or_insert_with(|| key.clone()),
                        &key,
                        "{tag} {p}"
                    );
                    *actual = expected.clone();
                }
            }
            assert_eq!(found, c["result"], "{tag}");
        }
    }
    (calls, refusals)
}

#[test]
fn collection_queues_invalidate_on_source_or_revision_change_and_exclude_disputed_ids() {
    let case = &cases()["cases"][0];
    let (file, settings, mut source) = setup(case);
    let mut work = input(case, &file, &settings);
    let mut session = Session::default();
    let ids = std::cell::RefCell::new(BTreeSet::new());
    let lookup = |s: &str| {
        assert!(ids.borrow_mut().insert(s.to_owned()));
        Ok(None)
    };
    let args = json!({"scope":{"enabled":true}});
    let token = "d".repeat(32);
    let page = json!({"previewToken":token});
    let preview = |s: &mut Session, w: &Work<'_>, src: &Value| {
        let ctx = Context {
            work: w,
            source: src,
            zone: "",
            order: "",
            lookup: &lookup,
            deferred: None,
            saved: None,
        };
        s.request(&ctx, "library.collection.preview", &args, || {
            Ok(token.clone())
        })
        .unwrap()
    };
    let queues = |s: &Session, w: &Work<'_>, src: &Value| {
        let ctx = Context {
            work: w,
            source: src,
            zone: "",
            order: "",
            lookup: &|_| panic!(),
            deferred: None,
            saved: None,
        };
        s.queues(&ctx, &page)
    };
    assert_eq!(preview(&mut session, &work, &source)["queueCount"], 8);
    assert_eq!(
        *ids.borrow(),
        ["12", "42", "7", "9"]
            .map(String::from)
            .into_iter()
            .collect()
    );
    assert!(queues(&session, &work, &source).is_ok());
    work.revision += 1;
    assert_eq!(queues(&session, &work, &source), Err(STALE));
    work.revision -= 1;
    source["provenance"]["runId"] = json!("9".repeat(32));
    assert_eq!(queues(&session, &work, &source), Err(STALE));
}

#[test]
fn scope_team_choices_are_derived_only_from_configured_group_rules() {
    let case = &cases()["cases"][0];
    let (file, mut settings, source) = setup(case);
    settings["dashboard"] = json!({"business":{"weatherRules":[
        {"id":"a","label":"Paris","kind":"team","values":["Centre","Appui"]},
        {"id":"b","label":"Autre","kind":"category","values":["Autre"]},
        {"id":"c","label":"Vide","kind":"team","values":[]}
    ]}});
    let work = input(case, &file, &settings);
    let ctx = Context {
        work: &work,
        source: &source,
        zone: "",
        order: "",
        lookup: &|_| panic!(),
        deferred: None,
        saved: None,
    };
    let result = Session::default()
        .request(&ctx, "library.collection.scope", &json!({}), || panic!())
        .unwrap();
    assert_eq!(
        result["teams"],
        json!([{"key":"team:a","label":"Paris","groups":["Centre","Appui"]}])
    );
}

#[test]
fn captureledger_selection_is_bound_to_original_identity_revision_and_scope() {
    let case = &cases()["cases"][0];
    let (file, settings, source) = setup(case);
    let work = input(case, &file, &settings);
    let mut session = Session::default();
    let ctx = Context {
        work: &work,
        source: &source,
        zone: "Romance Standard Time",
        order: "DMY",
        lookup: &|_| Ok(None),
        deferred: None,
        saved: None,
    };
    let args = json!({"mode":"all","scope":{"enabled":true},"previewToken":"p"});
    assert!(session.take_selection(&ctx, &args).is_err());
    session
        .request(&ctx, "library.collection.preview", &args, || Ok("p".into()))
        .unwrap();
    let mut changed = args.clone();
    changed["scope"]["text"] = json!("Autre périmètre");
    assert!(session.take_selection(&ctx, &changed).is_err());
    let mut global = args.clone();
    global["scope"]["enabled"] = json!(false);
    global["confirmedGlobal"] = json!(true);
    assert!(session.take_selection(&ctx, &global).is_err());
    let mut changed = args.clone();
    changed["ids"] = json!(["100"]);
    assert!(session.take_selection(&ctx, &changed).is_err());
    let selection = session.take_selection(&ctx, &args).unwrap();
    assert_eq!(
        selection.ids.unwrap(),
        ["12", "42", "7", "9"]
            .map(String::from)
            .into_iter()
            .collect()
    );
    assert!(session.take_selection(&ctx, &args).is_err());
}

#[test]
fn queues_apply_deferrals_exclusions_reasons_and_pass_weight() {
    use crate::library::capture::Deferral;
    let case = &cases()["cases"][0];
    let (file, settings, source) = setup(case);
    let work = input(case, &file, &settings);
    let mut deferred = std::collections::BTreeMap::new();
    deferred.insert(
        "42".to_string(),
        Deferral {
            reason: "access-denied".into(),
            excluded: true,
            passes: 1,
        },
    );
    deferred.insert(
        "7".to_string(),
        Deferral {
            reason: "read-timeout".into(),
            excluded: false,
            passes: 1,
        },
    );
    deferred.insert(
        "9".to_string(),
        Deferral {
            reason: "no-longer-visible".into(),
            excluded: true,
            passes: 2,
        },
    );
    let ctx = Context {
        work: &work,
        source: &source,
        zone: "",
        order: "",
        lookup: &|_| Ok(None),
        deferred: Some(&deferred),
        saved: None,
    };
    let mut session = Session::default();
    session
        .request(
            &ctx,
            "library.collection.preview",
            &json!({"scope":{"enabled":true}}),
            || Ok("d".repeat(32)),
        )
        .unwrap();
    let queues = session
        .queues(&ctx, &json!({"previewToken":"d".repeat(32)}))
        .unwrap();
    let rows = queues["rows"].as_array().unwrap();
    let support = rows
        .iter()
        .find(|r| r["dimension"] == "Équipe" && r["label"] == "Support")
        .expect("Support queue");
    assert_eq!(support["excluded"], 1);
    assert_eq!(
        support["reasons"],
        json!({"Le délai de lecture a été dépassé. La fiche pourra être relue.":1,"Lecture refusée par le serveur. Seule une nouvelle lecture explicite peut lever cette exclusion.":1})
    );
    assert_eq!(support["count"], 2);
    // Candidates of the Support queue: 42 excluded, 7 and 12 present.
    let support_index = rows
        .iter()
        .position(|r| r["dimension"] == "Équipe" && r["label"] == "Support")
        .unwrap();
    let candidates = session
        .queues(
            &ctx,
            &json!({"previewToken":"d".repeat(32),"index":support_index}),
        )
        .unwrap()["candidates"]
        .as_array()
        .unwrap()
        .iter()
        .map(|v| v.as_str().unwrap().to_owned())
        .collect::<Vec<_>>();
    assert!(candidates.contains(&"7".to_string()));
    assert!(candidates.contains(&"12".to_string()));
    assert!(!candidates.contains(&"42".to_string()));
}

#[test]
fn collectionplanner_640_replays_two_passes_across_reopen_and_source_change() {
    use crate::document::{Doc, IndexRow};
    use crate::library::{Library, capture};
    struct Temp(std::path::PathBuf);
    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    let reference: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/collectionplanner-session.json"
    ))
    .unwrap();
    let tmp = Temp(std::env::temp_dir().join(format!("glpi-planner-{}", team::guid().unwrap())));
    std::fs::create_dir(&tmp.0).unwrap();
    let ctx = capture::Context {
        installation: "https://scopes.invalid/glpi".into(),
        fingerprint: "a".repeat(64),
        reader_signature: "glpi-browser-library-v4-confirmed".into(),
    };
    let open = || Library::open(&tmp.0, &ctx.installation, Role::Tech).unwrap();
    let passes = reference["passes"].as_array().unwrap();
    assert_eq!(passes.len(), 2);
    for pass in passes {
        let db = open();
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let owner = j.begin(&ctx, "all", "", None, false).unwrap();
        let issues = pass.as_array().unwrap();
        let docs: Vec<_> = issues
            .iter()
            .map(|issue| {
                let id = issue["id"].as_str().unwrap();
                let title = format!("Fiche {id}");
                Doc::from_index(
                    &ctx.installation,
                    &ctx.reader_signature,
                    IndexRow {
                        id: id.parse().unwrap(),
                        headers: &["ID".into(), "Titre".into()],
                        cells: &[id.into(), title.clone()],
                        title: &title,
                        status: "Nouveau",
                        category: "",
                        modified: "",
                        reliable: None,
                    },
                )
                .unwrap()
            })
            .collect();
        j.index(
            &owner,
            capture::update::Index {
                installation: &ctx.installation,
                scope: "entity-synthetic",
                label: "Équipe locale fictive",
                all_statuses: true,
                seeds: &docs,
                limitations: &[],
                selection: None,
            },
        )
        .unwrap();
        for (doc, issue) in docs.iter().zip(issues) {
            j.failure(&owner, &doc.key, issue["reason"].as_str().unwrap())
                .unwrap();
        }
        j.verified(&owner, true, true).unwrap();
        j.finish(&owner, "completed", &[]).unwrap();
    }
    let db = open();
    let deferred = db
        .journal(Role::Tech, &|| Ok(()))
        .unwrap()
        .deferrals(&ctx)
        .unwrap();
    assert!(deferred["42"].excluded);
    assert_eq!(deferred["42"].reason, "access-denied");
    assert_eq!(deferred["7"].passes, 2);
    assert_eq!(replay(&reference, Some((&db, &ctx))), (24, 5));
}

mod resume;
