use super::*;
fn init() -> (Demo, Value) {
    let f: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/planning.json"
    )))
    .unwrap();
    let d = Demo::at(Value::Null, super::super::time("01/03/2024 16:00").unwrap()).unwrap();
    (d, f["terrain"].clone())
}
fn call(d: &mut Demo, n: usize, a: Value, rev: u64) -> Local<Value> {
    d.read(OPS[n], &a, &json!({"revision":rev}), &Value::Null, rev)
}
fn verify(d: &mut Demo, f: &Value, rev: u64) -> Value {
    let r = call(d, 0, json!({"revision":rev,"rows":[0,1,2,3]}), rev).unwrap();
    for (i, item) in f["items"].as_array().unwrap().iter().enumerate() {
        for k in ["rowIndex", "cityName", "siteName", "isOverride"] {
            assert_eq!(r["items"][i][k], item[k])
        }
    }
    let indicators = d.terrain.indicators(d).unwrap();
    for k in ["visits", "missing", "ambiguous"] {
        assert_eq!(indicators[k], f["indicators"][k])
    }
    assert!(
        (indicators["km"].as_f64().unwrap() - f["indicators"]["km"].as_f64().unwrap()).abs() < 1e-8
    );
    r
}
#[test]
fn original_batch_projection_matches_pinned_cities_and_keeps_raw_fields() {
    let (mut d, f) = init();
    let before = d.table.rows().to_vec();
    assert_eq!(verify(&mut d, &f["before"], 7)["canRemove"], false);
    let r = call(&mut d, 0, json!({"revision":7,"rows":[0,1]}), 7).unwrap();
    let s = call(
        &mut d,
        1,
        json!({"token":r["token"],"search":"ville exemple a","offset":0,"limit":1}),
        7,
    )
    .unwrap();
    assert_eq!(s["total"], 1);
    let mut a = json!({"token":r["token"],"siteId":s["items"][0]["value"],"reason":"Test local","preview":true});
    let preview = call(&mut d, 2, a.clone(), 7).unwrap();
    assert_eq!(preview["tickets"][0]["before"], "Site exemple B");
    assert_eq!(preview["tickets"][1]["after"], "Site exemple A");
    assert!(d.terrain.changes.is_empty());
    a["preview"] = json!(false);
    assert_eq!(
        call(&mut d, 2, a.clone(), 7).unwrap(),
        json!({"revision":8,"removed":false,"count":2})
    );
    assert!(call(&mut d, 2, a, 8).is_err());
    let grid = d
        .read(
            "records.list",
            &json!({}),
            &json!({"revision":8,"loaded":true,"demo":true}),
            &Value::Null,
            8,
        )
        .unwrap();
    assert_eq!(
        grid["rows"][0]["location"],
        json!({"label":"Site exemple A","isOverride":true})
    );
    let s = verify(&mut d, &f["after"], 8);
    assert_eq!(s["canRemove"], true);
    let menu = d
        .read(
            "workplace.planning.get",
            &json!({"revision":8}),
            &Value::Null,
            &Value::Null,
            8,
        )
        .unwrap();
    assert_eq!(menu["tickets"][0]["territory"], "Site exemple A");
    call(&mut d, 2, json!({"token":s["token"],"remove":true}), 8).unwrap();
    verify(&mut d, &f["removed"], 9);
    assert_eq!(d.table.rows(), before.as_slice());
}
#[test]
fn original_correction_is_bound_to_source_selection_revision_and_time() {
    let (mut d, _) = init();
    for rows in [
        json!([]),
        json!([0, 0]),
        json!([0, 1, 60]),
        json!([-1]),
        json!([false]),
    ] {
        assert_eq!(
            call(&mut d, 0, json!({"revision":7,"rows":rows}), 7).unwrap_err(),
            SELECTION
        )
    }
    let s = call(&mut d, 0, json!({"revision":7,"rows":[0,1]}), 7).unwrap();
    let a =
        json!({"token":s["token"],"siteId":Location::site(1).site_id(),"reason":"invalide\nici"});
    assert_eq!(call(&mut d, 2, a.clone(), 7).unwrap_err(), MOTIVE);
    assert_eq!(call(&mut d, 2, a.clone(), 8).unwrap_err(), STALE);
    d.terrain.selection.as_mut().unwrap().started -= Duration::from_secs(1201);
    assert_eq!(call(&mut d, 2, a, 7).unwrap_err(), STALE);
    assert!(d.terrain.changes.is_empty());
    assert!(
        call(
            &mut d,
            3,
            json!({"revision":7,"row":0,"siteId":"inconnu","reason":"Test"}),
            7
        )
        .is_err()
    );
    call(&mut d,3,json!({"revision":7,"row":0,"cityId":Location::site(3).city_id(),"reason":"Inventaire local"}),7).unwrap();
    assert_eq!(
        d.terrain.label(&d.table.rows()[0]).unwrap(),
        "Ville exemple D"
    );
    call(&mut d, 3, json!({"revision":8,"row":0}), 8).unwrap();
    assert_eq!(
        d.terrain.label(&d.table.rows()[0]).unwrap(),
        "Site exemple B"
    );
}
