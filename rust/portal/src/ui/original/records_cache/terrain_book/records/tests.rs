use super::super::tests::source;
use super::*;
use std::path::PathBuf;

const HOME: &str = "https://records.invalid/glpi";
fn trace() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/recordsdesk-session.json"
    ))
    .unwrap()
}

struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let p = std::env::temp_dir().join(format!("glpi-rows-{}", team::guid().unwrap()));
        std::fs::create_dir(&p).unwrap();
        Self(p)
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn file_for(src: &Value, settings: &Value) -> LocalFileState {
    let mut f = source(src);
    let home = overrides::canonical(s(src, "url")).unwrap();
    if src["historical"] == true {
        f.cached = true;
        f.archive = Some(
            json!({"sourceLabel":src["url"],"scopeVerified":true,"searchVerified":true,"complete":true}),
        );
        f.settings = Some(settings.clone());
    } else {
        f.browser = Some(home);
        f.fingerprint = Some(crate::hash("scope-entity-1"));
    }
    f
}

fn result_fields(mut reply: Value) -> Value {
    let fields = reply.as_object_mut().unwrap();
    fields.remove("session");
    fields.remove("columns");
    for r in reply["rows"].as_array_mut().unwrap() {
        let fields = r.as_object_mut().unwrap();
        fields.remove("cache");
        fields.remove("key");
    }
    reply
}
#[test]
fn recordsdesk_640_28_lists_and_9_correction_previews_do_not_mutate_the_ledger() {
    let input = trace();
    let root = Temp::new();
    overrides::Snapshot::open(&root.0)
        .unwrap()
        .save(&input["ledger"], || Ok(()))
        .unwrap();
    let path = root.0.join("city-overrides-v1");
    let original = std::fs::read(&path).unwrap();
    let mut book = Book::default();
    let mut settings = json!({"cities":input["cities"],"portalUrl":HOME});
    let (mut current, mut rev, mut previews, mut num, mut refusals, mut lists) =
        (None, 0u64, 0, 0, 0, 0);
    let mut file = None;
    for c in input["calls"].as_array().unwrap() {
        let index = c["source"].as_u64().unwrap() as usize;
        let src = &input["sources"][index];
        if current != Some(index) {
            current = Some(index);
            settings["cities"]["enabled"] = src["enabled"].clone();
            settings["portalUrl"] = json!(overrides::canonical(s(src, "url")).unwrap());
            file = Some(file_for(src, &settings));
            rev += 1;
        }
        let role = match s(c, "role") {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            "user" => Role::User,
            _ => panic!(),
        };
        let f = file.as_mut().unwrap();
        let data = f.describe(json!({"revision":rev}), false);
        let a = &c["input"];
        let op = s(c, "op");
        let tag = format!("#{num} {op} {a}");
        assert_eq!(rev, c["revision"], "{tag}");
        let reply = match op {
            "records.list" => {
                lists += 1;
                let projection = Records {
                    settings: &settings,
                    session: &data,
                    role,
                    epoch: 1,
                    book: &book,
                    root: Some(&root.0),
                };
                projection.render(f, a).map(result_fields)
            }
            "terrain.correction.prepare" => {
                let key = overrides::source(&data);
                let ctx = Context {
                    role,
                    revision: rev,
                    saved: &settings["cities"],
                    effective: host::observed_cities(Some(f), &settings),
                    file: Some(f),
                    historical: f.cached,
                };
                let token = format!("p{:031}", previews + 1);
                book.decision(&ctx, op, a, &key, Some(&root.0), (|| Ok(token), || Ok(())))
                    .map(|out| {
                        previews += 1;
                        assert_eq!(out.next, rev);
                        assert!(out.projected.is_none());
                        out.value
                    })
            }
            _ => panic!("{tag}"),
        };
        match reply {
            Ok(r) => {
                assert_eq!(c["error"], "", "{tag}");
                assert_eq!(r, c["result"], "{tag}");
            }
            Err(e) => {
                refusals += 1;
                assert_eq!(e, c["error"], "{tag}");
                assert!(c["result"].is_null());
            }
        }
        assert_eq!(json!(f.table.headers), src["headers"]);
        assert_eq!(json!(f.table.rows()), src["rows"]);
        assert_eq!(std::fs::read(&path).unwrap(), original);
        num += 1;
    }
    assert_eq!((num, lists, refusals, previews), (37, 28, 12, 6));
}

fn grid(
    f: &mut LocalFileState,
    settings: &Value,
    role: Role,
    epoch: i64,
    request: &Value,
) -> Local<Value> {
    let session = f.describe(json!({"revision":7}), false);
    Records {
        session: &session,
        settings,
        role,
        epoch,
        book: &Book::default(),
        root: None,
    }
    .render(f, request)
}

#[test]
fn return_to_ticket_preserves_the_named_column_page_and_visible_selection_only() {
    let input = trace();
    let settings = json!({"portalUrl":HOME,"activeSourceId":"first"});
    let load = |i: usize| file_for(&input["sources"][i], &settings);
    let list = |f: &mut LocalFileState, a: &Value| grid(f, &settings, Role::Tech, 1, a).unwrap();
    let first = list(&mut load(0), &json!({"rememberPosition":true,"revision":7}));
    assert_eq!(first["rows"][2]["returnNumber"], "43");
    assert_eq!(first["returnScope"].as_str().unwrap().len(), 64);
    let mut request = json!({"revision":7,"limit":2,"numbers":["41","42","43","45"],"rememberPosition":true,
       "returnTo":{"scope":first["returnScope"],"number":"43","header":"Titre"}});
    let next = list(&mut load(1), &request);
    assert_eq!(
        next["returnTo"],
        json!({"state":"visible","rowIndex":4,"offset":4,"position":4,"column":0})
    );
    assert_eq!(next["offset"], 4);
    assert_eq!(next["rows"][0]["cells"][1], "43");
    assert_eq!(next["numberRows"], json!({"41":2,"43":4,"45":0}));
    let duplicate = list(&mut load(2), &request);
    assert_eq!(duplicate["returnTo"]["state"], "ambiguous");
    assert!(duplicate["numberRows"].get("43").is_none());
    assert!(duplicate["rows"][0]["returnNumber"].is_null());
    let missing = list(&mut load(3), &request);
    assert_eq!(missing["returnTo"]["state"], "missing");
    assert!(missing["returnTo"]["rowIndex"].is_null());
    request["returnTo"]["header"] = json!("Colonne disparue");
    let sorted = json!({"sorts":[{"column":1,"type":"number","descending":true}]});
    request["transform"] = sorted;
    let sorted = list(&mut load(1), &request);
    assert_eq!(
        sorted["returnTo"],
        json!({"state":"visible","rowIndex":4,"offset":2,"position":3,"column":null})
    );
    request.as_object_mut().unwrap().remove("transform");
    request["search"] = json!("Beta");
    let inside = list(
        &mut load(0),
        &json!({"rememberPosition":true,"revision":7,"search":"Beta"}),
    );
    request["returnTo"]["scope"] = inside["returnScope"].clone();
    let filtered = list(&mut load(1), &request);
    assert_eq!(filtered["returnTo"]["state"], "filtered");
    assert_eq!(filtered["numberRows"], json!({}));
    assert!(filtered["returnTo"]["rowIndex"].is_null());
}

#[test]
fn return_requires_matching_site_scope_identity_filter_revision_and_role() {
    let input = trace();
    let settings = json!({"portalUrl":HOME,"activeSourceId":"first","dashboard":{"personalTechnician":"TEST UN"}});
    let load = |i: usize| file_for(&input["sources"][i], &settings);
    let first = grid(
        &mut load(0),
        &settings,
        Role::Tech,
        1,
        &json!({"rememberPosition":true,"revision":7}),
    )
    .unwrap();
    let mut a = json!({"revision":7,"numbers":["43"],"rememberPosition":true,
       "returnTo":{"scope":first["returnScope"],"number":"43","header":"Titre"}});
    let blocked = |v: Value| {
        assert_eq!(
            v["returnTo"],
            json!({"state":"changed","rowIndex":null,"position":null,"offset":null,"column":null})
        );
        assert_eq!(v["numberRows"], json!({}));
    };
    blocked(grid(&mut load(1), &settings, Role::Admin, 1, &a).unwrap());
    blocked(grid(&mut load(1), &settings, Role::Tech, 2, &a).unwrap());
    blocked(grid(&mut load(4), &settings, Role::Tech, 1, &a).unwrap());
    blocked(grid(&mut load(5), &settings, Role::Tech, 1, &a).unwrap());
    let mut f = load(1);
    f.fingerprint = Some(crate::hash("another entity"));
    blocked(grid(&mut f, &settings, Role::Tech, 1, &a).unwrap());
    let mut next = settings.clone();
    next["activeSourceId"] = json!("second");
    blocked(grid(&mut load(1), &next, Role::Tech, 1, &a).unwrap());
    next = settings.clone();
    next["dashboard"]["personalTechnician"] = json!("TEST DEUX");
    blocked(grid(&mut load(1), &next, Role::Tech, 1, &a).unwrap());
    for (field, v) in [
        ("search", json!("Beta")),
        ("indices", json!([4, 1])),
        ("statusScope", json!("active")),
    ] {
        let mut narrower = a.clone();
        narrower[field] = v;
        blocked(grid(&mut load(1), &settings, Role::Tech, 1, &narrower).unwrap());
    }
    assert_eq!(
        grid(&mut load(0), &settings, Role::User, 1, &a),
        Err(personal::DENIED)
    );
    a["revision"] = json!(6);
    assert_eq!(
        grid(&mut load(0), &settings, Role::Tech, 1, &a),
        Err(grid::REVISION)
    );
}

#[test]
fn list_skips_unrequested_corrections_and_keeps_test_data_off_disk() {
    let input = trace();
    let settings = json!({"portalUrl":HOME,"cities":input["cities"]});
    let root = Temp::new();
    let path = root.0.join("city-overrides-v1");
    std::fs::write(&path, b"invalid").unwrap();
    let mut f = file_for(&input["sources"][0], &settings);
    let session = f.describe(json!({"revision":1}), false);
    let book = Book::default();
    let p = Records {
        session: &session,
        settings: &settings,
        role: Role::Tech,
        epoch: 1,
        book: &book,
        root: Some(&root.0),
    };
    assert!(p.render(&mut f, &json!({"revision":1})).is_ok());
    let q = json!({"revision":1,"includeLocations":true});
    assert!(p.render(&mut f, &q).is_err());
    let mut sim = source(&input["sources"][0]);
    sim.test_mode = true;
    let view = sim.describe(json!({"revision":1}), false);
    let answer = Records {
        session: &view,
        ..p
    }
    .render(&mut sim, &q)
    .unwrap();
    assert_eq!(
        answer["rows"][2]["location"],
        json!({"label":"Lieu non reconnu","isOverride":false})
    );
    assert_eq!(answer["correctionAllowed"], false);
    assert_eq!(std::fs::read(path).unwrap(), b"invalid");
}

#[test]
fn exercise_reopens_the_same_ticket_after_a_change_but_never_in_another_import() {
    let input = trace();
    let load = || {
        let mut f = source(&input["sources"][0]);
        f.test_mode = true;
        f
    };
    let mut f = load();
    let settings = json!({});
    let first = grid(
        &mut f,
        &settings,
        Role::Tech,
        1,
        &json!({"rememberPosition":true,"revision":7}),
    )
    .unwrap();
    assert_eq!(first["rows"][2]["returnNumber"], "43");
    let request = json!({"revision":8,"rememberPosition":true,"returnTo":{"scope":first["returnScope"],"number":"43"}});
    let read = |file: &mut LocalFileState, epoch| {
        let session = file.describe(json!({"revision":8}), false);
        Records {
            session: &session,
            settings: &settings,
            role: Role::Tech,
            epoch,
            book: &Book::default(),
            root: None,
        }
        .render(file, &request)
        .unwrap()["returnTo"]
            .clone()
    };
    assert_eq!(read(&mut f, 1)["rowIndex"], 2);
    assert_eq!(read(&mut f, 2)["state"], "changed");
    assert_eq!(read(&mut load(), 1)["state"], "changed");
}
