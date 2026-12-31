use super::*;
use crate::ui::original::preferences;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/opening-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn setup(case: &Value, modified: &str) -> (LocalFileState, Value) {
    let mut rows = case["rows"].clone();
    rows[0][3] = json!(modified);
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(rows).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap();
    file.browser = case["home"].as_str().map(str::to_owned);
    file.loaded_at = case["extractedAt"].as_str().unwrap().to_owned();
    let mut settings = preferences::defaults();
    settings["portalUrl"] = case["home"].clone();
    (file, settings)
}
fn work<'a>(f: &'a LocalFileState, s: &'a Value) -> Work<'a> {
    Work {
        role: Role::Tech,
        revision: 21,
        identity: "",
        auto_read: false,
        file: Some(f),
        settings: s,
        now: "2026-10-22T09:00:30+00:00".parse().unwrap(),
    }
}
fn detail(personal: &Value) -> Value {
    json!({"ticket":{"id":personal["id"],"url":personal["url"]},"readAt":"2026-10-22T09:00:30+00:00",
        "sections":[{"data":{"complete":true}}]})
}

#[test]
fn cache_opening_640_reproduces_33_statuses_and_unique_tokens() {
    let seed = reference();
    let mut count = 0;
    for case in seed["cases"].as_array().unwrap() {
        let (file, settings) = setup(case, case["rows"][0][3].as_str().unwrap());
        let mut ctx = work(&file, &settings);
        if case["mode"] == "noSource" {
            ctx.file = None
        }
        let mut tokens = Vec::new();
        for step in case["calls"].as_array().unwrap() {
            let view = &step["result"];
            if view["cache"].is_null() {
                continue;
            }
            let row = &view["personal"];
            let body = if row["id"] == "16" {
                &case["detail"]
            } else {
                &Value::Null
            };
            let mut state = describe(
                &ctx,
                case["mode"] == "archive",
                row,
                body,
                &Value::Null,
                false,
            )
            .unwrap();
            let token = state["sourceToken"].as_str().unwrap();
            if !token.is_empty() {
                assert!(token.len() == 64 && token.bytes().all(|c| c.is_ascii_hexdigit()));
                let index = tokens.iter().position(|v| v == token).unwrap_or_else(|| {
                    tokens.push(token.to_owned());
                    tokens.len() - 1
                });
                state["sourceToken"] = json!(index);
            }
            assert_eq!(state, view["cache"], "{} {}", case["mode"], row["id"]);
            count += 1;
        }
    }
    assert_eq!(count, 33);
}

#[test]
fn cache_shows_a_five_minute_retry_for_an_unconfirmed_body_but_never_for_a_tab() {
    let seed = reference();
    let case = &seed["cases"][0];
    for modified in ["2026-10-22 08:59:00", "2026-10-22 08:59"] {
        let (file, settings) = setup(case, modified);
        let mut ctx = work(&file, &settings);
        let mut p = ticket(&queue::resolve(&file, &settings, 0).unwrap());
        let mut body = detail(&p);
        p["lastReadSource"] = observe(&ctx, &p, &body).unwrap();
        p["lastReadAt"] = body["readAt"].clone();
        assert_eq!(p["lastReadSource"]["reliable"], false);
        let now = ctx.now;
        let status = |w: &Work<'_>, p: &Value, d: &Value| {
            describe(w, false, p, d, &Value::Null, false).unwrap()
        };
        let recent = status(&ctx, &p, &body);
        assert_eq!(recent["state"], "recent");
        assert_eq!(recent["autoRead"], false);
        assert_eq!(recent["reason"], CLOSE);
        ctx.now = now + TimeDelta::minutes(5);
        assert_eq!(status(&ctx, &p, &body)["state"], "recent");
        ctx.now += TimeDelta::milliseconds(1);
        body["readAt"] = json!("2026-10-22T09:05:00+00:00");
        p["lastReadAt"] = body["readAt"].clone();
        let expired = status(&ctx, &p, &body);
        assert_eq!(expired["state"], "unknown");
        assert_eq!(expired["sourceToken"], recent["sourceToken"]);
        assert_eq!(expired["readAt"], recent["readAt"]);
        assert_eq!(expired["autoRead"], true);
        p["lastReadSource"]["mainReadAt"] = Value::Null;
        assert!(status(&ctx, &p, &body)["readAt"].is_null());
        body["sections"][0]["data"]["complete"] = json!(false);
        p["lastReadSource"] = observe(&ctx, &p, &body).unwrap();
        assert!(
            status(&ctx, &p, &body)["reason"]
                .as_str()
                .unwrap()
                .contains("incomplète")
        );
    }
}

#[test]
fn cache_changed_rows_and_different_settings_never_reuse_the_same_proof() {
    let seed = reference();
    let case = &seed["cases"][0];
    let (file, settings) = setup(case, "2026-10-22 08:30:00");
    let ctx = work(&file, &settings);
    let mut p = ticket(&queue::resolve(&file, &settings, 0).unwrap());
    let body = detail(&p);
    p["lastReadAt"] = body["readAt"].clone();
    p["lastReadSource"] = observe(&ctx, &p, &body).unwrap();
    let read = |ctx: &Work<'_>| describe(ctx, false, &p, &body, &Value::Null, false).unwrap();
    let current = read(&ctx);
    assert_eq!(current["state"], "current");
    assert_eq!(current["autoRead"], false);
    let mut other = case.clone();
    other["rows"][0][2] = json!("En attente");
    let (changed, _) = setup(&other, "2026-10-22 08:30:00");
    let stale = read(&work(&changed, &settings));
    assert_eq!(stale["state"], "stale");
    assert_ne!(stale["sourceToken"], current["sourceToken"]);
    let mut different = settings.clone();
    different["ticketDetails"]["autoReadTreatment"] = json!(false);
    let unknown = read(&work(&file, &different));
    assert_eq!(unknown["state"], "unknown");
    assert_ne!(unknown["sourceToken"], current["sourceToken"]);
    let redirected = queue::resolve(&file, &settings, 1).unwrap();
    assert!(observe(&ctx, &redirected, &body).unwrap().is_null());
    let mut denied = work(&file, &settings);
    denied.role = Role::User;
    assert_eq!(
        describe(&denied, false, &p, &body, &Value::Null, false),
        Err(DENIED)
    );
    let unavailable = describe(&ctx, false, &p, &Value::Null, &Value::Null, true).unwrap();
    assert_eq!(unavailable["state"], "unknown");
    assert_eq!(unavailable["reason"], UNAVAILABLE);
}

#[test]
fn cache_prefer_library_compares_body_dates_then_strictly_checked_legacy_versions() {
    let seed = reference();
    let case = &seed["cases"][0];
    let (file, settings) = setup(case, "2026-10-22 08:30");
    let ctx = work(&file, &settings);
    let p = ticket(&queue::resolve(&file, &settings, 0).unwrap());
    let body = detail(&p);
    let version = observe(&ctx, &p, &body).unwrap();
    let mut kept =
        json!({"hasContent":true,"version":version,"readAt":"2026-10-22T10:00:00+00:00"});
    let mut library =
        json!({"hasContent":true,"fromLibrary":true,"readAt":body["readAt"],"version":version});
    library["version"]["mainReadAt"] = Value::Null;
    let prefer = |old: &Value, new: &Value| prefer_library(&ctx, &p, old, new).unwrap();
    assert!(!prefer(&kept, &library));
    assert!(prefer(&Value::Null, &library));
    kept["version"]["mainReadAt"] = json!("2026-10-22T08:42:00+00:00");
    assert!(prefer(&kept, &library));
    kept["version"]["mainReadAt"] = Value::Null;
    assert!(!prefer(&kept, &library));
    kept["version"]["modifiedRaw"] = json!("2026-10-22 08:29");
    kept["version"]["modifiedAt"] = json!("2026-10-22T08:29:00+00:00");
    assert!(prefer(&kept, &library));
    kept["version"]["modifiedAt"] = json!("2026-10-22T08:29:01+00:00");
    assert!(!prefer(&kept, &library));
    kept["version"]["modifiedAt"] = json!("2026-10-22T08:29:00+00:00");
    kept["version"]["context"] = json!("another");
    assert!(!prefer(&kept, &library));
    let status = describe(&ctx, false, &p, &body, &library, false).unwrap();
    assert_eq!(status["state"], "current");
    assert_eq!(status["readAt"], body["readAt"]);
}
