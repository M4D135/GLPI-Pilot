use super::*;
const SITE: &str = "https://recurrence.invalid/glpi/";
fn comparable(meta: &mut Value) {
    let m = meta.as_object_mut().unwrap();
    assert!(m.remove("compressedBytes").unwrap().as_u64().unwrap() > 0);
    assert_eq!(
        m.remove("rulesFingerprint")
            .unwrap()
            .as_str()
            .unwrap()
            .len(),
        64
    );
}
#[test]
fn comparisons_640_keep_the_last_valid_receipt_and_recheck_absences() {
    let root = std::env::temp_dir().join(format!("glpi-compare-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/comparereceipts-session.json"
    ))
    .unwrap();
    let settings = json!({"portalUrl":format!("{SITE}front/ticket.php")});
    let now = DateTime::parse_from_rfc3339("2026-01-30T09:00:00+01:00").unwrap();
    let mut counter = 100;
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
        file.mapping =
            Mapping::restored(&json!({"columnMappings":data["columnMappings"]})).unwrap();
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
            settings: &settings,
        };
        let mut book = Book::open(&root, SITE, Role::Tech, &|| Ok(())).unwrap();
        book.request(
            &work,
            &session,
            "history.archive",
            &json!({"revision":revision}),
            || Ok(format!("{:032x}", i + 1)),
        )
        .unwrap();
        if i == 1 {
            active = Some((file, session))
        }
    }
    let (file, session) = active.unwrap();
    let mut cache = Session::default();
    let calls = data["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 38);
    for (i, c) in calls.iter().enumerate() {
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            _ => Role::User,
        };
        let work = Work {
            role,
            revision,
            file: Some(&file),
            now,
            identity: "",
            auto_read: false,
            settings: &settings,
        };
        let op = format!("history.{}", c["name"].as_str().unwrap());
        let reply = Book::open(&root, SITE, role, &|| Ok(())).and_then(|book| {
            cache.request(&book, &work, &session, &op, &c["input"], || {
                let id = format!("{counter:032x}");
                counter += 1;
                Ok(id)
            })
        });
        assert_eq!(
            reply.as_ref().err().copied().unwrap_or(""),
            c["error"],
            "comparison call {i}"
        );
        let mut actual = reply.unwrap_or(Value::Null);
        if !actual.is_null() && op == "history.compare" {
            comparable(&mut actual["before"]);
            comparable(&mut actual["after"]);
        }
        assert_eq!(actual, c["result"], "comparison call {i}");
    }
    assert_eq!(counter, 106);
    std::fs::remove_dir_all(&root).unwrap();
}
#[test]
fn clipping_respects_unicode_and_summary_uses_french_groups() {
    let text = format!("{}🚀OK", "é".repeat(3999));
    assert_eq!(clip(&text), format!("{}…", "é".repeat(3999)));
    assert_eq!(display(1234567), "1 234 567");
}
