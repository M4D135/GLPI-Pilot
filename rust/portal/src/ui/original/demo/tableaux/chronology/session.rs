//! The 6.4 archive and native list share synthetic rows and the same as-of time.
//! Each detail request uses the new Rust run ID, never a captured session key.
use super::*;
use crate::ui::original::{demo::correspondance, preferences};
use glpi_pilot::{copies::lists::List, permissions::Role};

fn fixtures() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/chronology-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}
fn table(case: &Value) -> List {
    List::from_snapshot(
        serde_json::from_value(case["headers"].clone()).unwrap(),
        serde_json::from_value(case["rows"].clone()).unwrap(),
    )
    .unwrap()
}
fn mapping(case: &Value) -> correspondance::State {
    correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap()
}
fn source<'a>(table: &'a List, mapping: &'a correspondance::State, case: &Value) -> Source<'a> {
    let opened = chrono::DateTime::parse_from_rfc3339(case["extractedAt"].as_str().unwrap())
        .unwrap()
        .naive_local();
    Source::local(
        table,
        &json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}}),
        "synthetic-technical-session",
        opened,
        mapping,
    )
}
fn slice(run: &Value) -> Value {
    Value::Array(array(&run["widgets"]).unwrap().iter().map(|w|
        json!({"id":w["id"],"available":w["available"],"unavailableReason":w["unavailableReason"],
            "rowCount":w["rowCount"],"content":w["content"]})
    ).collect())
}
fn settings() -> Value {
    let mut s = preferences::defaults();
    s["dashboard"]["layout"] = json!({"version":1,"activeBoardId":"summary",
        "boards":[{"id":"summary","name":"Chronologie","widgets":[
            {"id":"timeline","kind":"timeline","sourceKey":""},
            {"id":"tickets","kind":"oldest","sourceKey":"tickets","title":"Tous les actifs"},
            {"id":"groups","kind":"oldest","sourceKey":"groups","topCount":3}]}]});
    s
}
#[test]
fn chronology_640_replays_66_archived_commands_with_a_fixed_clock() {
    let reference = fixtures();
    let cases = array(&reference["cases"]).unwrap();
    assert_eq!(cases.len(), 11);
    let mut total = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let data = table(case);
        let mapping = mapping(case);
        let source = source(&data, &mapping, case);
        let rev = case["revision"].as_u64().unwrap();
        let view = &case["view"];
        let mut settings = settings();
        let before = settings.clone();
        let mut state = State::default();
        let run = state
            .dispatch(&source, "dashboard.get", view, &mut settings, rev)
            .unwrap();
        let current = slice(&run);
        for i in 0..3 {
            assert_eq!(current[i], case["current"][i], "{mode} chart {i}");
        }
        assert_eq!(settings, before);
        total += 1;
        let mut clipboard = String::new();
        for (i, step) in array(&case["calls"]).unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let fault = step["fault"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let widget = step["widget"].as_str().unwrap();
            let mut args = step["args"].clone();
            if op == "dashboard.get" {
                args = view.clone();
            } else {
                args["kind"] = if widget == "timeline" {
                    json!("timeline")
                } else {
                    json!("oldest")
                };
                args["revision"] = json!(rev + u64::from(fault == "revision"));
                args["widgetId"] = if fault == "widget" {
                    json!("missing")
                } else {
                    json!(widget)
                };
                args["runId"] = if fault == "run" {
                    json!("missing")
                } else {
                    run["runId"].clone()
                };
                if fault == "stale" {
                    state
                        .dispatch(&source, "dashboard.get", view, &mut settings, rev)
                        .unwrap();
                }
            }
            let response = check_access(role, op)
                .and_then(|_| state.dispatch(&source, op, &args, &mut settings, rev));
            let (answer, error) = match response {
                Err(e) => (Value::Null, e),
                Ok(mut v) => {
                    if op == "dashboard.copyIds" {
                        clipboard = v
                            .as_object_mut()
                            .unwrap()
                            .remove("_text")
                            .unwrap()
                            .as_str()
                            .unwrap()
                            .to_owned();
                    }
                    if op == "dashboard.get" {
                        v = slice(&v)
                    }
                    (v, "")
                }
            };
            assert_eq!(step["error"], error, "{mode} {i} {op}");
            assert_eq!(step["result"], answer, "{mode} {i} {op}");
            assert_eq!(step["clipboard"], clipboard, "{mode} {i} {op}");
            assert_eq!(step["unchanged"], settings == before, "{mode} {i} {op}");
            total += 1;
        }
    }
    assert_eq!(total, 66);
}

#[test]
fn date_scope_preserves_distinct_ids_and_never_uses_only_the_visible_top() {
    let reference = fixtures();
    let case = &reference["cases"][0];
    let data = table(case);
    let mapping = mapping(case);
    let d = source(&data, &mapping, case);
    let all = (0..data.rows().len()).collect::<Vec<_>>();
    let scope = json!({"kind":"oldest","sourceKey":"tickets"});
    let rank = Ranking::build(&d, &all, &scope).unwrap();
    let summary = rank.response(&d, 0, 1);
    let group = &summary["groups"][0];
    assert_eq!(group["label"], "Actifs du périmètre");
    let sorted = array(&group["oldest"])
        .unwrap()
        .iter()
        .map(|v| v["index"].as_u64().unwrap())
        .collect::<Vec<_>>();
    assert_eq!(sorted, [3, 1, 2, 0, 12, 13, 14, 15, 16, 17]);
    let dated = rank.select("scope:", "dated").unwrap();
    assert_eq!(dated.len(), 14);
    assert_eq!(&dated[..5], &[0, 1, 2, 3, 7]);
    assert_eq!(rank.select("scope:", "missing").unwrap(), [4, 11]);
    assert_eq!(rank.select("scope:", "invalid").unwrap(), [5]);
    assert_eq!(rank.select("scope:", "future").unwrap(), [6]);
    assert!(Ranking::build(&d, &[0, 0], &scope).is_err());
    assert!(Ranking::build(&d, &[usize::MAX], &scope).is_err());
}

#[test]
fn time_of_day_applies_to_timeline_but_not_to_calendar_age() {
    let reference = fixtures();
    let case = &reference["cases"][0];
    let data = table(case);
    let mapping = mapping(case);
    let d = source(&data, &mapping, case);
    let widget = json!({"kind":"timeline"});
    let later = timeline(&d, &[7]).unwrap();
    assert_eq!(array(&later).unwrap().len(), 30);
    assert_eq!(later[29]["created"], 0);
    assert_eq!(reason(&d, &[7], &widget, &later), NO_DATES);
    assert!(classify(&d, 7).0 == StateOfDate::Dated);
    let older = timeline(&d, &[3]).unwrap();
    assert_eq!(reason(&d, &[3], &widget, &older), "");
    assert!(array(&older).unwrap().iter().all(|v| v["created"] == 0));
    let recent = timeline(&d, &[0, 8, 9]).unwrap();
    assert_eq!(recent[0]["created"], 1);
    assert_eq!(recent[29]["closed"], 1);
}
