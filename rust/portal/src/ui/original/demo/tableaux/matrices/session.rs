//! Windows reference uses ten isolated SessionFixture inputs. Use only a
//! freshly calculated Rust run to open each widget and read its source rows.
use super::*;
use crate::ui::original::{demo::correspondance, preferences};
use glpi_pilot::{copies::lists::List, permissions::Role};

fn fixtures() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/matrices-session.json")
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
    correspondance::State::restored(&json!({"columnMappings":case["mappings"],"multiValueSeparators":case["multiValueSeparators"]})).unwrap()
}
fn source<'a>(table: &'a List, mapping: &'a correspondance::State) -> Source<'a> {
    Source::local(
        table,
        &json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}}),
        "synthetic-technical-session",
        Default::default(),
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
    let widgets = ["group-status", "category-status", "type-status"]
        .map(|k| json!({"id":format!("widget-{k}"),"kind":"matrix","sourceKey":k}));
    s["dashboard"]["layout"] = json!({"version":1,"activeBoardId":"summary",
        "boards":[{"id":"summary","name":"Matrices","widgets":widgets}]});
    s
}
#[test]
fn matrices_640_replay_56_commands_for_the_three_status_charts() {
    let reference = fixtures();
    let cases = array(&reference["cases"]).unwrap();
    assert_eq!(cases.len(), 10);
    let mut total = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let data = table(case);
        let mapping = mapping(case);
        let source = source(&data, &mapping);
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
        for (i, step) in array(&case["calls"]).unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let fault = step["fault"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let key = step["key"].as_str().unwrap();
            let mut args = step["args"].clone();
            if op == "dashboard.get" {
                args = view.clone();
            } else {
                args["kind"] = json!("matrix");
                args["key"] = json!(key);
                args["revision"] = json!(rev + u64::from(fault == "revision"));
                if fault != "global" {
                    args["widgetId"] = if fault == "widget" {
                        json!("missing")
                    } else {
                        json!(format!("widget-{key}"))
                    };
                }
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
                Ok(v) if op == "dashboard.get" => (slice(&v), ""),
                Ok(v) => (v, ""),
            };
            assert_eq!(step["error"], error, "{mode} {i} {op}");
            assert_eq!(step["result"], answer, "{mode} {i} {op}");
            assert!(answer.get("_text").is_none());
            assert_eq!(step["unchanged"], settings == before, "{mode} {i} {op}");
            total += 1;
        }
    }
    assert_eq!(total, 56);
}

#[test]
fn four_hundred_visible_cells_do_not_truncate_pages_or_detail() {
    let rows = (0..103)
        .map(|i| vec![format!("G{i:03}"), "Nouveau".to_owned()])
        .collect();
    let data = List::from_snapshot(vec!["Groupe".into(), "Statut".into()], rows).unwrap();
    let mapping = mapping(&json!({"mappings":{"group":"Groupe","status":"Statut"}}));
    let source = source(&data, &mapping);
    let mut settings = settings();
    let mut state = State::default();
    let run = state
        .dispatch(
            &source,
            "dashboard.get",
            &json!({"boardId":"summary"}),
            &mut settings,
            1,
        )
        .unwrap();
    let card = &run["widgets"][0]["content"];
    assert_eq!(card["total"], 412);
    assert_eq!(array(&card["cells"]).unwrap().len(), 400);
    assert_eq!(array(&card["rowTotals"]).unwrap().len(), 100);
    let mut args = json!({"kind":"matrix","key":"group-status","widgetId":"widget-group-status",
        "runId":run["runId"],"revision":1,"offset":400,"limit":5});
    let page = state
        .dispatch(&source, "dashboard.data", &args, &mut settings, 1)
        .unwrap();
    assert_eq!(page["total"], 412);
    assert_eq!(array(&page["rows"]).unwrap().len(), 5);
    assert_eq!(page["rows"][4]["rowLabel"], "G101");
    args["label"] = json!("G101");
    args["columnLabel"] = json!("Nouveau");
    args["offset"] = json!(0);
    let detail = state
        .dispatch(&source, "dashboard.rows", &args, &mut settings, 1)
        .unwrap();
    assert_eq!(detail["rows"][0]["index"], 101);
}

#[test]
fn row_filters_use_exact_names_active_status_and_the_original_scope() {
    let cases = fixtures();
    let groups = json!([{"kind":"matrix-row","sourceKey":"group-status","value":"Nord"}]);
    let category =
        json!([{"kind":"matrix-row","sourceKey":"category-status","value":"ÉCOLE > PC"}]);
    for case in array(&cases["cases"]).unwrap() {
        let data = table(case);
        let mapping = mapping(case);
        let d = source(&data, &mapping);
        let rows = (0..data.rows().len()).collect::<Vec<_>>();
        match case["mode"].as_str().unwrap() {
            "standard" => {
                assert_eq!(filtered(&d, &rows, &groups).unwrap(), [0, 1, 2, 7]);
                assert_eq!(filtered(&d, &rows, &category).unwrap(), [6]);
                let both = json!([
                    {"kind":"matrix-row","sourceKey":"group-status","values":["nord","NORD"]},
                    {"kind":"matrix-row","sourceKey":"group-status","value":"Sud"}
                ]);
                assert_eq!(filtered(&d, &rows, &both).unwrap(), [0, 7]);
                let without_south = json!([
                    {"kind":"matrix-row","sourceKey":"group-status","value":"Nord"},
                    {"kind":"matrix-row","sourceKey":"group-status","value":"sud","exclude":true}
                ]);
                assert_eq!(filtered(&d, &rows, &without_south).unwrap(), [1, 2]);
                let branch = json!([{"kind":"distribution","sourceKey":"category","value":"École","includeDescendants":true}]);
                assert_eq!(filtered(&d, &rows, &branch).unwrap(), [6]);
                let mut values = (0..2047).map(|i| format!("G{i}")).collect::<Vec<_>>();
                values.push("Nord".into());
                let many =
                    json!([{"kind":"matrix-row","sourceKey":"group-status","values":values}]);
                assert_eq!(filtered(&d, &rows, &many).unwrap(), [0, 1, 2, 7]);
                let mut exclude = groups.clone();
                exclude[0]["exclude"] = json!(true);
                assert_eq!(filtered(&d, &rows, &exclude).unwrap(), [3, 4, 5, 6, 8]);
            }
            "noStatus" | "noGroup" | "unknown" | "unmapped" => {
                assert_eq!(
                    filtered(&d, &rows, &groups),
                    Err("Tableau croisé du filtre indisponible : group-status")
                );
            }
            _ => {}
        }
    }
}
