//! Windows reference runs only. The session data contains no live installation
//! or generated IDs. Obtain run and widget identities from each Rust reply.
use super::super::{State, check_access, inactive, layout_for};
use super::*;
use crate::ui::original::{demo::correspondance, pilot, preferences};
use glpi_pilot::{copies::lists::List, permissions::Role};

const COPY: &str = "dashboard.business.copy";

fn rows(v: &Value) -> &[Value] {
    list(v).unwrap()
}

fn rule(raw: &Value) -> Value {
    // Project the settings a second time without running the editor parser:
    // missing properties must not silently acquire a default in this check.
    if raw.is_null() {
        return Value::Null;
    }
    json!({"unit":raw["unit"],"denominatorKey":raw["denominatorKey"],
        "warningValue":raw["warningValue"], "criticalValue":raw["criticalValue"],
        "lowerIsBetter":raw["lowerIsBetter"]})
}

fn filters(v: &Value) -> Vec<&Value> {
    rows(v).iter().map(|f| &f["sourceKey"]).collect()
}

fn thresholds(board: &Value) -> Value {
    let Some(w) = rows(&board["widgets"]).iter().find(|w| {
        w["kind"] == "metric"
            && w["presentation"] == "weather-volume"
            && w["sourceKey"] == "active"
            && w["hidden"] != true
            && rows(&w["filters"]).is_empty()
    }) else {
        return Value::Null;
    };
    let saved = &board["savedSelection"];
    let selections = rows(&w["selectionThresholds"])
        .iter()
        .map(|s| {
            json!({
                "filters":filters(&s["scope"]["commonFilters"]), "rule":rule(s)
            })
        })
        .collect::<Vec<_>>();
    json!({
        "policy":rule(&w["weatherThresholdPolicy"]), "selections":selections,
        "cross":(!saved.is_null()).then(||filters(&saved["crossFilters"])), "focus":saved["focusKeys"]
    })
}

fn state_of(settings: &Value) -> Value {
    let d = &settings["dashboard"];
    let layout = &d["layout"];
    let boards = rows(&layout["boards"]);
    let active = boards
        .iter()
        .position(|v| v["id"] == layout["activeBoardId"])
        .unwrap();
    let weather = rows(&d["business"]["boardOverrides"])
        .iter()
        .find(|b| b["id"] == "business-weather")
        .map(thresholds);
    json!({"active":active,"count":boards.len(),"name":boards[active]["name"],
        "weather":weather,"copied":thresholds(&boards[active])})
}

fn weather_of(run: &Value) -> Value {
    let widget = rows(&run["widgets"])
        .iter()
        .find(|w| {
            w["settings"]["sourceKey"] == "active"
                && rows(&w["settings"]["filters"]).is_empty()
                && w["weatherSelection"]["canEdit"] == true
        })
        .expect("active weather widget");
    let selection = &widget["weatherSelection"];
    let evaluation = &selection["evaluation"];
    json!({"configured":selection["configured"],"editable":selection["canEdit"],
        "mode":evaluation["mode"],"value":evaluation["evaluatedValue"],
        "numerator":evaluation["numerator"],"denominator":evaluation["denominator"],
        "state":widget["content"]["volumeWeather"]["state"]})
}

fn identifiers(board: &Value) -> impl Iterator<Item = &str> {
    std::iter::once(board["id"].as_str().unwrap()).chain(
        rows(&board["widgets"])
            .iter()
            .map(|w| w["id"].as_str().unwrap()),
    )
}

fn check_copy(source: &Value, before: &Value, settings: &Value, response: &Value) -> Value {
    let previous = rows(&before["dashboard"]["layout"]["boards"]);
    let layout = &settings["dashboard"]["layout"];
    let boards = rows(&layout["boards"]);
    assert_eq!(boards.len(), previous.len() + 1);
    let current = boards.last().unwrap();
    assert_eq!(current["id"], layout["activeBoardId"]);
    assert_eq!(response, &json!({"saved":true,"boardId":current["id"]}));
    let mut ids = previous
        .iter()
        .chain([source])
        .flat_map(identifiers)
        .collect::<BTreeSet<_>>();
    let fresh = identifiers(current).all(|key| crate::analytics::guid(key) && ids.insert(key));
    let widgets = rows(&current["widgets"]);
    assert_eq!(widgets.len(), rows(&source["widgets"]).len());
    let mut expected = source.clone();
    expected["name"] = current["name"].clone();
    expected["id"] = current["id"].clone();
    let mut remap = BTreeMap::new();
    for (old, new) in expected["widgets"]
        .as_array_mut()
        .unwrap()
        .iter_mut()
        .zip(widgets)
    {
        remap.insert(old["id"].as_str().unwrap().to_owned(), new["id"].clone());
        old["id"] = new["id"].clone();
    }
    if let Some(deck) = expected["presentation"].as_object_mut() {
        for slide in deck["slides"].as_array_mut().unwrap() {
            for item in slide["items"].as_array_mut().unwrap() {
                item["widgetId"] = remap[item["widgetId"].as_str().unwrap()].clone();
            }
        }
    }
    let placements = rows(&current["presentation"]["slides"])
        .iter()
        .flat_map(|s| rows(&s["items"]))
        .map(|item| {
            widgets
                .iter()
                .position(|w| w["id"] == item["widgetId"])
                .unwrap()
        })
        .collect::<Vec<_>>();
    json!({"fresh":fresh,"widgets":widgets.len(),"placements":placements,"equivalent":expected==*current,
        "previousUnchanged":previous==&boards[..previous.len()]})
}

fn arguments(
    step: &Value,
    state: &mut State,
    data: &Source<'_>,
    settings: &mut Value,
    rev: u64,
) -> Value {
    let mut a = step["args"].clone();
    if step["op"] == COPY {
        return a;
    }
    let view = &step["view"];
    if view.is_null() {
        a["runId"] = json!("absent");
        a["widgetId"] = json!("absent");
    } else {
        let run = state
            .dispatch(data, "dashboard.get", view, settings, rev)
            .unwrap();
        let widget = &run["widgets"][step["widget"].as_u64().unwrap() as usize];
        if step["fault"] == "other" {
            assert_eq!(widget["settings"]["kind"], "note");
        } else {
            assert_eq!(widget["settings"]["sourceKey"], "active");
            assert_eq!(widget["weatherSelection"]["canEdit"], true);
        }
        a["runId"] = if step["fault"] == "run" {
            json!("absent")
        } else {
            run["runId"].clone()
        };
        a["widgetId"] = if step["fault"] == "missing" {
            json!("absent")
        } else {
            widget["id"].clone()
        };
        if step["fault"] == "stale" {
            let replaced = state
                .dispatch(data, "dashboard.get", view, settings, rev)
                .unwrap();
            assert_ne!(replaced["runId"], run["runId"]);
        }
    }
    a["revision"] = json!(rev + u64::from(step["fault"] == "revision"));
    a
}

#[test]
fn thresholds_640_replay_31_session_operations_with_restored_settings() {
    let reference: Value = serde_json::from_str(
        include_str!("../../../../../../../parity/thresholds-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let table = List::from_snapshot(
        serde_json::from_value(reference["headers"].clone()).unwrap(),
        serde_json::from_value(reference["rows"].clone()).unwrap(),
    )
    .unwrap();
    let mapping = correspondance::State::restored(
        &json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}),
    )
    .unwrap();
    let data = Source::local(
        &table,
        &json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}}),
        "synthetic-technical-session",
        Default::default(),
        &mapping,
    );
    assert!(data.ready());
    let steps = rows(&reference["steps"]);
    assert_eq!(steps.len(), 31);
    for loaded in [false, true] {
        let rev = u64::from(loaded);
        let mut state = State::default();
        let mut settings = preferences::defaults();
        let mut stored = None;
        for (i, step) in steps
            .iter()
            .enumerate()
            .filter(|(_, r)| r["loaded"] == loaded)
        {
            let op = step["op"].as_str().unwrap();
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let a = arguments(step, &mut state, &data, &mut settings, rev);
            let before = settings.clone();
            let result = check_access(role, op).and_then(|_| {
                if loaded {
                    state.dispatch(&data, op, &a, &mut settings, rev)
                } else if op == COPY {
                    state.standalone(op, &a, &mut settings, rev, |next| {
                        stored = Some(pilot::snapshot(next)?);
                        Ok(())
                    })
                } else {
                    Err(inactive(&a, rev))
                }
            });
            assert_eq!(
                result.as_ref().err().copied().unwrap_or(""),
                step["error"],
                "case {i}: {op}"
            );
            let saved = result.as_ref().is_ok_and(|v| v["saved"] == true);
            assert_eq!(json!(saved), step["saved"], "case {i}: saved");
            assert_eq!(
                json!(settings == before),
                step["unchanged"],
                "case {i}: mutation"
            );
            let mut copy = Value::Null;
            let mut revision = rev;
            let mut changes = Vec::new();
            if let Ok(v) = result {
                assert!(saved);
                if loaded && settings != before {
                    stored = Some(pilot::snapshot(&settings).unwrap());
                }
                if op == COPY {
                    let key = super::super::group(&a).unwrap();
                    let original = layout_for(&before, &key, loaded.then_some(&data)).unwrap();
                    copy = check_copy(&original["boards"][0], &before, &settings, &v);
                    if before["dashboard"] != settings["dashboard"] {
                        changes.push("settings.changed");
                    }
                } else {
                    assert_eq!(v["settings"], settings, "case {i}: settings reply");
                    revision = v["revision"].as_u64().unwrap();
                    changes.push("settings.changed");
                    assert!(state.run.is_none(), "case {i}: consumed calculation");
                }
            } else {
                assert_eq!(settings, before, "case {i}: error mutated settings");
            }
            assert_eq!(copy, step["copy"], "case {i}: regenerated IDs and layout");
            assert_eq!(json!(changes), step["events"], "case {i}: change signals");
            assert_eq!(
                json!(revision as i64 - rev as i64),
                step["delta"],
                "case {i}: source revision"
            );
            assert_eq!(state_of(&settings), step["state"], "case {i}: board state");
            let persisted = stored.as_deref().map(|bytes| {
                let reopened = pilot::restore(&preferences::defaults(), bytes).unwrap();
                let same = reopened["dashboard"] == settings["dashboard"];
                // Subsequent calculations read the actual restored policies.
                settings = reopened;
                same
            });
            assert_eq!(
                json!(persisted),
                step["persisted"],
                "case {i}: Windows settings"
            );
            let after = if step["view"].is_null() {
                Value::Null
            } else {
                weather_of(
                    &state
                        .dispatch(&data, "dashboard.get", &step["view"], &mut settings, rev)
                        .unwrap(),
                )
            };
            assert_eq!(after, step["after"], "case {i}: weather after {op}");
        }
    }
}

#[test]
fn thresholds_limited_per_scope_and_failed_edits_are_atomic() {
    let scope = |id: usize| {
        json!({"version":1,"kind":"metric","sourceIdentity":format!("{id:064x}"),
        "interpretationIdentity":"B".repeat(64),"sourceKey":"active","commonFilters":[],"widgetFilters":[]})
    };
    let mut board = json!({"widgets":[{"id":"stock","kind":"metric","presentation":"weather-volume","selectionThresholds":[]}]});
    let mut editor = Selection {
        saved: json!({"focusKeys":[],"crossFilters":[],"technicianKey":""}),
        ..Default::default()
    };
    let a = json!({"widgetId":"stock","warningValue":2.5,"criticalValue":5.5});
    for i in 1..=64 {
        editor.scopes.insert("stock".into(), scope(i));
        editor.update(&mut board, &a, false).unwrap();
    }
    let full = board.clone();
    editor.scopes.insert("stock".into(), scope(65));
    assert_eq!(editor.update(&mut board, &a, false), Err(MAX_RULES));
    assert_eq!(board, full);
    assert_eq!(
        editor.update(
            &mut board,
            &json!({"widgetId":"stock","mode":"📉".repeat(11)}),
            false
        ),
        Err("Champ texte invalide : mode")
    );
    assert_eq!(
        editor.update(&mut board, &json!({"widgetId":"stock"}), false),
        Err("Argument requis : warningValue")
    );
    assert_eq!(board, full);
    editor.scopes.insert("stock".into(), scope(2));
    let mut replace = a;
    replace["warningValue"] = json!(4.25);
    replace["selectionKey"] = json!("foreign");
    editor.update(&mut board, &replace, false).unwrap();
    let rules = rows(&board["widgets"][0]["selectionThresholds"]);
    assert_eq!(rules.len(), 64);
    assert_eq!(rules.last().unwrap()["scope"], scope(2));
    assert_eq!(rules.last().unwrap()["warningValue"], 4.25);
    editor
        .update(&mut board, &json!({"widgetId":"stock"}), true)
        .unwrap();
    assert_eq!(rows(&board["widgets"][0]["selectionThresholds"]).len(), 63);
}
