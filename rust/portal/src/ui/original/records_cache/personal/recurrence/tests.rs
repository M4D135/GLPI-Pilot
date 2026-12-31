use super::*;
const SITE: &str = "https://recurrence.invalid/glpi/";
#[test]
fn recurrence_640_compares_23_calls_across_12_source_histories() {
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/recurrence-session.json"
    ))
    .unwrap();
    let mut total = 0;
    for case in cases["cases"].as_array().unwrap() {
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                serde_json::from_value(case["headers"].clone()).unwrap(),
                serde_json::from_value(case["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        file.browser = Some(SITE.into());
        file.loaded_at = case["extractedAt"].as_str().unwrap().into();
        let mapping = json!({"columnMappings":case["columnMappings"]});
        file.mapping = demo::correspondance::State::restored(&mapping).unwrap();
        let settings = json!({"portalUrl":format!("{SITE}front/ticket.php")});
        let session = json!({"sourceUrl":case["sourceUrl"],"complete":case["complete"],"provenance":{"requestedUrl":case["sourceUrl"],"searchVerified":true,"scopeVerified":case["verified"],"scopeFingerprint":"entity-synthetic"}});
        let key = enrichment::source_key(&session).unwrap();
        let snapshots:Vec<_>=case["archives"].as_array().unwrap().iter().enumerate().map(|(i,m)|json!({
            "index":i,"capturedAt":m["extractedAt"],"sourceLabel":m["sourceUrl"],"sourceKey":key,"complete":m["complete"]
        })).collect();
        for call in case["calls"].as_array().unwrap() {
            let role = match call["role"].as_str().unwrap() {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                _ => Role::User,
            };
            let work = Work {
                role,
                settings: &settings,
                auto_read: false,
                revision: case["revision"].as_u64().unwrap(),
                file: (case["mode"] != "noSource").then_some(&file),
                identity: "",
                now: instant(&case["extractedAt"]).unwrap(),
            };
            let result = request(
                &work,
                &call["input"],
                &case["doc"],
                &session,
                snapshots.iter(),
                |m| {
                    let raw = &case["archives"][m["index"].as_u64().unwrap() as usize];
                    Ok(ledger::Payload {
                        dashboard: None,
                        queries: None,
                        headers: serde_json::from_value(raw["headers"].clone()).unwrap(),
                        rows: serde_json::from_value(raw["rows"].clone()).unwrap(),
                        mapping: mapping.clone(),
                    })
                },
            );
            assert_eq!(
                result.as_ref().err().copied().unwrap_or(""),
                call["error"],
                "case {} at {total}",
                case["mode"]
            );
            let answer = result.unwrap_or(Value::Null);
            assert_eq!(answer, call["result"], "case {} at {total}", case["mode"]);
            if case["mode"] == "manySources" {
                assert_eq!(answer["result"]["sources"], 20)
            }
            total += 1;
        }
    }
    assert_eq!(total, 23);
}
#[test]
fn counts_full_cohort_before_truncating_the_response() {
    let headers = vec!["ID".to_string(), "Titre".to_string()];
    let rows: Vec<_> = (1..=205)
        .map(|id| vec![id.to_string(), "Réseau HS".into()])
        .collect();
    let at = DateTime::parse_from_rfc3339("2026-01-02T15:00:00+01:00").unwrap();
    let mapping = demo::correspondance::State::restored(
        &json!({"columnMappings":{"id":"ID","title":"Titre"}}),
    )
    .unwrap();
    let mut series = Series::default();
    let sample = || Observation {
        rows: &rows,
        headers: &headers,
        extracted: at,
        source: format!("{SITE}front/ticket.php"),
        mapping: &mapping,
        complete: true,
        label: "Courant".into(),
    };
    series.add(sample(), SITE, "");
    series.rows = 499_999;
    series.add(sample(), SITE, "");
    let report = series.report(&Site::parse(SITE).unwrap(), 1);
    assert_eq!(report["distinctTickets"], 205);
    assert_eq!(report["incidents"].as_array().unwrap().len(), 200);
    assert_eq!(report["sources"], 1);
    assert!(report["summary"].as_str().unwrap().contains("1 ignorés"));
    assert_eq!(number("1 2\u{202f}34"), Some(1234));
    assert_eq!(number("99999999999999999999999"), None);
}
