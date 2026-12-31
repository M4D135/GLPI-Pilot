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
    let (mut calls, mut refusals) = (0, 0);
    // Each implementation serializes its own rules before hashing them.
    // Check the correspondence in both directions, including reused sources.
    let mut forward = HashMap::new();
    let mut reverse = HashMap::new();
    for case in cases()["cases"].as_array().unwrap() {
        let (file, settings, source) = setup(case);
        let mut work = input(case, &file, &settings);
        let mut session = Session::default();
        let mut serial = 0;
        for (i, c) in case["calls"].as_array().unwrap().iter().enumerate() {
            calls += 1;
            work.role = match c["role"].as_str().unwrap() {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                _ => Role::User,
            };
            let ctx = Context {
                work: &work,
                source: &source,
                zone: "",
                order: "",
                lookup: &|_| Ok(None),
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
    assert_eq!((calls, refusals), (52, 26));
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
