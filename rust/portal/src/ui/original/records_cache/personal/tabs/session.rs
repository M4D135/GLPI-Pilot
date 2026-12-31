use super::*;
use crate::ui::original::preferences;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/tabs-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn source(case: &Value) -> LocalFileState {
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap();
    if case["mode"] == "browser" {
        file.browser = case["home"].as_str().map(str::to_owned);
    }
    file
}

#[test]
fn tabs_640_replays_73_lists_positions_closures_and_persisted_states() {
    let mut count = 0;
    let fixtures = reference();
    for case in fixtures["cases"].as_array().unwrap() {
        let mode = case["mode"].as_str().unwrap();
        let data = source(case);
        let mut settings = preferences::defaults();
        settings["portalUrl"] = case["home"].clone();
        let mut doc = case["seed"].clone();
        let revision = case["revision"].as_u64().unwrap();
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            count += 1;
            valid(&doc).unwrap();
            let work = Work {
                role: Role::parse(step["role"].as_str().unwrap()).unwrap(),
                revision,
                file: (mode != "noSource").then_some(&data),
                identity: case["personalTechnician"].as_str().unwrap(),
                auto_read: mode != "file" && case["autoRead"] == true,
                now: instant(&case["extractedAt"]).unwrap(),
                settings: &settings,
            };
            let op = step["op"].as_str().unwrap();
            let input = &step["input"];
            let mut expected = doc.clone();
            let (result, error) = match work.request(&mut doc, op, input) {
                Ok(result) => (result, ""),
                Err(error) => (Value::Null, error),
            };
            assert_eq!(error, step["error"], "{mode} {i} {op}");
            assert_eq!(result, step["result"], "{mode} {i} {op}");
            let changes = error.is_empty() && host::writes(op, input);
            let events = if changes {
                json!([{"name":"workplace.changed","data":{"revision":revision}}])
            } else {
                json!([])
            };
            assert_eq!(events, step["events"], "{mode} {i} {op}");
            if !step["position"].is_null() {
                let at = index(&expected, input).unwrap();
                expected["tickets"][at]["readingPosition"] = step["position"].clone();
            }
            expected["activeTicketKey"] = step["activeTicketKey"].clone();
            expected["openTicketKeys"] = step["openTicketKeys"].clone();
            assert_eq!(
                doc, expected,
                "private state changed unexpectedly at {mode} {i} {op}"
            );
            valid(&doc).unwrap();
            if changes {
                doc = serde_json::from_slice(&serde_json::to_vec(&doc).unwrap()).unwrap();
            }
        }
    }
    assert_eq!(count, 73);
}

#[test]
fn saved_dossier_remains_intact_after_closing_an_offline_tab() {
    let fixtures = reference();
    let case = &fixtures["cases"][0];
    let mut file = source(case);
    file.cached = true;
    file.browser = None;
    let settings = preferences::defaults();
    let work = Work {
        role: Role::Admin,
        revision: 7,
        file: Some(&file),
        identity: "",
        auto_read: false,
        now: instant(&case["extractedAt"]).unwrap(),
        settings: &settings,
    };
    let mut doc = case["seed"].clone();
    let key = doc["tickets"][0]["key"].clone();
    let before = doc.clone();
    for bad in [
        json!({"pageIndex":1.5}),
        json!({"from":"2026-02-29"}),
        json!({"to":"2026-12-30T25:59:59"}),
        json!({"from":"2026-12-22T01:02:03+14:01"}),
        json!({"author":"a\nb"}),
        json!({"rowIndex":null}),
        json!({"wholeTicketSearch":"😀".repeat(251)}),
    ] {
        assert!(
            work.request(
                &mut doc,
                "workplace.ticket.position",
                &json!({"ticketKey":key,"position":bad})
            )
            .is_err()
        );
        assert_eq!(before, doc);
    }
    let position = json!({"search":"😀".repeat(250),"author":"  Ana  ","from":"2024-02-29T01:02","to":"2024-02-29T11:22:33.123456789Z",
        "rowIndex":-1,"pageIndex":20,"ticketKey":"ignored","offline":false});
    let result = work
        .request(
            &mut doc,
            "workplace.ticket.position",
            &json!({"ticketKey":key,"position":position}),
        )
        .unwrap();
    assert_eq!(result, json!({"saved":true}));
    let mut expected = before["tickets"].clone();
    let mut reading = ticket(&before["tickets"][0])["readingPosition"].clone();
    reading["search"] = position["search"].clone();
    reading["author"] = json!("Ana");
    reading["from"] = json!("2024-02-29T01:02:00");
    reading["to"] = json!("2024-02-29T11:22:33.1234567Z");
    reading["pageIndex"] = json!(20);
    expected[0]["readingPosition"] = reading;
    work.request(
        &mut doc,
        "workplace.ticket.close",
        &json!({"ticketKey":key}),
    )
    .unwrap();
    assert_eq!(doc["tickets"], expected);
    assert_eq!(doc["activeTicketKey"], before["activeTicketKey"]);
    let page = work
        .request(
            &mut doc,
            "workplace.ticket.list",
            &json!({"revision":0,"saved":true,"search":"interne"}),
        )
        .unwrap();
    assert_eq!(page["total"], 1);
    assert_eq!(page["rows"][0]["ticketKey"], key);
    assert!(
        [
            "notes",
            "followupDraft",
            "checklist",
            "url",
            "offline",
            "readingPosition"
        ]
        .iter()
        .all(|k| page["rows"][0].get(*k).is_none())
    );
}
