//! Windows reference uses one private outbox and a local in-memory replica.
//! Replay it through the editable Rust agenda, reopening the store at each step.
use super::*;

fn trace() -> Value {
    serde_json::from_str(
        include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/calendarroles-session.json"
        ))
        .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

#[test]
fn calendar_roles_640_effects_revisions_events_and_confirmations() {
    let source = trace();
    let mut bench = Bench::new();
    bench.zone = source["zone"].as_str().unwrap().into();
    let calls = source["calls"].as_array().unwrap();
    let mut aliases = BTreeMap::<String, String>::new();
    let mut saved = json!([]);
    let mut counts = (0, 0, 0, 0, 0, 0, 0);
    for (i, c) in calls.iter().enumerate() {
        let op = c["op"].as_str().unwrap();
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        match op {
            "preview" => counts.0 += 1,
            "save" => counts.1 += 1,
            "shift" => counts.2 += 1,
            "sync" => counts.3 += 1,
            "item" | "resource.save" => (),
            _ => panic!(),
        }
        let mut a = c["input"].clone();
        if let Some(raw) = a["token"].as_str().and_then(|k| aliases.get(k)) {
            a["token"] = json!(raw);
        }
        assert_eq!(c["revision"], bench.revision, "before {i}");
        let before = serde_json::to_value(bench.file.open().calendar_cache().0).unwrap();
        match bench.call(op, &a, role) {
            Ok(mut actual) => {
                assert_eq!(c["error"], "", "case {i} {op}");
                if let Some(alias) = c["remember"].as_str() {
                    let field = if actual["undoToken"].is_null() {
                        "token"
                    } else {
                        "undoToken"
                    };
                    let raw = actual[field].as_str().unwrap();
                    assert!(team::identifier(raw) && !aliases.values().any(|t| t == raw));
                    assert!(aliases.insert(alias.into(), raw.into()).is_none());
                    actual[field] = json!(alias);
                } else if !actual["token"].is_null() {
                    // A missing or wrong confirmation reuses the pending
                    // preview. A fresh token would permit an unintended retry.
                    assert_eq!(actual["token"], a["token"], "changed preview {i}");
                    actual["token"] = c["input"]["token"].clone();
                }
                normalize(&mut actual);
                compare(&format!("reply {i} {op}"), &actual, &c["answer"]);
            }
            Err(error) => {
                assert_eq!(error, c["error"], "case {i} {op}");
                assert!(c["answer"].is_null());
                counts.4 += 1;
            }
        }
        assert_eq!(bench.revision, c["next"], "after {i} {op}");
        compare(&format!("events {i}"), &json!(bench.notices), &c["events"]);
        counts.5 += bench.notices.len();
        let now = bench.persisted(&source["ids"]);
        let delta = if now == saved { &Value::Null } else { &now };
        compare(&format!("stored {i} {op}"), delta, &c["saved"]);
        saved = now;
        let reopened = bench.file.open();
        let cache = reopened.calendar_cache().0;
        assert_eq!(
            cache.pending.len(),
            c["pending"].as_u64().unwrap() as usize,
            "pending {i}"
        );
        if c["saved"].is_null() {
            assert_eq!(
                before,
                serde_json::to_value(cache).unwrap(),
                "unexpected mutation {i} {op}"
            );
        } else {
            counts.6 += 1;
        }
        assert_eq!(
            reopened
                .identity_roster(Role::Tech)
                .unwrap()
                .calendar_personal()
                .unwrap_or_default(),
            c["personal"],
            "selection {i}"
        );
    }
    assert_eq!(calls.len(), 97);
    assert_eq!(counts, (20, 30, 36, 7, 70, 8, 15));
    assert_eq!(aliases.len(), 11);
}

#[test]
fn calendar_roles_preview_cannot_cross_role_expiry_reopen_or_origin() {
    let reference = trace();
    let calls = reference["calls"].as_array().unwrap();
    let args = |key: &str| &calls.iter().find(|c| c["remember"] == key).unwrap()["input"];
    let mut bench = Bench::new();
    let admin = Role::Admin;
    bench.call("save", args("series"), admin).unwrap();
    let before = bench.persisted(&reference["ids"]);
    let prepare = |b: &mut Bench| {
        let preview = b.call("shift", args("occurrence"), admin).unwrap();
        assert_eq!(preview["saved"], false);
        json!({"token":preview["token"]})
    };
    let token = prepare(&mut bench);
    assert!(bench.call("shift", &token, Role::User).is_err());
    assert_eq!(bench.call("shift", &token, Role::Tech), Err(MOVED));
    let token = prepare(&mut bench);
    bench.session.shifts.back_mut().unwrap().expires = Clock::now();
    assert_eq!(bench.call("shift", &token, admin), Err(MOVED));
    let token = prepare(&mut bench);
    bench.session.bind("another installation".into());
    assert_eq!(bench.call("shift", &token, admin), Err(MOVED));
    let token = prepare(&mut bench);
    bench.session = Edits::default();
    assert_eq!(bench.call("shift", &token, admin), Err(MOVED));
    // A forged identifier must not be reduced to the known series ID.
    let mut forged = args("series").clone();
    forged["intervention"]["id"] = json!(format!("-{}", reference["ids"][2].as_str().unwrap()));
    forged["expectedRevision"] = json!(1);
    assert_eq!(bench.call("save", &forged, admin), Err(STALE));
    let mut stale_token = prepare(&mut bench);
    let initial = stale_token["token"].clone();
    stale_token["token"] = json!(format!(" {}", initial.as_str().unwrap()));
    assert_eq!(
        bench.call("shift", &stale_token, admin),
        Err("Champ texte invalide : token")
    );
    for _ in 0..5 {
        prepare(&mut bench);
    }
    assert_eq!(bench.session.shifts.len(), 5);
    assert_eq!(
        bench.call("shift", &json!({"token":initial}), admin),
        Err(MOVED)
    );
    assert!(bench.notices.is_empty());
    assert_eq!(bench.persisted(&reference["ids"]), before);
}
