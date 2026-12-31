use super::super::{List, correspondance::State as Mapping, tableaux::check_access};
use super::*;
use glpi_pilot::permissions::Role;

#[test]
fn filtered_dashboard_impact_without_mutating_the_profile() {
    let scenes: Vec<Value> = serde_json::from_str(include_str!(
        "../../../../../../parity/querylinks-session.json"
    ))
    .unwrap();
    let mapping =
        Mapping::restored(&json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}))
            .unwrap();
    let mut ids = HashSet::new();
    let mut widgets = 0;
    let mut refused = 0;
    let mut partial = 0;
    assert_eq!(scenes.len(), 4);
    for scene in scenes {
        let mut state = State::original();
        state.refresh(Some(vec![scene["saved"].clone()])).unwrap();
        let data = List::from_snapshot(
            serde_json::from_value(scene["headers"].clone()).unwrap(),
            serde_json::from_value(scene["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mut session = json!({"historical":true,"date":scene["extractedAt"],"complete":scene["complete"],"queryDashboard":scene["desk"]});
        if scene["states"].is_array() {
            session["queryTerrainWidth"] = scene["nativeWidth"].clone()
        }
        for (i, c) in scene["calls"].as_array().unwrap().iter().enumerate() {
            let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
            let input = &c["input"];
            let rev = input["revision"].as_u64().unwrap();
            let loc = format!("{} {i}", scene["mode"]);
            check_access(role, "queries.preview").unwrap();
            let mut answer = state
                .with_source(
                    Some(&data),
                    &mapping,
                    &session,
                    "queries.preview",
                    input,
                    rev,
                )
                .unwrap();
            let id = answer["runId"].as_str().unwrap();
            let seq = ids.len();
            assert!(guid_id(id) && ids.insert(id.to_owned()));
            answer["runId"] = json!(seq);
            source::tests::compare(&answer, &c["output"], &loc);
            assert_eq!(c["error"], "");
            assert_eq!(state.library(), std::slice::from_ref(&scene["saved"]));
            assert_eq!(session["queryDashboard"], scene["desk"]);
            for w in answer["comparison"]["impacts"].as_array().unwrap() {
                widgets += 1;
                if w["error"] != "" {
                    assert!(w["next"].is_null());
                    refused += 1;
                    if !w["prior"].is_null() {
                        partial += 1
                    }
                }
            }
        }
    }
    assert_eq!((ids.len(), widgets, refused, partial), (12, 168, 48, 6));
}

#[test]
fn historical_query_desk_640() {
    let reference: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/querydesk-session.json"
    ))
    .unwrap();
    let calls = reference["calls"].as_array().unwrap();
    let sources = reference["sources"].as_array().unwrap();
    assert_eq!(sources.len(), 3);
    assert_eq!(calls.len(), 253);
    assert_eq!(
        calls
            .iter()
            .filter(|r| r["op"] == "queries.preview")
            .count(),
        89
    );
    assert_eq!(
        calls
            .iter()
            .filter(|r| r["op"] == "queries.explain")
            .count(),
        164
    );
    assert_eq!(calls.iter().filter(|r| r["error"] != "").count(), 10);
    let mut issued: Vec<Value> = vec![];
    let mut distinct = HashSet::new();
    let mut probes = BTreeSet::new();
    let mut total = 0;
    let mapping =
        Mapping::restored(&json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}))
            .unwrap();
    for (index, data) in sources.iter().enumerate() {
        let mut store = State::original();
        store
            .refresh(Some(vec![reference["saved"].clone()]))
            .unwrap();
        let headers: Vec<String> = serde_json::from_value(data["headers"].clone()).unwrap();
        let mut unique = headers.clone();
        if index < 2 {
            unique[8] = "Zone.2".to_owned()
        }
        let mut list = List::from_snapshot(
            unique,
            serde_json::from_value(data["rows"].clone()).unwrap(),
        )
        .unwrap();
        list.headers = headers;
        let mut session = json!({
           "date":data["extractedAt"],"complete":data["complete"],"historical":true,
           "queryDashboard":{"layout":{"boards":reference["layout"]},"personalLayout":{"boards":reference["personal"]},"personalTechnician":""}
        });
        if data["states"].is_array() {
            session["queryTerrainWidth"] = data["nativeWidth"].clone();
        }
        for (n, test) in calls
            .iter()
            .enumerate()
            .filter(|(_, r)| r["source"] == index)
        {
            let op = test["op"].as_str().unwrap();
            let mut input = test["input"].clone();
            let label = format!("{n} {op} {}", input["query"]["name"]);
            let previous = store.run.as_ref().map(|r| r.id.clone());
            if let Some(id) = input["runId"].as_u64() {
                input["runId"] = issued[id as usize].clone()
            }
            let role = Role::parse(test["role"].as_str().unwrap()).unwrap();
            let revision = test["revision"].as_u64().unwrap();
            let result = check_access(role, op).and_then(|()| {
                store.with_source(Some(&list), &mapping, &session, op, &input, revision)
            });
            match result {
                Ok(mut actual) => {
                    assert_eq!(test["error"], "", "{label}");
                    if op == "queries.preview" {
                        let id = actual["runId"].as_str().unwrap().to_owned();
                        assert!(guid_id(&id) && distinct.insert(id.clone()), "{label}");
                        actual["runId"] = json!(issued.len());
                        issued.push(json!(id));
                        if index == 2 {
                            probes.insert(input["query"]["baseProbe"].as_str().unwrap().to_owned());
                        }
                    }
                    source::tests::compare(&actual, &test["output"], &label);
                }
                Err(error) => {
                    assert_eq!(test["error"], error, "{label}");
                    assert!(test["output"].is_null(), "{label}");
                    assert_eq!(
                        previous,
                        store.run.as_ref().map(|r| r.id.clone()),
                        "{label}"
                    )
                }
            }
            total += 1;
            assert_eq!(store.library(), std::slice::from_ref(&reference["saved"]));
            assert!(changes(op).is_empty());
        }
    }
    assert_eq!(total, calls.len());
    assert_eq!(probes.len(), 52);
    assert_eq!(issued.len(), 85);
}

fn clock() -> Value {
    json!({"date":"2026-10-22T09:00:00+00:00","historical":true,"complete":false})
}
fn preview(s: &mut State, list: &List, session: &Value, query: &Value) -> Value {
    s.with_source(Some(list),&Mapping::default(),session,"queries.preview",
     &json!({"query":query,"revision":41,"queryTerrainWidth":2,"queryDashboard":{"personalTechnician":"externe"}}),41).unwrap()
}
#[test]
fn refusal_is_not_a_measured_zero_or_permission_to_export() {
    let mut state = State::original();
    let table =
        List::csv("ID;Titre;Ville détectée;Repérage ville\n2;Alpha;Alpha;Reconnue").unwrap();
    let q = json!({"name":"Localisation","id":"11111111111111111111111111111111","baseProbe":"city-matched"});
    let mut s = clock();
    let absent = preview(&mut state, &table, &s, &q);
    assert_eq!(absent["available"], false);
    assert!(absent["metric"]["value"].is_null());
    assert!(absent["metric"]["sample"].is_null());
    assert!(absent["metric"]["missingSample"].is_null());
    assert!(
        state
            .projection(&table, &json!({"revision":41,"runId":absent["runId"]}), 41)
            .is_err()
    );
    s["queryTerrainWidth"] = json!(2);
    let bound = preview(&mut state, &table, &s, &q);
    assert_eq!(bound["available"], true);
    assert_eq!(bound["rows"], 1);
    assert!(
        bound["metric"]["explanation"]
            .as_str()
            .unwrap()
            .contains("incomplet")
    );
    let broken =
        List::csv("ID;Titre;Ville détectée;Repérage ville\n2;Alpha;Alpha;Reconnue\n3;B;;?")
            .unwrap();
    let other = preview(&mut state, &broken, &s, &q);
    assert_eq!(other["available"], false);
    assert!(
        other["message"]
            .as_str()
            .unwrap()
            .contains("ne couvre pas exactement")
    );
}
#[test]
fn concat_limits_and_rune_count_follow_source_rules() {
    let mut state = State::original();
    let mut q = json!({"name":"Calcul borné","id":"22222222222222222222222222222222","aggregate":"sum","aggregateField":"calc:n",
    "computedFields":[{"key":"n","label":"Longueur","function":"length","field":"role:title"}]});
    let small = List::csv("ID;Titre\n1;A🧰").unwrap();
    let count = preview(&mut state, &small, &clock(), &q);
    assert_eq!(count["metric"]["value"].as_f64(), Some(2.0));
    assert_eq!(count["metric"]["unit"], "caractères");
    let mut key = "role:title".to_owned();
    let mut fields = vec![];
    for i in 0..6 {
        fields.push(json!({"key":format!("x{i}"),"label":"Double","function":"concat","field":key,"otherField":key}));
        key = format!("calc:x{i}");
    }
    q["aggregate"] = "distinct".into();
    q["computedFields"] = json!(fields);
    q["aggregateField"] = key.into();
    let huge = List::csv(&format!("ID;Titre\n1;{}", "🧰".repeat(900))).unwrap();
    let rejected = preview(&mut state, &huge, &clock(), &q);
    assert_eq!(rejected["available"], false);
    assert_eq!(rejected["message"], native::TOO_LONG);
}
#[test]
fn local_numeric_rules_and_reversed_dynamic_bounds_are_preserved() {
    let list = List::csv("ID;Nombre;Bas;Haut\n1;1.234,75;20;10\n2;20;5;30").unwrap();
    let settings = Mapping::restored(&json!({"numberCulture":"de-DE"})).unwrap();
    let mut s = State::original();
    let q = json!({"id":"33333333333333333333333333333333","name":"Montants","aggregate":"sum","aggregateField":"column:Nombre"});
    let mut a = json!({"query":q,"revision":15});
    let sum = s
        .with_source(Some(&list), &settings, &clock(), "queries.preview", &a, 15)
        .unwrap();
    assert_eq!(sum["metric"]["value"].as_f64(), Some(1254.75));
    a["query"]["conditions"] = json!([{"field":"column:Nombre","operator":"number-outside","valueSource":"field","value":"column:Bas","value2Source":"field","value2":"column:Haut"}]);
    let interval = s
        .with_source(Some(&list), &settings, &clock(), "queries.preview", &a, 15)
        .unwrap();
    assert_eq!(interval["available"], true);
    assert_eq!(interval["rows"], 0);
    assert_eq!(interval["unknownRows"], 1);
    assert!(interval["metric"]["value"].is_null());
}
