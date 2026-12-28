use super::*;
const KEY: &str = "ALEX EXEMPLE";
const AT: &str = "01/03/2024 16:00";
fn init() -> (Demo, Value) {
    let d = Demo::at(Value::Null, time(AT).unwrap()).unwrap();
    let f = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/people.json"
    )))
    .unwrap();
    (d, f)
}
fn call(d: &mut Demo, op: &str, a: Value) -> Local<Value> {
    d.read(op, &a, &Value::Null, &Value::Null, 7)
}
fn save(d: &mut Demo, p: &Value) -> Local<Value> {
    call(
        d,
        "workplace.technicians.save",
        json!({"technicianKey":KEY,"preference":p}),
    )
}
fn publish(d: &mut Demo) -> Local<Value> {
    call(d, "workspace.publishTechnicians", json!({"revision":7}))
}
fn review(d: &mut Demo, x: &Value) -> Local<Value> {
    call(d, "workspace.operation.preview", json!({"id":x["id"]}))
}
fn apply(d: &mut Demo, r: &Value) -> Local<Value> {
    call(d, "workspace.operation.apply", json!({"token":r["token"]}))
}
#[test]
fn people_worksheet_matches_reference_and_clicks_open_source_rows() {
    let (mut d, f) = init();
    for expected in f["workload"].as_array().unwrap() {
        call(
            &mut d,
            "workplace.technicians.save",
            json!({"technicianKey":expected["key"],"preference":{"activeTarget":8}}),
        )
        .unwrap();
    }
    let page = call(
        &mut d,
        "workplace.technicians.get",
        json!({"revision":7,"date":"2024-03-01"}),
    )
    .unwrap();
    assert_eq!(page["total"], 6);
    for expected in f["workload"].as_array().unwrap() {
        let row = page["rows"]
            .as_array()
            .unwrap()
            .iter()
            .find(|r| r["key"] == expected["key"])
            .unwrap();
        for (k, v) in expected.as_object().unwrap() {
            if k == "active" {
                continue;
            }
            if k == "loadPercent" {
                assert_eq!(row[k].as_f64(), v.as_f64());
                continue;
            }
            assert_eq!(&row[k], v, "{} {k}", row["key"]);
        }
        let detail = call(
            &mut d,
            "workplace.technicians.rows",
            json!({"revision":7,"technicianKey":row["key"],"measure":"active"}),
        )
        .unwrap();
        let source = detail["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|r| r["rowIndex"].clone())
            .collect::<Vec<_>>();
        assert_eq!(json!(source), expected["active"]);
    }
    for k in ["assigned", "unassigned", "multiple"] {
        let detail = call(
            &mut d,
            "workplace.technicians.rows",
            json!({"revision":7,"measure":k,"pageSize":100}),
        )
        .unwrap();
        assert_eq!(detail["total"], page[k]);
        let source = detail["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|r| r["rowIndex"].clone())
            .collect::<Vec<_>>();
        assert_eq!(json!(source), f[k]);
    }
}
#[test]
fn people_reference_public_fields_only_merge_and_dates() {
    let (mut d, f) = init();
    assert!(publish(&mut d).is_err());
    let p = save(&mut d, &f["input"]).unwrap();
    assert_eq!(p["preference"], f["normalized"]);
    let mut capacity = vec![];
    for day in 1..=8 {
        let page=call(&mut d,"workplace.technicians.get",json!({"revision":7,"date":format!("2024-03-{day:02}"),"favorites":true,"search":"álEX"})).unwrap();
        assert_eq!(page["total"], 1);
        capacity.push(page["rows"][0]["capacityMinutes"].clone());
    }
    assert_eq!(json!(capacity), f["capacity"]);
    let item = publish(&mut d).unwrap();
    assert_eq!(item["payload"], f["payload"]);
    let export = String::from_utf8(d.space.export().unwrap()).unwrap();
    let lines = export
        .lines()
        .filter(|s| !s.trim().is_empty())
        .map(|s| serde_json::from_str::<Value>(s.trim_start_matches('\u{feff}')).unwrap())
        .collect::<Vec<_>>();
    assert_eq!(lines.len(), 2);
    assert_eq!(lines[0]["protocol"], "glpi-pilot-team-workspace");
    assert_eq!(lines[1]["payload"], f["payload"]);
    for s in [
        "privé",
        "availabilityNote",
        "activeTarget",
        "favorite",
        "\"notes\"",
    ] {
        assert!(!export.contains(s), "{s}")
    }
    save(&mut d, &f["local"]).unwrap();
    let r = review(&mut d, &item).unwrap();
    assert!(r["canApply"] == true && !r.to_string().contains("Autre note"));
    assert_eq!(apply(&mut d, &r).unwrap()["route"], "technicians");
    assert!(apply(&mut d, &r).is_err());
    let result = call(
        &mut d,
        "workplace.technicians.preference",
        json!({"technicianKey":" Alex Exemple "}),
    )
    .unwrap();
    assert_eq!(result["preference"], f["merged"]);
    assert_eq!(
        save(&mut d, &json!({"dailyCapacityMinutes":1441})).unwrap_err(),
        f["error"].as_str().unwrap()
    );
    assert_eq!(d.people.get(KEY).unwrap(), f["merged"]);
}
#[test]
fn people_invalidated_preview_and_private_only_never_publish() {
    let (mut d, f) = init();
    save(
        &mut d,
        &json!({"favorite":true,"activeTarget":45,"notes":"locale","availabilityNote":"privée"}),
    )
    .unwrap();
    assert!(publish(&mut d).is_err());
    save(&mut d, &f["input"]).unwrap();
    let item = publish(&mut d).unwrap();
    let r = review(&mut d, &item).unwrap();
    save(&mut d, &f["local"]).unwrap();
    let baseline = d.people.get(KEY).unwrap();
    assert!(apply(&mut d, &r).is_err());
    assert_eq!(d.people.get(KEY).unwrap(), baseline);
    let mut tampered = item.clone();
    tampered["payload"]["technicians"][KEY]["notes"] = json!("privé");
    assert!(d.preview_people(&tampered, "test").is_err());
    tampered = item.clone();
    tampered["payload"]["installation"] = json!("https://example.invalid");
    assert!(d.preview_people(&tampered, "test").is_err());
    let r = review(&mut d, &item).unwrap();
    let _ = review(&mut d, &json!({"id":"absent"}));
    assert!(apply(&mut d, &r).is_err());
}
#[test]
fn people_reject_invalid_calendar_and_unknown_identities() {
    let (mut d, _) = init();
    for input in [
        json!({"notes":"😀".repeat(601)}),
        json!({"activeTarget":0}),
        json!({"skills":["a\tb"]}),
        json!({"unavailableFrom":"2024-02-29T00:00:00"}),
        json!({"dailyCapacityMinutes":-1}),
        json!({"workPeriods":[{"day":1,"startMinute":600,"endMinute":720,"capacityMinutes":120},{"day":1,"startMinute":615,"endMinute":720,"capacityMinutes":40}]}),
        json!({"capacityDays":[{"date":"2024-03-01T00:00:00","morningMinutes":30},{"date":"2024-03-01T00:00:00","afternoonMinutes":60}]}),
        json!({"categoryEstimates":[{"category":"VPN","minimumMinutes":45,"minutes":30,"maximumMinutes":60}]}),
        Value::Null,
    ] {
        assert!(save(&mut d, &input).is_err(), "{input}");
    }
    assert!(d.people.prefs.is_empty());
    for &op in OPS {
        assert!(call(&mut d, op, json!({"technicianKey":"Intrus","revision":6})).is_err())
    }
    let _ = call(
        &mut d,
        "workplace.technicians.me",
        json!({"technicianKey":KEY}),
    )
    .unwrap();
    let mine = d
        .overview(&json!({"mine":true}), 7, time(AT).unwrap())
        .unwrap();
    assert_eq!(mine["total"], 10);
    assert_eq!(mine["personalTechnician"], KEY);
    let (d, _) = init();
    assert!(d.people.identity.is_empty());
}
#[test]
fn people_coverage_halves_exceptions_unknown_and_pagination() {
    let (mut d, f) = init();
    save(&mut d, &f["input"]).unwrap();
    let coverage = |d: &mut Demo, area: &str, skill: &str, page: u64| {
        call(d,"workplace.technicians.coverage",json!({"revision":7,"territory":area,"date":"2024-03-01","skill":skill,"page":page,"days":2,"pageSize":4})).unwrap()
    };
    let mut rows = vec![];
    for area in ["Est", "Sud"] {
        for skill in ["Réseau", "Sécurité"] {
            rows.extend(
                coverage(&mut d, area, skill, 0)["rows"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .cloned(),
            );
        }
    }
    assert_eq!(json!(rows), f["coverage"]);
    let page = coverage(&mut d, "Est", "", 1);
    assert_eq!(page["total"], 8);
    assert_eq!(page["rows"][0]["skill"], "Terrain");
    save(
        &mut d,
        &json!({"primaryTerritories":["Est"],"dailyCapacityMinutes":300}),
    )
    .unwrap();
    let unknown = coverage(&mut d, "Est", "", 0);
    assert_eq!(unknown["rows"][0]["technicians"], "Alex Exemple");
    assert!(unknown["rows"][0]["capacityMinutes"].is_null());
    assert_eq!(
        coverage(&mut d, "Est", "VPN", 0)["rows"][0]["capacityMinutes"],
        0
    );
}
#[test]
fn people_capacity_parts_round_down_separately_and_half_exception_is_not_a_day() {
    let d = NaiveDate::from_ymd_opt(2024, 1, 1).unwrap();
    let p =
        json!({"workPeriods":[{"day":1,"startMinute":0,"endMinute":1440,"capacityMinutes":101}]});
    assert_eq!(
        prefs::capacities(&p, d).unwrap(),
        [Some(50), Some(50), Some(100)]
    );
    let p = json!({"dailyCapacityMinutes":300,"capacityDays":[{"date":"2024-01-01","morningMinutes":60,"afternoonMinutes":null}]});
    assert_eq!(prefs::capacities(&p, d).unwrap(), [Some(60), None, None]);
    let p = json!({"unavailableFrom":"2024-01-01","unavailableUntil":"2024-01-01","dailyCapacityMinutes":300});
    assert_eq!(prefs::capacities(&p, d).unwrap(), [Some(0); 3]);
}
