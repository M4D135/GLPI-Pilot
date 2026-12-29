use super::*;
fn init() -> Demo {
    Demo::at(Value::Null, time("01/03/2024 16:00").unwrap()).unwrap()
}
fn call(d: &mut Demo, n: &str, mut a: Value) -> Local<Value> {
    let op = format!("terrain.tours.{n}");
    assert!(OPS.contains(&op.as_str()));
    a["revision"] = json!(7);
    a["draftVersion"] = json!(d.terrain.tours.version);
    d.tours(&op, &a, 7, None)
}
fn compare(got: &Value, expected: &Value) {
    for (k, v) in expected.as_object().unwrap() {
        if matches!(k.as_str(), "latitude" | "longitude") {
            assert_eq!(got[k].as_f64(), v.as_f64(), "{k}");
        } else {
            assert_eq!(got.get(k), Some(v), "{k}");
        }
    }
}
fn rows(got: &Value, expected: &Value) {
    let g = got.as_array().unwrap();
    let e = expected.as_array().unwrap();
    assert_eq!(g.len(), e.len());
    for (item, reference) in g.iter().zip(e) {
        compare(item, reference);
    }
}
fn create(d: &mut Demo) -> Value {
    call(d, "select", json!({"rows":[0,1,2,4]})).unwrap();
    call(
        d,
        "create",
        json!({"name":"Essai","date":"2024-03-04","technician":"Alex Exemple"}),
    )
    .unwrap()
}
#[test]
fn original_projection_matches_631_and_rejects_stale_pages() {
    let mut d = init();
    let f: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/tours-gui.json"
    )))
    .unwrap();
    let p = call(&mut d, "projection", json!({})).unwrap();
    rows(&p["items"], &f["cities"]);
    assert_eq!(p["completedExcluded"], f["excludedCompletedCount"]);
    let b = call(&mut d, "basket", json!({})).unwrap();
    assert_eq!(
        json!(
            b["items"]
                .as_array()
                .unwrap()
                .iter()
                .map(|r| &r["row"])
                .collect::<Vec<_>>()
        ),
        f["selected"]
    );
    let sites = d
        .tours("terrain.reference.lookup", &json!({"kind":"site"}), 7, None)
        .unwrap();
    for (s, r) in sites["items"]
        .as_array()
        .unwrap()
        .iter()
        .zip(f["points"].as_array().unwrap())
    {
        let place = format!("site:{}", s["value"].as_str().unwrap());
        compare(&call(&mut d, "point", json!({"place":place})).unwrap(), r);
    }
    let changed = call(
        &mut d,
        "projectionMove",
        json!({"cityId":p["items"][0]["cityId"],"delta":1}),
    )
    .unwrap();
    assert_eq!(changed["items"][1]["cityName"], p["items"][0]["cityName"]);
    call(&mut d, "projectionSave", json!({})).unwrap();
    assert_eq!(
        call(&mut d, "projection", json!({})).unwrap()["items"],
        changed["items"]
    );
    assert!(
        d.tours(
            "terrain.tours.projectionSave",
            &json!({"revision":8}),
            8,
            None
        )
        .is_err()
    );
    assert!(
        call(
            &mut d,
            "projection",
            json!({"order":"current","allStatuses":true})
        )
        .is_err()
    );
}
#[test]
fn original_multiday_visits_loads_and_delays_match_631() {
    let mut d = init();
    let f: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/tours-gui.json"
    )))
    .unwrap();
    let state = create(&mut d);
    let mut h = state["draft"].clone();
    h["timeZoneId"] = json!("UTC");
    h["startTime"] = json!("09:00");
    h["endTime"] = json!("13:00");
    h["returnMinutes"] = json!(10);
    call(&mut d, "edit", json!({"fields":h})).unwrap();
    let steps = call(&mut d, "stops", json!({})).unwrap();
    assert_eq!(steps["total"], 3);
    for i in 0..3 {
        let mut s = steps["items"][i]["stop"].clone();
        compare(&s, &f["stops"][i]);
        match i {
            0 => s["earliest"] = json!("09:40"),
            1 => {
                s["latest"] = json!("11:00");
                s["durationMinutes"] = json!(35)
            }
            _ => s["date"] = json!("2024-03-05"),
        }
        call(&mut d, "stopEdit", json!({"stopId":s["id"],"fields":s})).unwrap();
    }
    let saved = call(&mut d, "save", json!({})).unwrap();
    let id = &saved["draft"]["id"];
    for scenario in f["schedule"].as_array().unwrap() {
        let v = if scenario["delay"] == 0 {
            call(&mut d, "calculate", json!({}))
        } else {
            call(
                &mut d,
                "delay",
                json!({"stopId":steps["items"][0]["stop"]["id"],"delay":scenario["delay"]}),
            )
        }
        .unwrap();
        rows(&v["items"], &scenario["visits"]);
        rows(&v["technicians"], &scenario["loads"]);
    }
    assert_eq!(call(&mut d, "state", json!({})).unwrap(), saved);
    let diff = call(&mut d, "compare", json!({"otherId":id})).unwrap();
    assert_eq!(diff["sameBasket"], true);
    assert_eq!(diff["current"], diff["other"]);
    let mut compared = f["comparison"].clone();
    compared.as_object_mut().unwrap().remove("explanation");
    compare(&diff["current"], &compared);
    for i in 0..3 {
        rows(
            &call(&mut d, "day", json!({"date":format!("2024-03-0{}",4+i)})).unwrap()["items"],
            &f["days"][i],
        );
    }
    rows(
        &call(&mut d, "reconciliation", json!({})).unwrap()["items"],
        &f["reconciliation"],
    );
    call(
        &mut d,
        "move",
        json!({"stopId":steps["items"][0]["stop"]["id"],"delta":1}),
    )
    .unwrap();
    let moved = call(&mut d, "stops", json!({})).unwrap();
    for i in 0..3 {
        assert_eq!(moved["items"][i]["stop"]["ticketIds"], f["moved"][i])
    }
}
#[test]
fn original_no_partial_selection_overwrite_or_stale_commit() {
    let mut d = init();
    let draft = create(&mut d);
    let id = &draft["draft"]["id"];
    assert!(call(&mut d, "select", json!({"rows":[3,60]})).is_err());
    assert!(
        call(
            &mut d,
            "create",
            json!({"name":"other","date":"2024-03-03"})
        )
        .is_err()
    );
    assert!(
        d.tours(
            "terrain.tours.save",
            &json!({"revision":7,"draftVersion":0}),
            7,
            None
        )
        .is_err()
    );
    assert!(
        call(
            &mut d,
            "transition",
            json!({"state":"done","reason":"Test"})
        )
        .is_err()
    );
    assert!(call(&mut d, "edit", json!({"fields":{"name":"bad"}})).is_err());
    assert_eq!(call(&mut d, "state", json!({})).unwrap(), draft);
    let ready = call(
        &mut d,
        "transition",
        json!({"state":"ready","reason":"Validé"}),
    )
    .unwrap();
    assert_eq!(ready["dirty"], false);
    let changed = call(&mut d, "edit", json!({"fields":draft["draft"]})).unwrap();
    assert_eq!(changed["draft"]["state"], "draft");
    assert_eq!(
        changed["draft"]["stateHistory"].as_array().unwrap().len(),
        2
    );
    assert!(call(&mut d, "open", json!({"id":id})).is_err());
    call(&mut d, "open", json!({"id":id,"discardDraft":true})).unwrap();
    let copy = call(&mut d, "duplicate", json!({"name":"Copie"})).unwrap();
    assert_ne!(copy["draft"]["id"], *id);
    assert_eq!(copy["draft"]["stateHistory"], json!([]));
    assert!(call(&mut d, "delete", json!({"confirmed":true})).is_err());
    call(&mut d, "save", json!({})).unwrap();
    assert_eq!(
        call(&mut d, "list", json!({"search":"COPIE"})).unwrap()["total"],
        1
    );
    call(&mut d, "delete", json!({"confirmed":true})).unwrap();
    call(&mut d, "open", json!({"id":id})).unwrap();
    d.terrain
        .tours
        .saved
        .get_mut(id.as_str().unwrap())
        .unwrap()
        .updated = "concurrent".into();
    assert!(call(&mut d, "save", json!({})).is_err());
    assert!(call(&mut d, "delete", json!({"confirmed":true})).is_err());
}
#[test]
fn original_calendar_conflict_needs_current_acknowledgment() {
    let mut d = init();
    let (who, start, _, _) = d.tour_bookings().unwrap().into_iter().next().unwrap();
    let dt = chrono::DateTime::from_timestamp(start, 0)
        .unwrap()
        .with_timezone(&chrono_tz::Europe::Paris);
    call(&mut d, "select", json!({"rows":[0]})).unwrap();
    let v = call(
        &mut d,
        "create",
        json!({"name":"Agenda","date":dt.date_naive().to_string(),"technician":who}),
    )
    .unwrap();
    let mut h = v["draft"].clone();
    h["startTime"] = json!((dt - TimeDelta::minutes(15)).format("%H:%M").to_string());
    call(&mut d, "edit", json!({"fields":h})).unwrap();
    let issues = call(&mut d, "calculate", json!({})).unwrap();
    assert_ne!(issues["calendarIssues"], json!([]));
    let mut req = json!({"state":"ready","reason":"Accord","allowCalendarConflicts":true,"calendarConflictFingerprint":"old"});
    assert!(call(&mut d, "transition", req.clone()).is_err());
    req["calendarConflictFingerprint"] = issues["calendarConflictFingerprint"].clone();
    call(&mut d, "transition", req).unwrap();
}
