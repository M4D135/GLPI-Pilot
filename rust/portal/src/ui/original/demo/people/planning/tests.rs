use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
fn call(d: &mut Demo, op: &str, a: Value) -> Local<Value> {
    d.read(op, &a, &Value::Null, &Value::Null, 7)
}
fn init() -> (Demo, Value) {
    let f: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/planning.json"
    )))
    .unwrap();
    let mut d = Demo::at(Value::Null, super::super::time("01/03/2024 16:00").unwrap()).unwrap();
    for (key, p) in f["prefs"].as_object().unwrap() {
        call(
            &mut d,
            "workplace.technicians.save",
            json!({"technicianKey":key,"preference":p}),
        )
        .unwrap();
    }
    let s = &f["shared"]["scenario"];
    call(
        &mut d,
        "workplace.planning.save",
        json!({"name":s["name"],"date":"2024-03-01"}),
    )
    .unwrap();
    for p in s["assignments"].as_array().unwrap() {
        call(&mut d,"workplace.planning.assign",json!({"revision":7,"ticketKey":p["ticketKey"],"technicianKey":p["technicianKey"],"minutes":p["estimatedMinutes"],"note":p["note"]})).unwrap();
    }
    (d, f)
}
#[test]
fn planning_loads_and_recommendations_match_reference() {
    let (mut d, f) = init();
    let r = call(
        &mut d,
        "workplace.planning.get",
        json!({"revision":7,"pageSize":1,"proposalPage":1}),
    )
    .unwrap();
    assert_eq!(r["total"], f["count"]);
    assert_eq!(r["tickets"], json!([f["first"]]));
    assert_eq!(r["proposalTotal"], 2);
    assert_eq!(r["proposals"][0]["ticketKey"], f["second"]["key"]);
    assert_eq!(r["coverage"], f["coverage"]);
    for (i, l) in f["loads"].as_array().unwrap().iter().enumerate() {
        assert_eq!(r["loads"][i], *l)
    }
    let rec = call(
        &mut d,
        "workplace.planning.recommend",
        json!({"revision":7,"requiredSkills":["Réseau"],"ticketKey":f["first"]["key"]}),
    )
    .unwrap();
    assert_eq!(rec["recommendations"].as_array().unwrap().len(), 6);
    for (i, c) in f["recommendations"].as_array().unwrap().iter().enumerate() {
        assert_eq!(rec["recommendations"][i], *c)
    }
    assert_eq!(rec["estimates"][0]["estimate"]["minutes"], 20);
}
#[test]
fn planning_csv_matches_export_service_bytes_and_keeps_private_notes_out_of_roster() {
    let (d, f) = init();
    let (csv, n) = d
        .export_plan("workplace.planning.export", &json!({"revision":7}), 7)
        .unwrap();
    assert_eq!(n, 2);
    assert_eq!(STANDARD.encode(csv), f["csv"]);
    let (csv, n) = d
        .export_plan("workplace.technicians.export", &json!({"revision":7}), 7)
        .unwrap();
    let t = String::from_utf8(csv).unwrap();
    assert_eq!(n, 6);
    assert!(t.contains("Indéterminé"));
    assert!(!t.contains("Transfert"));
    assert!(
        d.export_plan("workplace.technicians.export", &json!({"revision":8}), 7)
            .is_err()
    );
}
#[test]
fn planning_dispatch_checks_every_reference_before_replacing_a_local_proposal() {
    let (mut d, f) = init();
    let x = call(&mut d, "workspace.publishDispatch", json!({"revision":7})).unwrap();
    assert_eq!(x["payload"], f["shared"]);
    let mut altered = x.clone();
    altered["payload"]["references"][0] = f["shared"]["references"][1].clone();
    assert_eq!(
        d.preview_dispatch(&altered, "test").unwrap_err(),
        f["duplicate"]
    );
    for (path, v) in [
        (
            "/payload/references/1/url",
            json!("https://example.invalid/front/ticket.form.php?id=2"),
        ),
        ("/payload/references", json!([])),
        ("/payload/installation", json!("https://other.invalid")),
        ("/payload/scenario/assignments/1/ticketId", json!("4")),
        ("/payload/scenario/version", json!(2)),
    ] {
        let mut bad = x.clone();
        *bad.pointer_mut(path).unwrap() = v;
        assert!(d.apply_dispatch(&bad).is_err());
    }
    assert!(d.previous_scenario.is_none());
    let id = json!({"id":x["id"]});
    let r = call(&mut d, "workspace.operation.preview", id.clone()).unwrap();
    assert_eq!(r["changes"].as_array().unwrap().len(), 5);
    call(
        &mut d,
        "workplace.planning.remove",
        json!({"ticketKey":f["second"]["key"]}),
    )
    .unwrap();
    assert!(
        call(
            &mut d,
            "workspace.operation.apply",
            json!({"token":r["token"]})
        )
        .is_err()
    );
    assert_eq!(d.scenario.assignments.len(), 1);
    call(
        &mut d,
        "workplace.planning.remove",
        json!({"ticketKey":f["second"]["key"]}),
    )
    .unwrap();
    assert_eq!(d.scenario.assignments.len(), 1);
    let r = call(&mut d, "workspace.operation.preview", id).unwrap();
    let args = json!({"token":r["token"]});
    assert_eq!(
        call(&mut d, "workspace.operation.apply", args.clone()).unwrap()["route"],
        "planning"
    );
    assert_eq!(json!(d.scenario), f["shared"]["scenario"]);
    assert_eq!(d.previous_scenario.as_ref().unwrap().assignments.len(), 1);
    assert!(call(&mut d, "workspace.operation.apply", args).is_err());
}
#[test]
fn planning_bad_input_stale_view_and_unavailable_colleague_need_explicit_action() {
    let (mut d, f) = init();
    let mut a = json!({"ticketKey":f["first"]["key"],"technicianKey":"CAMILLE EXEMPLE","revision":7,"minutes":0});
    assert_eq!(
        call(&mut d, "workplace.planning.assign", a.clone()).unwrap_err(),
        CONFIRM
    );
    a["overrideConfirmed"] = json!(true);
    assert_eq!(
        call(&mut d, "workplace.planning.assign", a.clone()).unwrap_err(),
        f["invalid"]
    );
    assert_eq!(
        call(
            &mut d,
            "workplace.planning.save",
            json!({"date":"2101-02-01"})
        )
        .unwrap_err(),
        f["dateError"]
    );
    assert!(call(&mut d, "workplace.planning.save", json!({"clear":true})).is_err());
    for op in OPS {
        assert!(call(&mut d, op, json!({"revision":8})).is_err())
    }
    assert_eq!(json!(d.scenario), f["shared"]["scenario"]);
    a["minutes"] = json!(60);
    call(&mut d, "workplace.planning.assign", a).unwrap();
    assert_eq!(d.scenario.assignments.len(), 2);
    assert_eq!(
        d.scenario.assignments.last().unwrap().technician_key,
        "CAMILLE EXEMPLE"
    );
}
#[test]
fn planning_handover_previews_without_mutation_and_saves_only_valid_entries() {
    let (mut d, f) = init();
    let mut a = json!({"technicianKey":"ALEX EXEMPLE","revision":7,"requiredSkills":["Réseau"]});
    assert!(call(&mut d, "workplace.technicians.relief", a.clone()).is_err());
    let result = call(&mut d, "workplace.planning.handover", a.clone()).unwrap();
    assert!(result["proposed"].as_u64().unwrap() > 0);
    assert_eq!(json!(d.scenario), f["shared"]["scenario"]);
    a["save"] = json!(true);
    assert_eq!(
        call(&mut d, "workplace.planning.handover", a).unwrap()["text"],
        result["text"]
    );
    d.scenario.validate(&d).unwrap();
    let r = call(
        &mut d,
        "workplace.technicians.relief",
        json!({"revision":7,"technicianKey":"CAMILLE EXEMPLE","date":"2024-03-01"}),
    )
    .unwrap();
    assert!(r["empty"] == true || r["candidates"].as_array().unwrap().len() == 6);
}
