use super::*;
fn reference() -> Value {
    serde_json::from_str(include_str!("../../../../../parity/journal-64.json")).unwrap()
}
fn blank() -> Journal {
    Journal {
        site: "fixture".into(),
        revision: 0,
        trials: vec![],
    }
}
fn counts(v: &Value) -> Value {
    json!({"recording":v["recording"],"questions":v["questions"],"judged":v["judged"],"last":v["last"].is_object()})
}
#[test]
fn journal_lifecycle_enforces_validation_and_redacts_private_comments() {
    let (mut recorder, mut saved) = (Recorder::default(), blank());
    let data = reference();
    assert_eq!(counts(&recorder.status(&saved).unwrap()), data["initial"]);
    assert!(
        recorder
            .start(&mut saved, &json!({"name":"A".repeat(81)}), 1)
            .is_err()
    );
    let started = recorder
        .start(&mut saved, &json!({"name":"Essai privé"}), 1)
        .unwrap();
    let id = started["id"].as_str().unwrap();
    let target = json!({"essai":id});
    assert_eq!(counts(&started), data["started"]);
    assert_eq!(recorder.start(&mut saved, &json!({}), 2).unwrap(), started);
    let data: Value = serde_json::from_str(&data.to_string().replace(&"a".repeat(32), id)).unwrap();
    for (i, key) in ["first", "second"].into_iter().enumerate() {
        let n = recorder
            .answered(
                &mut saved,
                id,
                &format!("Question privée {i}"),
                1000 * (i + 1) as u64,
                &json!({"sources":[{"ticket":{"id":"65"}}]}),
                2,
            )
            .unwrap();
        assert_eq!(data[key], json!({"essai":id,"journal":n}));
    }
    assert_eq!(counts(&recorder.status(&saved).unwrap()), data["received"]);
    assert_eq!(
        recorder.delete(&mut saved, &target).unwrap_err(),
        data["protectedDelete"]
    );
    assert_eq!(recorder.review(&saved, &target).unwrap_err(), STOP);
    assert_eq!(recorder.replay(&saved, &target).unwrap_err(), STOP);
    for case in data["marks"].as_array().unwrap() {
        let mut a = case["request"].clone();
        a["comment"] = json!("Texte privé confidentiel à ne jamais exporter");
        let before = saved.clone();
        let reply = recorder.mark(&mut saved, &a, 3, |id| Ok(id == "42"));
        if reply.is_err() {
            assert_eq!(before, saved);
        }
        assert_eq!(reply.unwrap_or_else(|e| json!(e)), case["result"]);
        assert_eq!(counts(&recorder.status(&saved).unwrap()), case["status"]);
    }
    let review = recorder.stop(&mut saved, 4).unwrap();
    assert_eq!(counts(&recorder.status(&saved).unwrap()), data["closed"]);
    assert_eq!(
        recorder.stop(&mut saved, 5).unwrap_err(),
        data["repeatedStop"]
    );
    assert_eq!(review["totals"]["jugees"], 2);
    assert_eq!(review["totals"]["bonnes"], 1);
    assert_eq!(review["totals"]["fausses"], 1);
    assert_eq!(review["totals"]["textesInclus"], false);
    assert_eq!(review["totals"]["dureeMedianeS"], 1.5);
    assert_eq!(review["findings"][0]["place"], "bibliotheque");
    let report = review["report"].as_str().unwrap();
    for sensitive in [
        id,
        "confidentiel",
        "Question privée",
        "42002",
        "Essai privé",
        "\"65\"",
    ] {
        assert!(!report.contains(sensitive))
    }
    assert!(report.contains("\"textesInclus\": false"));
    let replay = recorder.replay(&saved, &target).unwrap();
    assert_eq!(replay["questions"].as_array().unwrap().len(), 2);
    assert_eq!(replay["questions"][0]["question"], "Question privée 0");
    assert_eq!(replay["questions"][0]["attendu"]["ticketsCites"][0], "65");
    assert!(replay["questions"][1].get("attendu").is_none());
    assert_eq!(
        recorder
            .delete(&mut saved, &json!({"essai":"other"}))
            .unwrap_err(),
        data["wrongId"]
    );
    assert_eq!(
        recorder.delete(&mut saved, &json!({})).unwrap_err(),
        data["missingId"]
    );
    assert_eq!(
        counts(&recorder.delete(&mut saved, &target).unwrap()),
        data["deleted"]
    );
    assert_eq!(recorder.review(&saved, &target).unwrap_err(), GONE);
}
#[test]
fn encrypted_snapshot_bound_to_site_never_resumes_capture_after_restart() {
    let root = std::env::temp_dir().join(team::guid().unwrap());
    let site = "https://glpi.invalid/support/";
    let open = || Store::open(&root, site, Role::Tech).unwrap();
    let store = open();
    let mut r = Recorder::default();
    let ok = || Ok(());
    let initial = store
        .recording(&mut r, ok, |r, j| r.start(j, &json!({}), 100))
        .unwrap();
    let id = initial["id"].as_str().unwrap();
    let q = "Question fictive privée";
    let stale = r.clone();
    store
        .recording(&mut r, ok, |r, j| {
            r.answered(j, id, q, 321, &json!({}), 101)
        })
        .unwrap();
    let path = store.root.join(FILE);
    let bytes = fs::read(&path).unwrap();
    assert!(!bytes.windows(q.len()).any(|w| w == q.as_bytes()));
    let mut old = stale;
    assert_eq!(
        store
            .recording(&mut old, ok, |r, j| r.stop(j, 105))
            .unwrap_err(),
        CHANGED
    );
    assert!(old.active_id().is_none());
    let revoked = std::cell::Cell::new(false);
    assert!(
        store
            .recording(
                &mut r,
                || if revoked.replace(true) {
                    Err(BAD)
                } else {
                    Ok(())
                },
                |r, j| r.answered(j, id, "Écartée", 0, &json!({}), 102)
            )
            .is_err()
    );
    assert_eq!(fs::read(&path).unwrap(), bytes);
    assert_eq!(r.active_id(), Some(id));
    drop(store);
    assert!(Store::open(&root, site, Role::User).is_err());
    let mut fresh = Recorder::default();
    let store = open();
    let status = store.recording(&mut fresh, ok, |r, j| r.status(j)).unwrap();
    assert_eq!(status["recording"], false);
    assert_eq!(status["last"]["id"], id);
    assert!(
        store
            .recording(&mut fresh, ok, |r, j| r.answered(
                j,
                id,
                "Tardive",
                0,
                &Value::Null,
                106
            ))
            .is_err()
    );
    let target = json!({"essai":id});
    let replay = store
        .recording(&mut fresh, ok, |r, j| r.replay(j, &target))
        .unwrap();
    assert_eq!(replay["questions"][0]["question"], q);
    let other = Store::open(&root, "https://other.invalid/", Role::Tech).unwrap();
    fs::copy(&path, other.root.join(FILE)).unwrap();
    assert!(other.recordings().is_err());
    store
        .recording(&mut fresh, ok, |r, j| r.delete(j, &target))
        .unwrap();
    assert!(store.recordings().unwrap().trials.is_empty());
    drop((store, other));
    fs::remove_dir_all(root).unwrap()
}
#[test]
fn capture_stops_at_time_or_count_limit_and_refuses_unrelated_or_sensitive_text() {
    let (mut r, mut j) = (Recorder::default(), blank());
    let s = r.start(&mut j, &Value::Null, 100).unwrap();
    let id = s["id"].as_str().unwrap();
    assert!(
        r.answered(&mut j, "other", "X", 0, &Value::Null, 100)
            .is_err()
    );
    assert!(
        r.answered(&mut j, id, "api_key=", 0, &Value::Null, 100)
            .is_err()
    );
    assert!(
        r.answered(&mut j, id, "Test", 5, &Value::Null, 43300)
            .is_err()
    );
    assert!(r.active_id().is_none());
    let s = r.start(&mut j, &Value::Null, 50000).unwrap();
    let id = s["id"].as_str().unwrap();
    for n in 1..=300 {
        assert_eq!(
            r.answered(&mut j, id, "Test", 7, &Value::Null, 50001)
                .unwrap(),
            n
        );
    }
    assert!(r.active_id().is_none());
    assert_eq!(
        r.replay(&j, &json!({"essai":id})).unwrap()["questions"]
            .as_array()
            .unwrap()
            .len(),
        200
    );
}
