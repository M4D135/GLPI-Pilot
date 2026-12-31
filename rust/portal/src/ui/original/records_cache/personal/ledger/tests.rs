use super::*;
const SITE: &str = "https://recurrence.invalid/glpi/";
fn normalize(v: &mut Value) {
    match v {
        Value::Array(items) => items.iter_mut().for_each(normalize),
        Value::Object(obj) => {
            if obj.contains_key("compressedBytes") {
                assert!(obj.remove("compressedBytes").unwrap().as_u64().unwrap() > 0);
                assert_eq!(
                    obj.remove("rulesFingerprint")
                        .unwrap()
                        .as_str()
                        .unwrap()
                        .len(),
                    64
                );
            }
            obj.values_mut().for_each(normalize)
        }
        _ => (),
    }
}
#[test]
fn archivebook_replays_37_calls_with_encrypted_reopens_comparing_states_and_rights() {
    let root = std::env::temp_dir().join(format!("glpi-archive-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/archivebook-session.json"
    ))
    .unwrap();
    let settings = json!({"portalUrl":format!("{SITE}front/ticket.php"),"history":data["history"]});
    let now = DateTime::parse_from_rfc3339("2026-01-30T09:00:00+01:00").unwrap();
    let mut counter = 0;
    let calls = data["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 37);
    for (i, c) in calls.iter().enumerate() {
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            _ => Role::User,
        };
        let raw = c["source"].as_u64().map(|n| &data["sources"][n as usize]);
        let file = raw.map(|v| {
            let mut f = LocalFileState::new(
                "source fictive".into(),
                List::from_snapshot(
                    serde_json::from_value(v["headers"].clone()).unwrap(),
                    serde_json::from_value(v["rows"].clone()).unwrap(),
                )
                .unwrap(),
                false,
            );
            f.loaded_at = v["extractedAt"].as_str().unwrap().to_string();
            f.browser = Some(SITE.into());
            f.mapping = demo::correspondance::State::restored(
                &json!({"columnMappings":data["columnMappings"]}),
            )
            .unwrap();
            f
        });
        let session=raw.map_or(Value::Null,|v|json!({"complete":v["complete"],"expectedTotal":v["expectedTotal"],
            "provenance":{"method":v["method"],"sourceKind":"browser","scopeVerified":v["scopeVerified"],"searchVerified":true,
                "requestedUrl":v["requestedUrl"],"runId":v["runId"],"scopeFingerprint":v["scopeFingerprint"]}}));
        let work = Work {
            role,
            revision: c["rev"].as_u64().unwrap(),
            file: file.as_ref(),
            now,
            identity: "",
            auto_read: false,
            settings: &settings,
        };
        let op = format!("history.{}", c["name"].as_str().unwrap());
        let reply = Book::open(&root, SITE, role, &|| Ok(())).and_then(|mut book| {
            book.request(&work, &session, &op, &c["input"], || {
                counter += 1;
                Ok(format!("{counter:032x}"))
            })
        });
        assert_eq!(
            reply.as_ref().err().copied().unwrap_or(""),
            c["error"],
            "archive call {i}"
        );
        let mut actual = reply.unwrap_or(Value::Null);
        normalize(&mut actual);
        assert_eq!(actual, c["result"], "archive call {i}");
        let events = if op == "history.archive" && !actual.is_null() {
            json!([{"id":actual["id"]}])
        } else {
            json!([])
        };
        assert_eq!(events, c["events"], "receipt event {i}");
        let book = Book::open(&root, SITE, Role::Tech, &|| Ok(())).unwrap();
        let state: Vec<_> = book
            .list()
            .map(|r| {
                assert_eq!(book.read(r).unwrap().rows.len(), 2);
                json!({"id":r["id"],"protected":r["protected"]})
            })
            .collect();
        assert_eq!(json!(state), c["state"], "saved {i}");
    }
    assert_eq!(counter, 3);
    let book = Book::open(&root, SITE, Role::Tech, &|| Ok(())).unwrap();
    let first = book.list().next().unwrap();
    let path = root
        .join("history-sources")
        .join(crate::hash(format!("glpi-archive-v1|{SITE}")))
        .join(format!("{}.bin", first["id"].as_str().unwrap()));
    let mut bytes = std::fs::read(&path).unwrap();
    bytes[49] ^= 1;
    std::fs::write(path, bytes).unwrap();
    assert!(book.read(first).is_err());
    drop(book);
    let second = Book::open(&root, "https://other.invalid/", Role::Tech, &|| Ok(())).unwrap();
    assert!(second.list().next().is_none());
    drop(second);
    std::fs::remove_dir_all(&root).unwrap();
}

pub(super) fn populate(
    root: &std::path::Path,
    data: &Value,
    settings: &Value,
    now: Stamp,
    selected: usize,
) -> (LocalFileState, Value) {
    let revision = data["revision"].as_u64().unwrap();
    let mut active = None;
    for (i, v) in data["sources"].as_array().unwrap().iter().enumerate() {
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                serde_json::from_value(v["headers"].clone()).unwrap(),
                serde_json::from_value(v["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        file.browser = Some(SITE.into());
        file.loaded_at = v["extractedAt"].as_str().unwrap().into();
        file.mapping = demo::correspondance::State::restored(
            &json!({"columnMappings":data["columnMappings"]}),
        )
        .unwrap();
        let session = json!({"complete":v["complete"],"expectedTotal":v["expectedTotal"],
            "provenance":{"method":v["method"],"sourceKind":"browser","scopeVerified":v["scopeVerified"],"searchVerified":true,
                "requestedUrl":v["requestedUrl"],"runId":v["runId"],"scopeFingerprint":v["scopeFingerprint"]}});
        let work = Work {
            role: Role::Tech,
            revision,
            file: Some(&file),
            now,
            identity: "",
            auto_read: false,
            settings,
        };
        let mut book = Book::open(root, SITE, Role::Tech, &|| Ok(())).unwrap();
        book.request(
            &work,
            &session,
            "history.archive",
            &json!({"revision":revision}),
            || Ok(format!("{:032x}", i + 1)),
        )
        .unwrap();
        if i == selected {
            active = Some((file, session))
        }
    }
    active.unwrap()
}
