use super::*;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/observed-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn projected(record: &Value) -> Value {
    let mut state = select(
        record,
        &["lastReadAt", "rowsFullyCompared", "sectionFingerprints"],
    );
    let mut rows = json!({});
    for (key, values) in record["rowFingerprints"].as_object().unwrap() {
        let values = values.as_array().unwrap();
        let mut digest = Sha256::new();
        for row in values {
            digest.update(row.as_str().unwrap().as_bytes());
        }
        rows[key] = json!({"count":values.len(),"digest":format!("{:x}",digest.finalize())});
    }
    state["rows"] = rows;
    state
}

#[test]
fn observed_640_replays_18_reads_with_saved_receipts_and_rejections() {
    let seed = reference();
    let steps = seed["steps"].as_array().unwrap();
    assert_eq!(steps.len(), 18);
    let mut record = ticket(&seed["personal"]);
    record["notes"] = json!("NOTE-PRIVÉE");
    record["pinned"] = json!(true);
    for step in steps {
        let name = step["name"].as_str().unwrap();
        let mut input = step["input"].clone();
        let repeat = step["repeat"].as_u64().unwrap() as usize;
        if repeat > 0 {
            assert!(repeat <= 10_001);
            let row = input["sections"][0]["data"]["rows"][0].clone();
            input["sections"][0]["data"]["rows"] = Value::Array(vec![row; repeat]);
        }
        let before = record.clone();
        let (output, error) = match observe(&mut record, &input) {
            Ok(delta) => (delta, ""),
            Err(error) => {
                assert_eq!(record, before, "{name}");
                (Value::Null, error)
            }
        };
        assert_eq!(step["error"], error, "{name}");
        assert_eq!(step["changes"], output, "{name}");
        assert_eq!(record["title"], seed["personal"]["title"], "{name}");
        assert_eq!(record["notes"], "NOTE-PRIVÉE");
        assert_eq!(record["pinned"], true);
        assert_eq!(projected(&record), step["state"], "{name}");
        // Persisting through JSON must preserve group order for missingSections.
        record = serde_json::from_slice(&serde_json::to_vec(&record).unwrap()).unwrap();
    }
}

#[test]
fn observed_refuses_wrong_ticket_or_invalid_receipt_without_resetting_prior_state() {
    let seed = reference();
    let mut record = ticket(&seed["personal"]);
    let mut detail = seed["steps"][0]["input"].clone();
    observe(&mut record, &detail).unwrap();
    let before = record.clone();
    detail["ticket"]["id"] = json!("99");
    assert_eq!(observe(&mut record, &detail), Err(MISMATCH));
    assert_eq!(record, before);
    detail = seed["steps"][0]["input"].clone();
    detail["sections"][0]["data"]["rows"][0][1] = Value::Null;
    assert_eq!(observe(&mut record, &detail), Err(BAD));
    assert_eq!(record, before);
    let detail = &seed["steps"][0]["input"];
    for field in [
        "rowFingerprints",
        "sectionFingerprints",
        "rowsFullyCompared",
    ] {
        let mut corrupted = before.clone();
        corrupted[field] = json!({"A":"bad"});
        let unchanged = corrupted.clone();
        assert!(observe(&mut corrupted, detail).is_err());
        assert_eq!(corrupted, unchanged);
    }
}

#[test]
fn observed_all_sections_change_on_tail_edits_but_only_first_10000_rows_are_compared() {
    let seed = reference();
    let mut record = ticket(&seed["personal"]);
    let mut detail = seed["steps"][8]["input"].clone();
    let mut rows = vec![json!(["stable"]); 10_000];
    rows.push(json!(["tail"]));
    detail["sections"][0]["data"]["rows"] = Value::Array(rows);
    observe(&mut record, &detail).unwrap();
    let retained = record["rowFingerprints"].clone();
    detail["sections"][0]["data"]["rows"][10_000] = json!(["different"]);
    let delta = observe(&mut record, &detail).unwrap();
    assert_eq!(record["rowFingerprints"], retained);
    assert_eq!(delta["changedSections"], json!(["Volume · table"]));
    assert_eq!(delta["newOrChangedRows"], json!({}));
    assert_eq!(delta["rowComparisonComplete"], false);
    assert_eq!(record["rowsFullyCompared"], false);
}
