//! Replay only synthetic session inputs. Session and participant selectors for
//! follow-up calls are validated against Rust's own calculated scopes.
use super::*;
use crate::ui::original::{demo::correspondance, preferences};
use glpi_pilot::{copies::lists::List, permissions::Role};

fn fixtures() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/participation-session.json")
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
fn source<'a>(table: &'a List, mapping: &'a correspondance::State) -> Source<'a> {
    Source::local(
        table,
        &json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}}),
        "synthetic-technical-session",
        Default::default(),
        mapping,
    )
}
fn slice(run: &Value, configured: bool) -> Value {
    let w = array(&run["widgets"])
        .unwrap()
        .iter()
        .find(|w| {
            w["settings"]["kind"] == "participation"
                && w["id"]
                    .as_str()
                    .unwrap()
                    .starts_with("business-configured-")
                    == configured
        })
        .unwrap();
    json!({"id":w["id"],"available":w["available"],"unavailableReason":w["unavailableReason"],
        "rowCount":w["rowCount"],"content":w["content"]})
}

#[test]
fn participation_640_replays_62_technical_and_user_operations() {
    let reference = fixtures();
    let cases = array(&reference["cases"]).unwrap();
    assert_eq!(cases.len(), 11);
    let mut total = 0;
    for case in cases {
        let mode = case["mode"].as_str().unwrap();
        let data = table(case);
        let mapping = mapping(case);
        let source = source(&data, &mapping);
        let rev = case["revision"].as_u64().unwrap();
        let view = &case["view"];
        let configured = mode == "roster";
        let mut settings = preferences::defaults();
        if configured {
            settings["dashboard"]["layout"]["boards"]
                .as_array_mut()
                .unwrap()
                .push(json!({
                    "id":"my-board","name":"Équipe","widgets":[
                        {"id":"authors","kind":"participation","sourceKey":"authors","topCount":8,
                        "participationRoster":case["roster"]}
                    ]
                }));
        }
        let before = settings.clone();
        let mut state = State::default();
        let run = state
            .dispatch(&source, "dashboard.get", view, &mut settings, rev)
            .unwrap();
        let current = slice(&run, configured);
        assert_eq!(current, case["current"], "{mode}: dashboard.get");
        assert_eq!(settings, before);
        total += 1;
        let mut clipboard = String::new();
        for (i, step) in array(&case["calls"]).unwrap().iter().enumerate() {
            let op = step["op"].as_str().unwrap();
            let fault = step["fault"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let mut args = step["args"].clone();
            if op == "dashboard.get" {
                args = view.clone();
            } else {
                args["kind"] = json!("participation");
                args["revision"] = json!(rev + u64::from(fault == "revision"));
                args["widgetId"] = if fault == "widget" {
                    json!("missing")
                } else {
                    current["id"].clone()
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
                        v = slice(&v, configured)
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
    assert_eq!(total, 62);
}

#[test]
fn roster_limits_identity_and_utf16_are_checked_before_projection() {
    for (entry, expected) in [
        (json!({"name":"😀".repeat(81)}), ENTRY),
        (json!({"identity":"id: 42"}), IDENTITY),
        (json!({"identity":"NOM: "}), IDENTITY),
        (json!({"name":"A","aliases":vec!["alias";17]}), ENTRY),
        (json!({"name":"A","aliases":[" "]}), ENTRY),
        (Value::Null, ENTRY),
    ] {
        assert_eq!(
            validate_widget(&json!({"participationRoster":[entry]})),
            Err(expected)
        );
    }
    let entry = json!({"name":"😀".repeat(80),"aliases":vec!["alias";16]});
    assert_eq!(
        validate_widget(&json!({"participationRoster":vec![&entry;200]})),
        Ok(())
    );
    assert_eq!(
        validate_widget(&json!({"participationRoster":vec![&entry;201]})),
        Err(ROSTER)
    );
    assert_eq!(clip("ab😀cd", 3), "ab…");
    assert_eq!(clip("ab😀cd", 4), "ab😀…");
    assert_eq!(clip("ab😀cd", 6), "ab😀cd");
}

#[test]
fn scoped_identifiers_and_unknown_status_never_reuse_the_full_population() {
    let cases = fixtures();
    let case = &cases["cases"][0];
    let data = table(case);
    let mapping = mapping(case);
    let source = source(&data, &mapping);
    let widget = json!({"kind":"participation","sourceKey":"authors"});
    let one = content(&source, &[0], &widget, 0, 10).unwrap();
    assert_eq!(one["grain"], "tickets");
    assert_eq!(one["population"], 1);
    let unknown = content(&source, &[5], &widget, 0, 10).unwrap();
    assert_eq!(unknown["population"], 0);
    assert_eq!(unknown["statusAvailable"], false);
    assert_eq!(reason(&widget, &unknown), UNAVAILABLE);
    assert_eq!(unknown["participants"][0]["identity"], "unspecified");
    assert_eq!(unknown["participants"][0]["writers"], Value::Null);
    let empty = content(&source, &[], &widget, 99, 10).unwrap();
    assert_eq!(empty["statusAvailable"], true);
    assert_eq!(empty["participants"], json!([]));
    assert_eq!(empty["total"], 1);
    assert!(content(&source, &[usize::MAX], &widget, 0, 10).is_err());
}

#[test]
fn shared_assignment_counts_once_per_person_and_ignores_empty_members() {
    let case = json!({
        "headers":["ID","Statut","Techniciens","Groupes","Suivis","Tâches"],
        "mappings":{"id":"ID","status":"Statut","assignee":"Techniciens","group":"Groupes","followupAuthor":"Suivis","taskAuthor":"Tâches"},
        "rows":[
            ["1","Nouveau","Ana (1);ANA (1)<br/>Jo (2)","Nord | Sud; NORD","Ana (1)","Jo (2)"],
            ["2","En attente","Non attribué","N/A","Aucune","Non renseigné"],
            ["3","Nouveau","  ","Aucun;N/D","—","0"],
            ["4","Clos","C","Est","Inactif","Inactif"],
            ["5","Nouveau","A,B,a","Sud,Nord","A,N/A","B,B"]
        ]
    });
    let list = table(&case);
    let default_mapping = mapping(&case);
    let d = source(&list, &default_mapping);
    assert_eq!(members(&d, 0, 7), ["Ana (1)", "Jo (2)"]);
    assert_eq!(members(&d, 0, 14), ["Nord", "Sud"]);
    for row in [1, 2] {
        for k in [7, 9, 10, 14] {
            assert!(members(&d, row, k).is_empty());
        }
    }
    assert!(is_missing(d.cell(1, 14)));
    assert!(!is_missing(d.cell(2, 14)));
    let widget = json!({"kind":"participation","sourceKey":"comparison"});
    let observed = content(&d, &[0, 1, 2, 3], &widget, 0, 10).unwrap();
    assert_eq!(observed["population"], 3);
    assert_eq!(observed["total"], 3);
    let actors = array(&observed["participants"]).unwrap();
    for actor in &actors[..2] {
        assert_eq!(actor["assigned"], 1);
        assert_eq!(actor["writers"], 1);
        assert_eq!(actor["both"], 0);
    }
    assert_eq!(actors[2]["assigned"], 2);
    assert_eq!(actors[2]["writers"], 2);
    let comma = correspondance::State::restored(
        &json!({"columnMappings":case["mappings"],"multiValueSeparators":","}),
    )
    .unwrap();
    let custom = source(&list, &comma);
    assert_eq!(members(&custom, 4, 7), ["A", "B"]);
    assert_eq!(members(&custom, 4, 14), ["Sud", "Nord"]);
    assert_eq!(members(&custom, 4, 9), ["A"]);
    assert_eq!(members(&custom, 4, 10), ["B"]);
}
