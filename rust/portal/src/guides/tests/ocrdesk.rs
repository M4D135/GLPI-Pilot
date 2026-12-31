use super::super::scan::Review;
use super::*;
fn record() -> Value {
    serde_json::from_str(include_str!("../../../../parity/ocrdesk-session.json")).unwrap()
}
fn write(dir: &Dir, data: &Value, source: &str, dest: &str) {
    assert!(!dest.contains(['\\', '/']));
    let bytes = STANDARD
        .decode(data["files"][source].as_str().unwrap())
        .unwrap();
    fs::write(dir.0.join(dest), bytes).unwrap();
}
fn bind(keys: &mut BTreeMap<String, String>, value: &mut Value, expected: &Value) {
    let code = value.as_str().unwrap().to_owned();
    assert!(team::identifier(&code));
    let alias = expected.as_str().unwrap();
    if let Some(previous) = keys.get(alias) {
        assert_eq!(&code, previous);
    } else {
        assert!(!keys.values().any(|id| id == &code));
        keys.insert(alias.into(), code);
    }
    *value = expected.clone();
}

#[test]
fn pdf64_text_mixed_pages_and_warnings_are_recovered_after_reopen() {
    let dir = Dir::new();
    let data = record();
    let mut hub = dir.hub();
    for doc in data["texts"].as_array().unwrap() {
        let name = doc["name"].as_str().unwrap();
        write(&dir, &data, name, name);
        let batch = Selection::preview(&hub, dir.0.join(name).to_str().unwrap()).unwrap();
        assert_eq!(batch.count(), 1, "{}", batch.report);
        let key = batch.code.clone();
        batch.commit(&mut hub, &key, tech).unwrap();
    }
    drop(hub);
    let reopened = dir.hub();
    assert_eq!(reopened.catalog.items.len(), 2);
    for actual in &reopened.catalog.items {
        let passages = reopened
            .parts(&actual.id)
            .unwrap()
            .iter()
            .map(|p| json!({"location":p.source,"text":p.text}))
            .collect::<Vec<_>>();
        let read = json!({"name":actual.name,"format":actual.format,"pages":actual.pages,"warnings":actual.warnings,"passages":passages});
        assert!(data["texts"].as_array().unwrap().contains(&read), "{read}");
    }
    assert!(text::read(b"%PDF-1.6\ntruncated", "pdf").is_err());
    assert!(text::read(b"", "pdf").is_err());
}

// The C# fixture inserts @review because the 6.4 Powershell renderer cannot
// bind AsTask on the Windows bench. Rust always renders the synthetic image.
#[test]
fn ocrdesk_windows_jpeg_review_import_reuse_recovery_and_revocation() {
    let dir = Dir::new();
    let data = record();
    for key in data["files"].as_object().unwrap().keys() {
        write(&dir, &data, key, key);
    }
    let mut keys = BTreeMap::<String, String>::new();
    let mut current = None;
    let mut owner = Role::Tech;
    let mut hub = dir.hub();
    let mut counts = (0, 0, 0);
    for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
        let command = c["command"].as_str().unwrap();
        let role = match c["role"].as_str().unwrap() {
            "user" => Role::User,
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            _ => panic!(),
        };
        if role != owner && role != Role::User {
            drop(hub);
            hub = Hub::open(&dir.0, "fixture", role).unwrap();
            current = None;
            owner = role;
        }
        let rev = hub.revision();
        if command == "@review" {
            write(&dir, &data, "Relire.pdf", "Relire.pdf");
            let selection = keys.get("d0000000000000000000000000000002").unwrap();
            let mut answer = Review::request(
                &mut current,
                &mut hub,
                7,
                "preview",
                &json!({"selection":selection,"page":c["page"]}),
                || role,
            )
            .unwrap();
            assert_eq!(answer["page"], 2);
            let image = STANDARD
                .decode(answer["preview"].as_str().unwrap())
                .unwrap();
            assert!(
                image.starts_with(&[255, 216])
                    && image.ends_with(&[255, 217])
                    && image.len() <= 4 * 1024 * 1024
            );
            assert!(answer["text"].as_str().unwrap().encode_utf16().count() <= 60000);
            bind(&mut keys, &mut answer["review"], &c["review"]);
            assert_eq!(hub.revision(), rev);
            counts.2 += 1;
            continue;
        }
        let replace = c["replace"].as_str().unwrap();
        if !replace.is_empty() {
            write(&dir, &data, replace, "Relire.pdf");
        }
        let mut a = c["input"].clone();
        for field in ["review", "selection"] {
            if let Some(original) = a[field].as_str().and_then(|v| keys.get(v)) {
                a[field] = json!(original);
            }
        }
        let result = if command == "select" {
            let pick = c["pick"].as_str().unwrap();
            let chosen = (!pick.is_empty()).then(|| dir.0.join(pick));
            Review::select(&mut current, &hub, 7, chosen, || role)
        } else {
            Review::request(&mut current, &mut hub, 7, command, &a, || role)
        };
        assert_eq!(c["changed"], false);
        if let Err(e) = result {
            assert_eq!(c["error"], e, "{i} {command}");
            assert!(c["answer"].is_null());
            assert_eq!(hub.revision(), rev);
            counts.0 += 1;
            continue;
        }
        let mut value = result.unwrap();
        let want = &c["answer"];
        assert_eq!(c["error"], "", "{i}");
        if !value["selection"].is_null() {
            bind(&mut keys, &mut value["selection"], &want["selection"]);
        }
        if let Some(document) = value.get_mut("document") {
            let id = document["id"].as_str().unwrap();
            let saved = hub
                .parts(id)
                .unwrap()
                .into_iter()
                .map(|p| p.text)
                .collect::<Vec<_>>();
            assert_eq!(c["passages"], json!(saved));
            bind(&mut keys, &mut document["id"], &want["document"]["id"]);
            assert!(
                document
                    .as_object_mut()
                    .unwrap()
                    .remove("importedAt")
                    .unwrap()
                    .as_str()
                    .is_some_and(|s| !s.is_empty())
            );
            counts.1 += 1;
        }
        assert_eq!(value, *want, "{i} {command}");
        assert_eq!(hub.revision(), rev + u64::from(value["known"] == false));
    }
    assert_eq!(counts, (20, 3, 3));
    drop(hub);
    assert_eq!(dir.hub().catalog.items.len(), 2);
}
#[test]
fn ocrdesk_wrong_revision_or_changed_profile_never_renders() {
    let dir = Dir::new();
    let data = record();
    let mut hub = dir.hub();
    let mut slot = None;
    write(&dir, &data, "Relire.pdf", "Relire.pdf");
    let selection =
        Review::select(&mut slot, &hub, 1, Some(dir.0.join("Relire.pdf")), tech).unwrap();
    let query = json!({"selection":selection["selection"],"page":2});
    assert_eq!(
        Review::request(&mut slot, &mut hub, 2, "preview", &query, tech),
        Err(original::EXPIRED_SCAN)
    );
    assert!(Review::request(&mut slot, &mut hub, 1, "preview", &query, || Role::User).is_err());
    assert_eq!(hub.revision(), 0);
}
